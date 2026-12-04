using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal readonly record struct PositionedCue(HudAction Action, double CenterX, bool IsPast, int Row = 0,
    int AdditionalCount = 0);
internal readonly record struct CueTick(int Seconds, double X, bool IsMajor);
internal sealed class CueFrame
{
    public List<PositionedCue> Cues { get; } = [];
    public List<PositionedCue> SingleRowCandidates { get; } = [];
    public List<HudAction> NextGroup { get; } = [];
    public List<CueTick> Ticks { get; } = [];
    public double GateX { get; set; }
    public int NextGroupCount { get; set; }
    public int RowCount { get; set; }
    public double Scale { get; set; } = 1;
}

internal sealed class LegacyCueTimeline
{
    public const double IconSize = 52;
    public const double CueWidth = 68;
    private const double GamepadHoldCueWidth = 104;
    private const double MaxScrollPixelsPerSecond = 220;
    private const int MaxVisibleCues = 96;
    private const int MaxCuesAtSameTime = 4;

    private readonly IReadOnlyList<HudAction> timed;
    private readonly IReadOnlyList<HudAction> practice;
    private readonly HudAction[][] actionsByTrack;
    private readonly Dictionary<long, HudAction> simultaneousRepresentatives;

    public LegacyCueTimeline(IReadOnlyList<HudAction> timed, IReadOnlyList<HudAction> practice,
        IReadOnlyList<HudTrack>? tracks = null)
    {
        var slotById = tracks?.ToDictionary(track => track.Id, track => track.Slot);
        this.timed = slotById is null ? timed : timed.OrderBy(action => action.StartMs)
            .ThenBy(action => slotById.GetValueOrDefault(action.TrackId)).ToArray();
        this.practice = practice;
        actionsByTrack = tracks?.OrderBy(track => track.Slot)
            .Select(track => timed.Where(action => action.TrackId == track.Id).ToArray())
            .ToArray() ?? [];
        simultaneousRepresentatives = this.timed.GroupBy(action => action.StartMs)
            .Where(group => group.Skip(1).Any())
            .ToDictionary(group => group.Key, group => group.FirstOrDefault(action => !IsNormalAttack(action)) ?? group.First());
    }

    public int GetRowCount(HudPlaybackMode mode, bool staggered) =>
        mode == HudPlaybackMode.Timed && staggered ? Math.Max(1, actionsByTrack.Length) : 1;

    internal static double GetCueWidth(HudAction action, bool gamepadKeycaps) =>
        gamepadKeycaps && action.Type == "ultimate" ? GamepadHoldCueWidth : CueWidth;

    public CueFrame Project(HudPlaybackMode mode, long time, int practiceIndex, double width,
        bool staggered = false, double secondsAhead = 3, CueFrame? destination = null, double cueScale = 1,
        bool gamepadKeycaps = false)
    {
        var frame = destination ?? new CueFrame();
        frame.Cues.Clear();
        frame.SingleRowCandidates.Clear();
        frame.NextGroup.Clear();
        frame.Ticks.Clear();
        var gate = Math.Min(width * 0.3, Math.Max(IconSize * 1.8, width * 0.12));
        frame.GateX = gate;
        frame.Scale = cueScale;
        frame.RowCount = GetRowCount(mode, staggered);
        var minimum = IconSize * cueScale / 2;
        var maximum = width + IconSize;
        if (mode == HudPlaybackMode.Practice)
        {
            var spacing = (gamepadKeycaps ? GamepadHoldCueWidth + 4 : IconSize * 1.65) * cueScale;
            var first = Math.Max(0, practiceIndex + (int)Math.Ceiling((minimum - gate) / spacing));
            var after = Math.Min(practice.Count,
                practiceIndex + (int)Math.Floor((maximum - gate) / spacing) + 1);
            for (var i = first; i < after; i++)
                frame.Cues.Add(new(practice[i], gate + (i - practiceIndex) * spacing, i < practiceIndex));
            if (practiceIndex < practice.Count)
                frame.NextGroup.Add(practice[practiceIndex]);
            frame.NextGroupCount = frame.NextGroup.Count;
            return frame;
        }

        var rowCount = frame.RowCount;
        var previewWidth = Math.Max(0, maximum - IconSize * 1.8 - gate);
        var minimumPreviewSeconds = Math.Clamp(secondsAhead, 1, 10);
        var rangeMs = Math.Max(minimumPreviewSeconds, previewWidth / MaxScrollPixelsPerSecond) * 1000;
        var pixelsPerMs = previewWidth / rangeMs;
        var nextIndex = LowerBound(timed, rowCount == 1 ? time : time - 20);
        long? nextTime = nextIndex < timed.Count ? timed[nextIndex].StartMs : null;
        var nextEnd = nextTime is { } upcoming ? LowerBound(timed, upcoming + 1) : nextIndex;
        HudAction? representative = null;
        if (rowCount == 1 && nextTime is { } groupTime &&
            simultaneousRepresentatives.TryGetValue(groupTime, out representative))
            frame.NextGroup.Add(representative);
        for (var i = nextIndex; i < nextEnd && frame.NextGroup.Count < MaxCuesAtSameTime; i++)
        {
            if (!ReferenceEquals(timed[i], representative))
                frame.NextGroup.Add(timed[i]);
        }
        frame.NextGroupCount = nextEnd - nextIndex;
        if (pixelsPerMs == 0)
            return frame;

        var firstTick = (int)Math.Ceiling(time / 1000.0);
        var lastTick = (int)Math.Floor((time + rangeMs) / 1000);
        for (var second = firstTick; second <= lastTick; second++)
            frame.Ticks.Add(new(second, gate + (second * 1000L - time) * pixelsPerMs, second % 5 == 0));

        if (rowCount == 1)
        {
            AppendVisible(timed, 0, frame.SingleRowCandidates);
            PlaceSingleRowCues(frame, nextTime, gamepadKeycaps);
        }
        else
        {
            for (var row = 0; row < rowCount; row++)
                AppendVisible(actionsByTrack[row], row, frame.Cues);
        }
        return frame;

        void AppendVisible(IReadOnlyList<HudAction> actions, int row, List<PositionedCue> visible)
        {
            var start = LowerBound(actions, time + (long)Math.Floor((minimum - gate) / pixelsPerMs));
            var limit = visible.Count + MaxVisibleCues / rowCount;
            for (var i = start; i < actions.Count && visible.Count < limit;)
            {
                var cast = actions[i];
                var x = gate + (cast.StartMs - time) * pixelsPerMs;
                if (x > maximum)
                    break;
                var groupEnd = LowerBound(actions, cast.StartMs + 1);
                if (x >= minimum)
                {
                    if (rowCount == 1)
                    {
                        var action = simultaneousRepresentatives.GetValueOrDefault(cast.StartMs, cast);
                        visible.Add(new(action, x, cast.StartMs < time, AdditionalCount: groupEnd - i - 1));
                    }
                    else
                    {
                        for (var member = i; member < Math.Min(groupEnd, i + MaxCuesAtSameTime) &&
                            visible.Count < limit; member++)
                            visible.Add(new(actions[member], x, cast.StartMs < time - 10, row));
                    }
                }
                i = groupEnd;
            }
        }
    }

    private static void PlaceSingleRowCues(CueFrame frame, long? nextTime, bool gamepadKeycaps)
    {
        var candidates = frame.SingleRowCandidates;
        var visible = frame.Cues;

        // Keep each visible cue at its true time. The next group reserves its space first.
        foreach (var cue in candidates)
            if (cue.Action.StartMs == nextTime)
                Place(cue);
        foreach (var cue in candidates)
            if (!cue.IsPast && cue.Action.StartMs != nextTime && !IsNormalAttack(cue.Action))
                Place(cue);
        foreach (var cue in candidates)
            if (!cue.IsPast && cue.Action.StartMs != nextTime && IsNormalAttack(cue.Action))
                Place(cue);
        for (var i = candidates.Count - 1; i >= 0; i--)
            if (candidates[i].IsPast)
                Place(candidates[i]);
        visible.Sort(static (left, right) => left.CenterX.CompareTo(right.CenterX));

        void Place(PositionedCue cue)
        {
            var closest = -1;
            var distance = double.PositiveInfinity;
            var width = GetCueWidth(cue.Action, gamepadKeycaps);
            for (var i = 0; i < visible.Count; i++)
            {
                var separation = Math.Abs(visible[i].CenterX - cue.CenterX);
                var spacing = (width / 2 + GetCueWidth(visible[i].Action, gamepadKeycaps) / 2 + 4) * frame.Scale;
                if (separation < spacing && separation < distance)
                {
                    closest = i;
                    distance = separation;
                }
            }

            if (closest < 0)
                visible.Add(cue);
            else if (!cue.IsPast)
                visible[closest] = visible[closest] with
                {
                    AdditionalCount = visible[closest].AdditionalCount + cue.AdditionalCount + 1,
                };
        }
    }

    internal static bool IsNormalAttack(HudAction action) => action.Type == "basicAttack" && !action.HeavyAttack;

    private static int LowerBound(IReadOnlyList<HudAction> source, long time)
    {
        var left = 0;
        var right = source.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (source[middle].StartMs < time)
                left = middle + 1;
            else
                right = middle;
        }
        return left;
    }
}
