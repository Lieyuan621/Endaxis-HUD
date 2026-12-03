namespace Endaxis.Hud.Core;

public enum HudPlaybackMode { Timed, Practice }
public enum HudInputKind { BattleSkill, Ultimate, ComboSkill, Switch, Attack }
public readonly record struct HudInput(HudInputKind Kind, int? Slot = null);

public sealed record HudPlaybackOptions(
    int StartDelayMs = 2000, int InputToleranceMs = 250,
    bool ShowBasic = true, bool ShowHeavy = true, bool OrderPracticeTiesBySlot = false,
    bool EndAtLastAction = false, bool MatchHiddenTimedActions = false);

public readonly record struct HudPlaybackSnapshot(
    HudPlaybackMode Mode, long PositionMs, long WaitRemainingMs,
    bool IsPlaying, bool IsFinished, HudAction? NextAction);

/// <summary>A caller-driven player. Pass timestamps from the configured TimeProvider and use one owner thread.</summary>
public sealed class HudPlayer
{
    private const int AttackRepeatMs = 350;
    private readonly TimeProvider clock;
    private HudPlaybackOptions options;
    private readonly HashSet<string> confirmed = new(StringComparer.Ordinal);
    private HudAction[] timed = [];
    private HudAction[] timedCandidates = [];
    private HudAction[] practice = [];
    private Dictionary<string, int> slots = new(StringComparer.Ordinal);
    private HudPlaybackMode mode;
    private int practiceIndex;
    private long positionMs;
    private long waitMs;
    private long anchor;
    private long anchorPositionMs;
    private long anchorWaitMs;
    private bool running;
    private bool started;
    private bool finished;
    private long? attackPressedAt;
    private long? attackMatchedAt;

    public HudPlan Plan { get; private set; } = null!;
    public IReadOnlyList<HudAction> TimedSequence { get; private set; } = [];
    public IReadOnlyList<HudAction> PracticeSequence { get; private set; } = [];
    public int PracticeIndex => practiceIndex;
    public long PlaybackEndMs { get; private set; }
    public bool IsConfirmed(string actionId) => confirmed.Contains(actionId);

    public HudPlayer(HudPackage package, TimeProvider? timeProvider = null, HudPlaybackOptions? options = null)
    {
        clock = timeProvider ?? TimeProvider.System;
        this.options = options ?? new HudPlaybackOptions();
        ValidateOptions(this.options);
        Load(package);
    }

    public void Load(HudPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        Plan = package.Plan;
        slots = Plan.Tracks.ToDictionary(track => track.Id, track => track.Slot, StringComparer.Ordinal);
        UpdatePlaybackEnd();
        UpdateSequences();
        Reset();
    }

    public void UpdateOptions(HudPlaybackOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);
        var previous = this.options;
        if (previous == options)
            return;

        var now = clock.GetTimestamp();
        Refresh(now);
        this.options = options;
        var practiceChanged = previous.ShowBasic != options.ShowBasic || previous.ShowHeavy != options.ShowHeavy ||
            previous.OrderPracticeTiesBySlot != options.OrderPracticeTiesBySlot;
        if (practiceChanged || previous.MatchHiddenTimedActions != options.MatchHiddenTimedActions)
            UpdateSequences();
        if (mode == HudPlaybackMode.Practice && practiceChanged)
        {
            var next = Array.FindIndex(practice, action => !IsConfirmed(action.Id));
            SetPracticeIndex(next < 0 ? practice.Length : next);
        }

        if (previous.EndAtLastAction != options.EndAtLastAction)
        {
            UpdatePlaybackEnd();
            if (mode == HudPlaybackMode.Timed && started && (finished || positionMs >= PlaybackEndMs))
                SetTimedPosition(Math.Min(positionMs, PlaybackEndMs), now);
        }

        if (mode == HudPlaybackMode.Timed && !started && previous.StartDelayMs != options.StartDelayMs)
            waitMs = options.StartDelayMs;
    }

    private static void ValidateOptions(HudPlaybackOptions options)
    {
        if (options.StartDelayMs is < 0 or > 10_000 || options.InputToleranceMs is < 0 or > 1000)
            throw new ArgumentOutOfRangeException(nameof(options), "Invalid countdown or input tolerance.");
    }

    private void UpdatePlaybackEnd()
    {
        PlaybackEndMs = options.EndAtLastAction
            ? Math.Clamp(Plan.Actions.Aggregate(0L, (end, action) => Math.Max(end, action.EndMs)), Plan.StartMs, Plan.EndMs)
            : Plan.EndMs;
    }

    private void UpdateSequences()
    {
        timed = Plan.Actions.Where(Visible).ToArray();
        timedCandidates = options.MatchHiddenTimedActions ? Plan.Actions.ToArray() : timed;
        var matchable = timed.Where(action => Matchable(action.Type));
        practice = (options.OrderPracticeTiesBySlot
            ? matchable.OrderBy(action => action.StartMs).ThenBy(Slot)
            : matchable).ToArray();
        TimedSequence = Array.AsReadOnly(timed);
        PracticeSequence = Array.AsReadOnly(practice);
    }

    public void SetMode(HudPlaybackMode value)
    {
        if (value is not (HudPlaybackMode.Timed or HudPlaybackMode.Practice))
            throw new ArgumentOutOfRangeException(nameof(value));
        if (mode == value)
            return;
        mode = value;
        Reset();
    }

    public bool Play()
    {
        var now = clock.GetTimestamp();
        Refresh(now);
        if (running)
            return true;
        if (mode == HudPlaybackMode.Practice ? practice.Length == 0 : timedCandidates.Length == 0)
            return false;
        if (finished)
            Reset();
        if (mode == HudPlaybackMode.Timed && positionMs >= PlaybackEndMs && (waitMs == 0 || options.EndAtLastAction))
            return false;
        started = true;
        running = true;
        Anchor(now);
        return true;
    }

    /// <summary>Starts a timed run from the first observed countdown frame, including recognition delay.</summary>
    public bool TryAutoStart(long elapsedMs)
    {
        var now = clock.GetTimestamp();
        Refresh(now);
        if (elapsedMs < 0 || mode != HudPlaybackMode.Timed || running || timedCandidates.Length == 0)
            return false;

        Reset();
        var target = Plan.StartMs + Math.Min(elapsedMs, PlaybackEndMs - Plan.StartMs);
        SetTimedPosition(target, now);
        running = !finished;
        return true;
    }

    public void Pause()
    {
        Refresh(clock.GetTimestamp());
        running = false;
        ClearAttack();
    }

    public void Reset()
    {
        running = false;
        started = false;
        finished = false;
        positionMs = Plan.StartMs;
        practiceIndex = 0;
        waitMs = mode == HudPlaybackMode.Timed ? options.StartDelayMs : 0;
        confirmed.Clear();
        ClearAttack();
    }

    public void Seek(long targetMs)
    {
        var now = clock.GetTimestamp();
        Refresh(now);
        confirmed.Clear();
        ClearAttack();
        targetMs = Math.Clamp(targetMs, Plan.StartMs, PlaybackEndMs);
        if (mode == HudPlaybackMode.Practice)
        {
            SetPracticeProgress(LowerBound(practice, targetMs));
            Anchor(now);
            return;
        }
        SetTimedPosition(targetMs, now);
    }

    public void Adjust(long deltaMs)
    {
        if (deltaMs == 0)
            return;
        var now = clock.GetTimestamp();
        Refresh(now);
        confirmed.Clear();
        ClearAttack();
        if (mode == HudPlaybackMode.Practice)
        {
            SetPracticeProgress(Math.Clamp(practiceIndex + Math.Sign(deltaMs), 0, practice.Length));
            Anchor(now);
            return;
        }

        if (waitMs > 0 && deltaMs <= waitMs)
        {
            waitMs = (long)Math.Min(long.MaxValue, (decimal)waitMs - deltaMs);
            Anchor(now);
            return;
        }

        var target = (decimal)positionMs + deltaMs - waitMs;
        SetTimedPosition((long)Math.Clamp(target, Plan.StartMs, PlaybackEndMs), now);
    }

    public HudPlaybackSnapshot Snapshot()
    {
        Refresh(clock.GetTimestamp());
        if (mode == HudPlaybackMode.Practice)
        {
            var next = practiceIndex < practice.Length ? practice[practiceIndex] : null;
            var time = next?.StartMs ?? (finished ? PlaybackEndMs : Plan.StartMs);
            return new(mode, time, 0, running, finished, next);
        }

        var index = LowerBound(timed, positionMs);
        var action = !finished && index < timed.Length ? timed[index] : null;
        return new(mode, positionMs, waitMs, running, finished, action);
    }

    /// <summary>Applies a discrete input. A buffered event can supply its original monotonic timestamp.</summary>
    public HudAction? Match(HudInput input, long? timestamp = null) => Match(input, timestamp, null);

    /// <summary>Uses the original button press to gate an input emitted after a hold threshold.</summary>
    public HudAction? Match(HudInput input, long? timestamp, long? pressedAt)
    {
        var now = clock.GetTimestamp();
        var sample = timestamp ?? now;
        var press = pressedAt ?? sample;
        var wasRunning = running;
        Refresh(now);
        if (!wasRunning || press < anchor || press > sample || sample > now)
            return null;

        if (mode == HudPlaybackMode.Practice)
        {
            if (practiceIndex >= practice.Length || !Matches(practice[practiceIndex], input))
                return null;
            var action = practice[practiceIndex];
            confirmed.Add(action.Id);
            var next = practiceIndex + 1;
            while (next < practice.Length && IsConfirmed(practice[next].Id))
                next++;
            SetPracticeIndex(next);
            return action;
        }

        var elapsed = ElapsedMs(anchor, sample);
        if (ElapsedMs(anchor, press) < anchorWaitMs)
            return null;
        var advance = elapsed - anchorWaitMs;
        if (advance > PlaybackEndMs - anchorPositionMs)
            return null;
        var at = anchorPositionMs + advance;
        var tolerance = options.InputToleranceMs;
        HudAction? best = null;
        var queued = input.Kind is HudInputKind.Attack or HudInputKind.ComboSkill;
        for (var i = LowerBound(timedCandidates, at - tolerance); i < timedCandidates.Length; i++)
        {
            var candidate = timedCandidates[i];
            if (candidate.StartMs > at + tolerance)
                break;
            if (IsConfirmed(candidate.Id) || !Matches(candidate, input))
                continue;
            if (best is null || (queued
                ? candidate.StartMs == best.StartMs && Slot(candidate) < Slot(best)
                : Math.Abs(candidate.StartMs - at) < Math.Abs(best.StartMs - at)))
                best = candidate;
        }
        if (best is not null)
            confirmed.Add(best.Id);
        return best;
    }

    public HudAction? SetAttackHeld(bool held, long? timestamp = null)
    {
        var now = clock.GetTimestamp();
        var sample = timestamp ?? now;
        if (sample < anchor || sample > now)
            return null;
        if (!held)
        {
            if (attackPressedAt is { } pressed && sample >= pressed)
                ClearAttack();
            return null;
        }
        if (!running || attackPressedAt is not null ||
            (mode == HudPlaybackMode.Timed && ElapsedMs(anchor, sample) < anchorWaitMs))
            return null;
        attackPressedAt = sample;
        return MatchAttack(sample);
    }

    /// <summary>Optionally called by the host while an attack button is held. Schedules no work itself.</summary>
    public HudAction? SampleHeldAttack()
    {
        var now = clock.GetTimestamp();
        if (attackPressedAt is not { } pressed ||
            (attackMatchedAt is { } matched &&
                (ElapsedMs(pressed, now) < AttackRepeatMs || ElapsedMs(matched, now) < AttackRepeatMs)))
            return null;
        return MatchAttack(now);
    }

    private HudAction? MatchAttack(long at)
    {
        var action = Match(new HudInput(HudInputKind.Attack), at);
        if (action is not null && attackPressedAt is not null)
            attackMatchedAt = at;
        return action;
    }

    private void ClearAttack()
    {
        attackPressedAt = null;
        attackMatchedAt = null;
    }

    private void Refresh(long now)
    {
        if (!running || mode != HudPlaybackMode.Timed)
            return;
        var elapsed = ElapsedMs(anchor, now);
        waitMs = Math.Max(0, anchorWaitMs - elapsed);
        var advance = Math.Max(0, elapsed - anchorWaitMs);
        positionMs = anchorPositionMs + Math.Min(PlaybackEndMs - anchorPositionMs, advance);
        if (waitMs == 0 && positionMs >= PlaybackEndMs)
        {
            finished = true;
            running = false;
            ClearAttack();
        }
    }

    private long ElapsedMs(long start, long end) =>
        Math.Max(0, clock.GetElapsedTime(start, end).Ticks / TimeSpan.TicksPerMillisecond);

    private void Anchor(long now)
    {
        anchor = now;
        anchorPositionMs = positionMs;
        anchorWaitMs = waitMs;
    }

    private void SetTimedPosition(long targetMs, long now)
    {
        started = true;
        positionMs = targetMs;
        waitMs = 0;
        finished = positionMs >= PlaybackEndMs;
        if (finished)
            running = false;
        Anchor(now);
    }

    private void SetPracticeProgress(int index)
    {
        for (var i = 0; i < index; i++)
            confirmed.Add(practice[i].Id);
        SetPracticeIndex(index);
    }

    private void SetPracticeIndex(int index)
    {
        practiceIndex = index;
        finished = practice.Length != 0 && index >= practice.Length;
        if (index >= practice.Length)
        {
            running = false;
            ClearAttack();
        }
    }

    private bool Visible(HudAction action) => action.Type switch
    {
        "basicAttack" when action.HeavyAttack => options.ShowHeavy,
        "basicAttack" or "dive" or "finisher" => options.ShowBasic,
        _ => true,
    };

    private static bool Matchable(string type) => type is
        "battleSkill" or "ultimate" or "comboSkill" or "switch" or "basicAttack" or "dive" or "finisher";

    private bool Matches(HudAction action, HudInput input) => input.Kind switch
    {
        HudInputKind.Attack => action.Type is "basicAttack" or "dive" or "finisher",
        HudInputKind.ComboSkill => action.Type == "comboSkill",
        HudInputKind.BattleSkill => action.Type == "battleSkill" && Slot(action) == input.Slot,
        HudInputKind.Ultimate => action.Type == "ultimate" && Slot(action) == input.Slot,
        HudInputKind.Switch => action.Type == "switch" && Slot(action) == input.Slot,
        _ => false,
    };

    private int Slot(HudAction action) => slots[action.TrackId];

    private static int LowerBound(HudAction[] actions, long startMs)
    {
        var left = 0;
        var right = actions.Length;
        while (left < right)
        {
            var mid = left + (right - left) / 2;
            if (actions[mid].StartMs < startMs)
                left = mid + 1;
            else
                right = mid;
        }
        return left;
    }
}
