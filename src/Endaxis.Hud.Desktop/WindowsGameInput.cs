using System.Numerics;
using System.Runtime.InteropServices;
using Endaxis.Hud.Desktop.Recording;

namespace Endaxis.Hud.Desktop;

internal readonly record struct WindowsControlState(UInt128 Keys, uint? ControllerSlot, ushort Buttons,
    byte LeftTrigger = 0, byte RightTrigger = 0);

// Polls the configured controls on a worker while playback is running.
internal sealed partial class WindowsGameInput(HudBindings? bindings = null, Func<WindowsControlState>? probe = null)
{
    private const int Attack = 1 << (int)LegacyKey.Attack;
    private readonly ChordTracker keyboardChords = new((bindings ?? HudBindings.Default).Keyboard);
    private readonly ChordTracker controllerChords = new((bindings ?? HudBindings.Default).Gamepad);
    private readonly (int VirtualKey, UInt128 Bit)[] polledControls = (bindings ?? HudBindings.Default).PolledControls;
    private InputCapture? capture;
    private int previousKeyboard;
    private int previousController;
    private bool keyboardHasBaseline;
    private uint? controllerSlot;
    private uint controllerControls;
    private bool? previousAttack;
    private long keyboardBaselineSince = long.MinValue;

    public void Start(TimeProvider clock)
    {
        if (capture is not null)
            return;
        ClearBaselines();
        capture = new InputCapture(clock, probe ?? ReadState);
    }

    public void Stop()
    {
        capture?.Stop();
        capture = null;
    }

    public void Sample(LegacyKeyboard keyboard, LegacyKeyboard controller, long now, bool useBackgroundKeyboard)
    {
        if (capture is not { } input)
        {
            ApplySample(probe?.Invoke() ?? ReadState(), keyboard, controller, now, useBackgroundKeyboard);
            return;
        }

        while (input.TryRead(now, out var sample, out var overflow))
        {
            if (overflow)
            {
                // Release held input after a gap and use the next sample as the new baseline.
                keyboard.Reset(sample.Timestamp);
                controller.ResetKeys();
                ClearBaselines();
            }
            ApplySample(sample.State, keyboard, controller, sample.Timestamp,
                useBackgroundKeyboard && sample.Timestamp >= keyboardBaselineSince);
            if (!ReferenceEquals(capture, input))
                return;
        }

        keyboard.Tick(now);
        controller.Tick(now);
    }

    private WindowsControlState ReadState()
    {
        var keys = UInt128.Zero;
        foreach (var (key, bit) in polledControls)
            if ((GetAsyncKeyState(key) & 0x8000) != 0)
                keys |= bit;

        return ReadController() with { Keys = keys };
    }

    internal static WindowsControlState ReadController()
    {
        for (uint slot = 0; slot < 4; slot++)
            if (XInputGetState(slot, out var state) == 0)
                return new(0, slot, state.Buttons, state.LeftTrigger, state.RightTrigger);
        return default;
    }

    internal void ApplySample(WindowsControlState state,
        LegacyKeyboard keyboard, LegacyKeyboard controller, long now, bool useBackgroundKeyboard)
    {
        var nextKeyboard = 0;
        if (!keyboardHasBaseline || !useBackgroundKeyboard)
        {
            keyboard.ResetKeys();
            keyboardChords.Reset(state.Keys);
            keyboardHasBaseline = true;
        }
        else
        {
            nextKeyboard = keyboardChords.Update(state.Keys);
        }

        var sameController = controllerSlot == state.ControllerSlot;
        controllerControls = PadControls(state, sameController ? controllerControls : 0);
        var nextController = 0;
        if (!sameController)
        {
            controller.ResetKeys();
            controllerChords.Reset(controllerControls);
        }
        else
        {
            nextController = controllerChords.Update(controllerControls);
        }
        controllerSlot = state.ControllerSlot;

        var attacking = ((nextKeyboard | nextController) & Attack) != 0;
        var wasAttacking = previousAttack;
        previousAttack = attacking;
        // Resolve the shared attack edge before any other action in the sample.
        if (wasAttacking.HasValue && wasAttacking != attacking)
            keyboard.Set(LegacyKey.Attack, attacking, now);

        keyboard.Tick(now);
        controller.Tick(now);
        if (useBackgroundKeyboard)
            ApplyChanges(previousKeyboard & ~Attack, nextKeyboard & ~Attack, keyboard, now);
        if (sameController)
            ApplyChanges(previousController & ~Attack, nextController & ~Attack, controller, now);
        previousKeyboard = nextKeyboard;
        previousController = nextController;
    }

    internal static void ApplyChanges(int previous, int next, LegacyKeyboard decoder, long now)
    {
        var changed = next ^ previous;
        while (changed != 0)
        {
            var index = BitOperations.TrailingZeroCount((uint)changed);
            var bit = 1 << index;
            decoder.Set((LegacyKey)index, (next & bit) != 0, now);
            changed &= ~bit;
        }
    }

    public void ResetKeyboard()
    {
        keyboardBaselineSince = capture?.Clock.GetTimestamp() ?? long.MinValue;
        keyboardHasBaseline = false;
    }

    public void Reset()
    {
        Stop();
        ClearBaselines();
        keyboardBaselineSince = long.MinValue;
    }

    private void ClearBaselines()
    {
        previousKeyboard = 0;
        previousController = 0;
        keyboardHasBaseline = false;
        keyboardChords.Reset(0);
        controllerChords.Reset(0);
        controllerSlot = null;
        controllerControls = 0;
        previousAttack = null;
    }

    internal static uint PadControls(WindowsControlState state, uint previous)
    {
        if (state.ControllerSlot is null)
            return 0;

        const uint left = 1u << 16, right = 1u << 17;
        var controls = (uint)state.Buttons;
        if (IsDown(state.LeftTrigger, left)) controls |= left;
        if (IsDown(state.RightTrigger, right)) controls |= right;
        return controls;

        bool IsDown(byte value, uint bit) => value / 255d >= Bindings.TriggerPressPoint ||
            ((previous & bit) != 0 && value / 255d > Bindings.TriggerReleasePoint);
    }

    private readonly record struct CapturedInput(WindowsControlState State, long Timestamp);

    private sealed class InputCapture
    {
        private const int Capacity = 256;
        private readonly PeriodicTimer timer = new(TimeSpan.FromMilliseconds(8));
        private readonly Queue<CapturedInput> sampleQueue = new();
        private bool stopped;
        private bool overflow;

        public InputCapture(TimeProvider clock, Func<WindowsControlState> probe)
        {
            Clock = clock;
            _ = Task.Run(() => Run(probe));
        }

        public TimeProvider Clock { get; }

        public void Stop()
        {
            Volatile.Write(ref stopped, true);
            timer.Dispose();
        }

        public bool TryRead(long until, out CapturedInput sample, out bool discarded)
        {
            lock (sampleQueue)
            {
                discarded = false;
                if (!sampleQueue.TryPeek(out sample) || sample.Timestamp > until)
                    return false;
                sampleQueue.Dequeue();
                discarded = overflow;
                overflow = false;
                return true;
            }
        }

        private async Task Run(Func<WindowsControlState> probe)
        {
            WindowsControlState? last = null;
            while (!Volatile.Read(ref stopped))
            {
                var state = probe();
                if (state != last)
                {
                    var sample = new CapturedInput(state, Clock.GetTimestamp());
                    lock (sampleQueue)
                    {
                        if (sampleQueue.Count == Capacity)
                        {
                            sampleQueue.Dequeue();
                            overflow = true;
                        }
                        sampleQueue.Enqueue(sample);
                    }
                    last = state;
                }
                if (!await timer.WaitForNextTickAsync().ConfigureAwait(false))
                    break;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputGetState(uint index, out XInputState state);
}
