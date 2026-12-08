using Endaxis.Hud.Core;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class WindowsSampleParityTests
{
    private static readonly UInt128 MouseAttack = HudBindings.Default.KeyboardBit(1);
    private static readonly UInt128 KeyboardCombo = HudBindings.Default.KeyboardBit('E');

    [Fact]
    public void BackgroundAltDigitEmitsAnUltimateOnThePressEdgeOnly()
    {
        var alt = HudBindings.Default.KeyboardBit(164);
        var ctrl = HudBindings.Default.KeyboardBit(162);
        var digit = HudBindings.Default.KeyboardBit('3');
        var events = new List<LegacyHudInput>();
        var keyboard = new LegacyKeyboard(events.Add);
        var controller = new LegacyKeyboard(_ => { });
        var input = new WindowsGameInput();
        input.ApplySample(new(0, null, 0), keyboard, controller, 0, useBackgroundKeyboard: true);
        input.ApplySample(new(alt, null, 0), keyboard, controller, 5, useBackgroundKeyboard: true);
        input.ApplySample(new(alt | digit, null, 0), keyboard, controller, 10, useBackgroundKeyboard: true);
        Assert.Equal(new HudInput(HudInputKind.Ultimate, 3), Assert.Single(events).Input);
        input.ApplySample(new(digit, null, 0), keyboard, controller, 20, useBackgroundKeyboard: true);
        input.ApplySample(new(digit, null, 0), keyboard, controller, 260, useBackgroundKeyboard: true);
        input.ApplySample(new(0, null, 0), keyboard, controller, 270, useBackgroundKeyboard: true);
        input.ApplySample(new(alt | ctrl | digit, null, 0), keyboard, controller, 300, useBackgroundKeyboard: true);
        input.ApplySample(new(0, null, 0), keyboard, controller, 310, useBackgroundKeyboard: true);
        var ultimate = Assert.Single(events);
        Assert.Equal(10, ultimate.Timestamp);
        Assert.Null(ultimate.PressedAt);
    }
    private const ushort ControllerAttack = 0x4000;
    private const ushort ControllerCombo = 0x0200;

    [Fact]
    public void AttackStaysHeldThroughAnExactDeviceHandoffAndDisconnect()
    {
        var events = new List<LegacyHudInput>();
        var keyboard = new LegacyKeyboard(events.Add);
        var controller = new LegacyKeyboard(events.Add);
        var input = new WindowsGameInput();
        input.ApplySample(new(0, 0, 0), keyboard, controller, 0, useBackgroundKeyboard: true);
        input.ApplySample(new(MouseAttack, 0, 0), keyboard, controller, 10, useBackgroundKeyboard: true);
        keyboard.ResetKeys();
        input.ResetKeyboard();
        input.ApplySample(new(0, 0, ControllerAttack), keyboard, controller, 20, useBackgroundKeyboard: false);
        input.ApplySample(new(MouseAttack, null, 0), keyboard, controller, 30, useBackgroundKeyboard: true);
        input.ApplySample(new(0, null, 0), keyboard, controller, 40, useBackgroundKeyboard: true);

        Assert.Equal(new[]
        {
            new LegacyHudInput(new(HudInputKind.Attack), 10, true),
            new LegacyHudInput(new(HudInputKind.Attack), 40, false),
        }, events);
    }

    [Fact]
    public async Task BackgroundProbeKeepsShortTransitionsUntilTheOwnerThreadDrainsThem()
    {
        var count = 0;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = new WindowsGameInput(probe: () =>
        {
            var sample = Interlocked.Increment(ref count);
            if (sample == 4)
                completed.SetResult();
            var keys = sample == 2 ? MouseAttack | KeyboardCombo : 0;
            return new WindowsControlState(keys, 0, 0);
        });
        var events = new List<LegacyHudInput>();
        var keyboard = new LegacyKeyboard(events.Add, TimeProvider.System.TimestampFrequency);
        var controller = new LegacyKeyboard(events.Add, TimeProvider.System.TimestampFrequency);
        try
        {
            input.Start(TimeProvider.System);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Empty(events);
            input.Sample(keyboard, controller, TimeProvider.System.GetTimestamp(), useBackgroundKeyboard: true);
            Assert.Equal(new[]
            {
                (HudInputKind.Attack, (bool?)true),
                (HudInputKind.ComboSkill, (bool?)null),
                (HudInputKind.Attack, (bool?)false),
            }, events.Select(e => (e.Input.Kind, e.Pressed)));
            Assert.Equal(events[0].Timestamp, events[1].Timestamp);
            Assert.True(events[0].Timestamp < events[2].Timestamp);
        }
        finally
        {
            input.Stop();
        }
    }

    [Fact]
    public async Task StoppingCaptureDiscardsUnappliedTransitionsBeforeRestart()
    {
        var firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var restarting = 0;
        var input = new WindowsGameInput(probe: () =>
        {
            if (Volatile.Read(ref restarting) != 0)
            {
                secondReady.TrySetResult();
                return new WindowsControlState(0, 0, 0);
            }
            var sample = Interlocked.Increment(ref count);
            if (sample >= 3)
                firstReady.TrySetResult();
            return new WindowsControlState(sample == 2 ? MouseAttack : 0, 0, 0);
        });
        var events = new List<LegacyHudInput>();
        var keyboard = new LegacyKeyboard(events.Add, TimeProvider.System.TimestampFrequency);
        var controller = new LegacyKeyboard(events.Add, TimeProvider.System.TimestampFrequency);
        try
        {
            input.Start(TimeProvider.System);
            await firstReady.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            input.Stop();
            Volatile.Write(ref restarting, 1);
            input.Start(TimeProvider.System);
            await secondReady.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            input.Sample(keyboard, controller, TimeProvider.System.GetTimestamp(), useBackgroundKeyboard: true);

            Assert.Empty(events);
        }
        finally
        {
            input.Stop();
        }
    }

    [Fact]
    public async Task FocusChangeSuppressesQueuedKeyboardEdgesButPreservesControllerEdges()
    {
        var beforeFocus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var afterFocus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var beforeCount = 0;
        var afterCount = 0;
        var changedFocus = 0;
        var input = new WindowsGameInput(probe: () =>
        {
            if (Volatile.Read(ref changedFocus) != 0)
            {
                if (Interlocked.Increment(ref afterCount) == 2)
                    afterFocus.SetResult();
                return new WindowsControlState(KeyboardCombo, 0, 0);
            }
            var sample = Interlocked.Increment(ref beforeCount);
            if (sample == 4)
                beforeFocus.SetResult();
            return sample == 2 ? new WindowsControlState(KeyboardCombo, 0, ControllerCombo) : new(0, 0, 0);
        });
        var events = new List<string>();
        var keyboard = new LegacyKeyboard(_ => events.Add("keyboard"), TimeProvider.System.TimestampFrequency);
        var controller = new LegacyKeyboard(_ => events.Add("controller"), TimeProvider.System.TimestampFrequency);
        try
        {
            input.Start(TimeProvider.System);
            await beforeFocus.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            keyboard.ResetKeys();
            input.ResetKeyboard();
            Volatile.Write(ref changedFocus, 1);
            await afterFocus.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            input.Sample(keyboard, controller, TimeProvider.System.GetTimestamp(), useBackgroundKeyboard: true);

            Assert.Equal(new[] { "controller", "keyboard" }, events);
        }
        finally
        {
            input.Stop();
        }
    }
}
