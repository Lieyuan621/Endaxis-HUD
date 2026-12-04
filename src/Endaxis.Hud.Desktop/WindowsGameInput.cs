using System.Runtime.InteropServices;

namespace Endaxis.Hud.Desktop;

internal readonly record struct WindowsControlState(int Keys, uint? ControllerSlot, ushort Buttons);

// Reads only the game's mapped controls while playback is running. It neither synthesizes input nor installs a hook.
internal sealed partial class WindowsGameInput(Func<WindowsControlState>? probe = null)
{
    private const ushort LeftShoulder = 0x100;
    private const ushort RightShoulder = 0x200;
    private const ushort X = 0x4000;
    private const int Attack = 1 << (int)LegacyKey.Attack;
    private const int SkillKeyMask = (1 << ((int)LegacyKey.Skill4 + 1)) - 1;
    internal const int AltModifier = 1 << ((int)LegacyKey.Attack + 1);
    internal const int AltWithOtherModifiers = AltModifier << 1;
    private static readonly ushort[] Skills = [X, 0x8000, 0x2000, 0x1000];
    private static readonly ushort[] Switches = [4, 1, 8, 2];
    private static readonly int[] VirtualKeys = [0x31, 0x32, 0x33, 0x34, 0x70, 0x71, 0x72, 0x73, 0x45, 0x01];
    private readonly Func<WindowsControlState> readState = probe ?? ReadState;
    private InputCapture? capture;
    private int? previousKeyboard;
    private int? previousController;
    private uint? controllerSlot;
    private bool? previousAttack;
    private long keyboardBaselineSince = long.MinValue;

    public void Start(TimeProvider clock)
    {
        if (capture is not null)
            return;
        ClearBaselines();
        capture = new InputCapture(clock, readState);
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
            var state = readState();
            ApplySample(state.Keys, state.ControllerSlot, state.Buttons, keyboard, controller, now, useBackgroundKeyboard);
            return;
        }

        while (input.TryRead(now, out var sample, out var overflow))
        {
            if (overflow)
            {
                // A stalled consumer may lose history. Release any tracked attack and establish a fresh baseline.
                keyboard.Reset(sample.Timestamp);
                controller.ResetKeys();
                ClearBaselines();
            }
            var state = sample.State;
            ApplySample(state.Keys, state.ControllerSlot, state.Buttons, keyboard, controller, sample.Timestamp,
                useBackgroundKeyboard && sample.Timestamp >= keyboardBaselineSince);
            if (!ReferenceEquals(capture, input))
                return;
        }

        keyboard.Tick(now);
        controller.Tick(now);
    }

    private static WindowsControlState ReadState()
    {
        var keys = 0;
        for (var i = 0; i < VirtualKeys.Length; i++)
            if (IsKeyDown(VirtualKeys[i]))
                keys |= 1 << i;

        if ((keys & SkillKeyMask) != 0 && IsKeyDown(0x12)) // VK_MENU (Alt)
        {
            keys |= AltModifier;
            if (IsKeyDown(0x10) || IsKeyDown(0x11) || IsKeyDown(0x5B) || IsKeyDown(0x5C))
                keys |= AltWithOtherModifiers;
        }

        for (uint slot = 0; slot < 4; slot++)
        {
            if (XInputGetState(slot, out var state) == 0)
                return new(keys, slot, state.Buttons);
        }
        return new(keys, null, 0);
    }

    private static bool IsKeyDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    internal void ApplySample(int keys, uint? slot, ushort buttons,
        LegacyKeyboard keyboard, LegacyKeyboard controller, long now, bool useBackgroundKeyboard)
    {
        var attacking = ((keys | DecodeController(buttons)) & Attack) != 0;
        var wasAttacking = previousAttack;
        previousAttack = attacking;
        // Mouse and controller X are one logical button. Resolve its edge before skill, combo or switch edges.
        if (wasAttacking.HasValue && wasAttacking != attacking)
            keyboard.Set(LegacyKey.Attack, attacking, now);

        keyboard.Tick(now);
        if (controllerSlot == slot)
            controller.Tick(now);
        if (useBackgroundKeyboard)
            ApplyChanges(previousKeyboard, keys, keyboard, now);
        previousKeyboard = keys;
        SetControllerState(slot, buttons, controller, now);
    }

    internal void SetControllerState(uint? slot, ushort buttons, LegacyKeyboard decoder, long now)
    {
        var next = DecodeController(buttons);
        if (controllerSlot != slot)
            decoder.ResetKeys();
        else
            ApplyChanges(previousController, next, decoder, now);
        controllerSlot = slot;
        previousController = next;
    }

    private static void ApplyChanges(int? previous, int next, LegacyKeyboard decoder, long now)
    {
        if (previous is not { } last)
            return;
        var changed = next ^ last;
        for (var i = 0; i < (int)LegacyKey.Attack; i++)
        {
            var bit = 1 << i;
            if ((changed & bit) == 0)
                continue;

            var key = (LegacyKey)i;
            var pressed = (next & bit) != 0;
            var altDigit = pressed && key <= LegacyKey.Skill4 && (next & AltModifier) != 0;
            if (!altDigit || (next & AltWithOtherModifiers) == 0)
                decoder.Set(key, pressed, now, directUltimate: altDigit);
        }
    }

    public void ResetKeyboard()
    {
        keyboardBaselineSince = capture?.Clock.GetTimestamp() ?? long.MinValue;
    }

    public void Reset()
    {
        Stop();
        ClearBaselines();
        keyboardBaselineSince = long.MinValue;
    }

    private void ClearBaselines()
    {
        previousKeyboard = null;
        previousController = null;
        controllerSlot = null;
        previousAttack = null;
    }

    internal static int DecodeController(ushort buttons)
    {
        var mapped = (buttons & RightShoulder) != 0 ? 1 << (int)LegacyKey.Combo : 0;
        if ((buttons & LeftShoulder) == 0)
            return mapped | ((buttons & X) != 0 ? Attack : 0);

        for (var slot = 0; slot < Skills.Length; slot++)
        {
            if ((buttons & Skills[slot]) != 0)
                mapped |= 1 << ((int)LegacyKey.Skill1 + slot);
            if ((buttons & Switches[slot]) != 0)
                mapped |= 1 << ((int)LegacyKey.Switch1 + slot);
        }
        return mapped;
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
