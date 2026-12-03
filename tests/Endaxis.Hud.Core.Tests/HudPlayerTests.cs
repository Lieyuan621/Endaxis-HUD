namespace Endaxis.Hud.Core.Tests;

public sealed class HudPlayerTests
{
    [Fact]
    public void AutoStartSkipsTheManualDelayAndCompensatesFromThePlanStart()
    {
        var (player, time) = Create();
        Assert.True(player.TryAutoStart(230));
        var state = player.Snapshot();
        Assert.True(state.IsPlaying);
        Assert.Equal(-770, state.PositionMs);
        Assert.Equal(0, state.WaitRemainingMs);
        time.Advance(500);
        Assert.Equal(-270, player.Snapshot().PositionMs);
    }

    [Fact]
    public void AutoStartDoesNotInterruptManualPlaybackOrPracticeAndClampsToTheEnd()
    {
        var (player, _) = Create();
        Assert.False(player.TryAutoStart(-1));
        player.Play();
        Assert.False(player.TryAutoStart(200));
        Assert.Equal(2000, player.Snapshot().WaitRemainingMs);
        player.SetMode(HudPlaybackMode.Practice);
        Assert.False(player.TryAutoStart(200));
        player.SetMode(HudPlaybackMode.Timed);
        Assert.True(player.TryAutoStart(long.MaxValue));
        Assert.False(player.Snapshot().IsPlaying);
        Assert.True(player.Snapshot().IsFinished);
        Assert.Equal(5000, player.Snapshot().PositionMs);
    }

    [Fact]
    public void CountdownAndNegativePreparationAreSeparateAndPauseFreezesBoth()
    {
        var (player, time) = Create();
        player.Play();
        time.Advance(750);
        player.Pause();
        time.Advance(3000);

        Assert.Equal(-1000, player.Snapshot().PositionMs);
        Assert.Equal(1250, player.Snapshot().WaitRemainingMs);
        player.Play();
        time.Advance(1500);
        Assert.Equal(-750, player.Snapshot().PositionMs);
        Assert.Equal(0, player.Snapshot().WaitRemainingMs);
        time.Advance(6000);
        Assert.Equal(5000, player.Snapshot().PositionMs);
        Assert.True(player.Snapshot().IsFinished);
        Assert.False(player.Snapshot().IsPlaying);
        player.Play();
        Assert.Equal(2000, player.Snapshot().WaitRemainingMs);
    }

    [Fact]
    public void TimedMatchingChecksSlotWindowAndConsumesComboInSlotOrderOnTies()
    {
        var (player, time) = Create();
        player.Play();
        time.Advance(2000);
        Assert.Null(player.Match(new(HudInputKind.BattleSkill, 1)));
        time.Advance(250);
        Assert.Null(player.Match(new(HudInputKind.BattleSkill, 2)));
        Assert.Equal("a", player.Match(new(HudInputKind.BattleSkill, 1))?.Id);
        Assert.Null(player.Match(new(HudInputKind.BattleSkill, 1)));
        time.Advance(750);
        Assert.Equal("c", player.Match(new(HudInputKind.ComboSkill))?.Id);
        Assert.Equal("b", player.Match(new(HudInputKind.ComboSkill))?.Id);
        Assert.Null(player.Match(new(HudInputKind.ComboSkill)));
        player.Seek(0);
        Assert.Equal("c", player.Match(new(HudInputKind.ComboSkill))?.Id);
        player.Pause();
        Assert.Null(player.Match(new(HudInputKind.ComboSkill)));
    }

    [Fact]
    public void BufferedInputsUseTheirOwnMonotonicTimestampAndCannotCrossASeek()
    {
        var (player, time) = Create();
        player.Play();
        time.Advance(2500);
        var sampledAt = time.GetTimestamp();
        time.Advance(450);
        Assert.Equal("a", player.Match(new(HudInputKind.BattleSkill, 1), sampledAt)?.Id);
        player.Seek(-500);
        Assert.Null(player.Match(new(HudInputKind.BattleSkill, 1), sampledAt));
        Assert.Null(player.Match(new(HudInputKind.BattleSkill, 1), time.GetTimestamp() + 1));
        Assert.Equal("a", player.Match(new(HudInputKind.BattleSkill, 1))?.Id);
    }

    [Fact]
    public void PracticeIgnoresTheClockAndUnsupportedActionsAndCanReplayAfterFinishing()
    {
        var (player, time) = Create();
        player.SetMode(HudPlaybackMode.Practice);
        player.Play();
        time.Advance(30_000);
        Assert.Equal("a", player.Snapshot().NextAction?.Id);
        Assert.Null(player.Match(new(HudInputKind.ComboSkill)));
        Assert.Equal("a", player.Match(new(HudInputKind.BattleSkill, 1))?.Id);
        Assert.Equal("b", player.Match(new(HudInputKind.ComboSkill))?.Id);
        Assert.Equal("c", player.Match(new(HudInputKind.ComboSkill))?.Id);
        Assert.Equal("d", player.Match(new(HudInputKind.Attack))?.Id);
        Assert.True(player.Snapshot().IsFinished);
        Assert.Null(player.Snapshot().NextAction);
        player.Play();
        Assert.Equal("a", player.Snapshot().NextAction?.Id);
    }

    [Fact]
    public void HeldAttackCanAdvanceSuccessivePracticeActionsWithARepeatInterval()
    {
        using var zip = HudPackageTests.Zip(HudPackageTests.Plan.Replace("\"dodge\"", "\"basicAttack\""));
        var time = new ManualTime();
        var player = new HudPlayer(HudPackage.Read(zip), time);
        player.SetMode(HudPlaybackMode.Practice);
        player.Play();
        player.Match(new(HudInputKind.BattleSkill, 1));
        player.Match(new(HudInputKind.ComboSkill));
        player.Match(new(HudInputKind.ComboSkill));
        time.Advance(50);
        Assert.Equal("d", player.SetAttackHeld(true)?.Id);
        time.Advance(349);
        Assert.Null(player.SampleHeldAttack());
        player.SetAttackHeld(false, 49);
        time.Advance(1);
        Assert.Equal("e", player.SampleHeldAttack()?.Id);
        Assert.True(player.Snapshot().IsFinished);
    }

    [Fact]
    public void AnEmptyPlanCannotStart()
    {
        const string empty = """
            {"kind":"EndaxisHudPlan","schemaVersion":1,"name":"空方案","startMs":0,"endMs":1000,
             "tracks":[],"actions":[]}
            """;
        using var zip = HudPackageTests.Zip(empty);
        var player = new HudPlayer(HudPackage.Read(zip), new ManualTime());
        Assert.False(player.Play());
        player.SetMode(HudPlaybackMode.Practice);
        Assert.False(player.Play());
    }

    [Fact]
    public void UltimateHoldMustBeginAfterCountdownEvenWhenItsThresholdMatches()
    {
        using var zip = HudPackageTests.Zip(HudPackageTests.Plan
            .Replace("\"battleSkill\"", "\"ultimate\"").Replace("-500", "-900"));
        var time = new ManualTime();
        var player = new HudPlayer(HudPackage.Read(zip), time);
        player.Play();
        time.Advance(2250);
        Assert.Null(player.Match(new(HudInputKind.Ultimate, 1), timestamp: 2100, pressedAt: 1900));
        Assert.Equal("a", player.Match(new(HudInputKind.Ultimate, 1), timestamp: 2250, pressedAt: 2050)?.Id);
    }

    [Fact]
    public void DesktopPlaybackEndsAtLastActionAndReplaysFromTheBeginning()
    {
        var (player, time) = Create(new(EndAtLastAction: true));
        Assert.Equal(2200, player.PlaybackEndMs);
        Assert.True(player.Play());
        time.Advance(2500);
        Assert.Equal("a", player.Match(new(HudInputKind.BattleSkill, 1))?.Id);
        time.Advance(2700);
        Assert.Equal(2200, player.Snapshot().PositionMs);
        Assert.True(player.Snapshot().IsFinished);
        Assert.True(player.IsConfirmed("a"));
        Assert.True(player.Play());
        Assert.False(player.IsConfirmed("a"));
        Assert.Equal(-1000, player.Snapshot().PositionMs);
        player.Seek(long.MaxValue);
        Assert.Equal(2200, player.Snapshot().PositionMs);
    }

    [Fact]
    public void DesktopCanMatchHiddenTimedActions()
    {
        var (player, _) = Create(new(ShowBasic: false, MatchHiddenTimedActions: true));
        Assert.DoesNotContain(player.TimedSequence, action => action.Id == "d");
        player.Seek(1000);
        Assert.True(player.Play());
        Assert.Equal("d", player.Match(new(HudInputKind.Attack))?.Id);
        Assert.True(player.IsConfirmed("d"));
    }

    [Fact]
    public void PracticeStepChangesWhichPastActionsAreConfirmed()
    {
        var (player, _) = Create();
        player.SetMode(HudPlaybackMode.Practice);
        player.Play();
        player.Adjust(250);
        Assert.True(player.IsConfirmed("a"));
        Assert.Equal("b", player.Match(new(HudInputKind.ComboSkill))?.Id);
        Assert.True(player.IsConfirmed("b"));
        player.Adjust(-250);
        Assert.True(player.IsConfirmed("a"));
        Assert.False(player.IsConfirmed("b"));
        Assert.Equal("b", player.Snapshot().NextAction?.Id);
    }

    private static (HudPlayer Player, ManualTime Time) Create(HudPlaybackOptions? options = null)
    {
        using var zip = HudPackageTests.Zip(HudPackageTests.Plan);
        var time = new ManualTime();
        return (new HudPlayer(HudPackage.Read(zip), time, options), time);
    }

    internal sealed class ManualTime : TimeProvider
    {
        private long nowMs;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => nowMs;
        public void Advance(long milliseconds) => nowMs += milliseconds;
    }
}
