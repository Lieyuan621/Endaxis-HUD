using Endaxis.Hud.Core;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class LegacyHudRulesTests
{
    [Fact]
    public void EnemyStateEndsInclusivelyOnlyForLifecycleTermination()
    {
        var buff = new HudEnemyBuff("a", "stack", "失衡", 100, 200, 1, EndReason: "stackChanged");
        Assert.True(HudWindow.IsBuffPhaseVisible(buff, 199));
        Assert.False(HudWindow.IsBuffPhaseVisible(buff, 200));
        Assert.False(HudWindow.IsBuffPhaseVisible(buff with { EndReason = "targetChanged" }, 200));
        Assert.True(HudWindow.IsBuffPhaseVisible(buff with { EndReason = "expired" }, 200));
    }

    [Fact]
    public void ControllerUsesDifferentActionsWithAndWithoutLeftShoulder()
    {
        Assert.Equal(1 << (int)LegacyKey.Attack, WindowsGameInput.DecodeController(0x4000));
        Assert.Equal(1 << (int)LegacyKey.Skill1, WindowsGameInput.DecodeController(0x4100));
        Assert.Equal((1 << (int)LegacyKey.Switch2) | (1 << (int)LegacyKey.Combo),
            WindowsGameInput.DecodeController(0x301));
    }

    [Fact]
    public void SingleRowDisplaysMoreThanFourActionsAtTheSameTime()
    {
        var actions = Enumerable.Range(0, 8).Select(i =>
            new HudAction($"cue:{i}", "a", "battleSkill", "战技", 1000, 1000)).ToArray();
        var frame = new LegacyCueTimeline(actions, actions).Project(HudPlaybackMode.Timed, 1000, 0, 700);
        Assert.Equal(actions.Length, frame.NextGroupCount);
        Assert.Equal(actions.Select(cue => cue.Id), frame.Cues.Select(cue => cue.Action.Id));
        Assert.Equal(actions.Length - 1, frame.Connections.Count);
        foreach (var (edge, (left, right)) in frame.Connections.Zip(frame.Cues.Zip(frame.Cues.Skip(1))))
        {
            Assert.Equal(left.CenterX, edge.Left);
            Assert.Equal(right.CenterX, edge.Right);
            Assert.True(edge.Right - edge.Left >= 68);
        }
    }

    [Fact]
    public void SkillTapUsesPressTimeAndHoldUsesTheThreshold()
    {
        var events = new List<LegacyHudInput>();
        var input = new LegacyKeyboard(events.Add);
        input.Set(LegacyKey.Skill2, true, 100);
        input.Tick(299);
        Assert.Empty(events);
        input.Set(LegacyKey.Skill2, false, 299);
        Assert.Equal(new LegacyHudInput(new(HudInputKind.BattleSkill, 2), 100), Assert.Single(events));

        input.Set(LegacyKey.Skill4, true, 500);
        input.Tick(750);
        input.Set(LegacyKey.Skill4, false, 900);
        Assert.Equal(2, events.Count);
        Assert.Equal(new LegacyHudInput(new(HudInputKind.Ultimate, 4), 700, PressedAt: 500), events[1]);
    }

    [Fact]
    public void AutomaticCueHeightAdaptsToScreenAndRowCount()
    {
        Assert.Equal(94, HudCueSizing.GetRowHeight(null, 94, 720, 1));
        Assert.Equal(71, HudCueSizing.GetRowHeight(null, 94, 720, 4));
        Assert.Equal(87, HudCueSizing.GetRowHeight(null, 94, 1080, 4));
        Assert.Equal(94, HudCueSizing.GetRowHeight(null, 94, 1440, 4));
        Assert.Equal(110, HudCueSizing.GetRowHeight(110, 94, 720, 4));
    }

    [Fact]
    public void WideTimedTimelineShowsMoreFutureCuesWithoutSpeedingUpTheirTravel()
    {
        HudAction[] actions =
        [
            new("near", "a", "battleSkill", "First", 1000, 1000),
            new("later", "a", "comboSkill", "Later", 6000, 6000),
        ];
        var timeline = new LegacyCueTimeline(actions, []);
        var narrow = timeline.Project(HudPlaybackMode.Timed, 0, 0, 720);
        var wide = timeline.Project(HudPlaybackMode.Timed, 0, 0, 1920);
        var ultrawide = timeline.Project(HudPlaybackMode.Timed, 0, 0, 3840);
        var slower = timeline.Project(HudPlaybackMode.Timed, 0, 0, 1920, secondsAhead: 10);

        Assert.InRange(wide.Cues[0].CenterX - wide.GateX, 200, 220.01);
        Assert.Equal(wide.Cues[0].CenterX - wide.GateX, ultrawide.Cues[0].CenterX - ultrawide.GateX, 8);
        Assert.True(slower.Cues[0].CenterX - slower.GateX < wide.Cues[0].CenterX - wide.GateX);
        Assert.DoesNotContain(narrow.Cues, cue => cue.Action.Id == "later");
        Assert.Contains(wide.Cues, cue => cue.Action.Id == "later");
        Assert.Contains(wide.Ticks, tick => tick.Seconds == 6);
        var onTime = timeline.Project(HudPlaybackMode.Timed, 1000, 0, 1920);
        Assert.Equal(onTime.GateX, onTime.Cues[0].CenterX);
    }

    [Fact]
    public void ControllerHoldKeycapsAreIncludedInSingleRowSpacing()
    {
        HudAction[] actions =
        [
            new("one", "a", "ultimate", "First", 1000, 1000),
            new("two", "b", "ultimate", "Second", 1400, 1400),
        ];
        var timeline = new LegacyCueTimeline(actions, []);
        var keyboard = timeline.Project(HudPlaybackMode.Timed, 1000, 0, 1920);
        Assert.Equal(2, keyboard.Cues.Count);
        var gamepad = timeline.Project(HudPlaybackMode.Timed, 1000, 0, 1920, gamepadKeycaps: true);
        Assert.Equal(2, gamepad.Cues.Count);
        Assert.True(gamepad.Cues[1].CenterX - gamepad.Cues[0].CenterX >= 104);
        Assert.Empty(gamepad.Connections);
    }

    [Fact]
    public void TimedCuesPassThroughTheGateWhilePracticeCuesAreEvenlySpaced()
    {
        var plan = new HudPlan("test", 0, 5000, [new("a", 1, "A")],
            [
                new("one", "a", "battleSkill", "First", 1000, 1000),
                new("same", "a", "comboSkill", "Same frame", 1000, 1000),
                new("adjacent", "a", "ultimate", "Adjacent frame", 1033, 1033),
                new("late", "a", "switch", "Later", 4000, 4000)
            ], null);
        var timeline = new LegacyCueTimeline(plan.Actions, plan.Actions);
        var before = timeline.Project(HudPlaybackMode.Timed, 800, 0, 700);
        var now = timeline.Project(HudPlaybackMode.Timed, 1000, 0, 700);
        var nearby = now.Cues.Where(cue => cue.Action.StartMs < 2000).ToArray();
        Assert.Equal(["one", "same", "adjacent"], nearby.Select(cue => cue.Action.Id));
        Assert.Equal(2, now.Connections.Count);
        Assert.All(nearby.Zip(nearby.Skip(1)), pair =>
            Assert.True(pair.Second.CenterX - pair.First.CenterX >= 48));
        var next = now.Cues.Single(cue => cue.Action.Id == "one");
        Assert.Equal(now.GateX, next.CenterX);
        var movement = before.Cues.Single(cue => cue.Action.Id == "one").CenterX - now.GateX;
        Assert.True(movement > 0);
        foreach (var cue in nearby)
            Assert.Equal(movement, before.Cues.Single(previous => previous.Action.Id == cue.Action.Id).CenterX - cue.CenterX, 8);
        Assert.Equal(["one", "same"], now.NextGroup.Select(cast => cast.Id));
        Assert.Equal(["one", "same"], nearby.Where(cue => cue.IsUpcoming).Select(cue => cue.Action.Id));
        var adjacent = timeline.Project(HudPlaybackMode.Timed, 1033, 0, 700);
        Assert.Equal("adjacent", Assert.Single(adjacent.NextGroup).Id);
        Assert.Equal("adjacent", Assert.Single(adjacent.Cues, cue => cue.IsUpcoming).Action.Id);
        Assert.True(adjacent.Cues.Single(cue => cue.Action.Id == "one").IsPast);

        var practice = timeline.Project(HudPlaybackMode.Practice, 4000, 1, 700);
        Assert.Empty(practice.Connections);
        Assert.Equal(practice.GateX, practice.Cues.Single(cue => cue.Action.Id == "same").CenterX);
        var ordered = practice.Cues.Select(cue => cue.CenterX).Order().ToArray();
        Assert.Equal(ordered[1] - ordered[0], ordered[2] - ordered[1], 8);
        Assert.Equal("same", Assert.Single(practice.NextGroup).Id);
    }

    [Fact]
    public void SingleRowShowsEachNormalAttackAndKeySkill()
    {
        HudAction[] actions =
        [
            new("attack1", "a", "basicAttack", "A1", 1000, 1000),
            new("attack2", "a", "basicAttack", "A2", 1033, 1033),
            new("skill", "a", "battleSkill", "战技", 1100, 1100),
            new("heavy", "a", "basicAttack", "重击", 1166, 1166, HeavyAttack: true),
        ];
        var frame = new LegacyCueTimeline(actions, []).Project(HudPlaybackMode.Timed, 1033, 0, 1920);
        Assert.Equal(["attack1", "attack2", "skill", "heavy"], frame.Cues.Select(cue => cue.Action.Id));
        Assert.True(frame.Cues[1].IsUpcoming);
    }
}
