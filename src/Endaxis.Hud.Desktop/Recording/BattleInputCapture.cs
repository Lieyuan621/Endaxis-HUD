using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Endaxis.Hud.Desktop.Recording;

/// <summary>在 HUD 的 Windows 消息线程上采集游戏前台的键鼠与手柄输入。</summary>
internal sealed class BattleInputCapture(Window window, IReadOnlyDictionary<int, string> keyMap,
    Action<CaptureSample> receive, Action<Exception> reportError) : IRecordingCapture
{
    private const int WmInput = 0x00ff;
    private const uint RidInput = 0x10000003;
    private const uint RidevInputSink = 0x100;
    private const uint RidevRemove = 0x1;
    private static readonly int[] MouseKeys = [1, 2, 4, 5, 6];
    private static readonly string?[] PadButtons =
    [
        "DpadUp", "DpadDown", "DpadLeft", "DpadRight", "Start", "Back", "LeftStick", "RightStick",
        "LeftShoulder", "RightShoulder", null, null, "A", "B", "X", "Y"
    ];
    private static readonly string[] PadIds = ["pad1", "pad2", "pad3", "pad4"];
    private readonly Pad?[] previousPads = new Pad?[PadIds.Length];
    private readonly HashSet<int> down = [];
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(8) };
    private uint cachedForegroundPid = uint.MaxValue;
    private bool cachedIsGame, registered, started, focused, disposed, failed;
    private long pendingX, pendingY, lastMotionTime;
    private long NowUs => clock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice
    {
        public ushort Page, Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Pad
    {
        public uint Packet;
        public ushort Buttons;
        public byte LT, RT;
        public short LX, LY, RX, RY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr raw, uint cmd, IntPtr data, ref uint size, uint header);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);
    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint index, out Pad state);

    public bool IsGameFocused
    {
        get
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid == cachedForegroundPid) return cachedIsGame;
            cachedForegroundPid = pid;
            cachedIsGame = false;
            if (pid != 0)
            {
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    cachedIsGame = process.ProcessName.Equals("Endfield", StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or Win32Exception)
                {
                    // The foreground process may have exited before we could read its name.
                }
            }
            return cachedIsGame;
        }
    }

    public void Start()
    {
        if (disposed) throw new ObjectDisposedException(nameof(BattleInputCapture));
        if (started) throw new InvalidOperationException("录制已开始。");
        try
        {
            if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } native)
                throw new PlatformNotSupportedException("战斗录制目前支持 Windows。");
            if (!RegisterDevices(RidevInputSink, native.Handle))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            registered = true;
            Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);
            clock.Start();
            UpdateFocus();
            if (!disposed)
            {
                timer.Tick += Poll;
                timer.Start();
            }
        }
        catch
        {
            DisposeResources();
            throw;
        }
    }

    private bool RegisterDevices(uint flags, IntPtr target) => RegisterRawInputDevices(
        [new() { Page = 1, Usage = 2, Flags = flags, Target = target },
         new() { Page = 1, Usage = 6, Flags = flags, Target = target }],
        2, (uint)Marshal.SizeOf<RawDevice>());

    private void DisposeResources()
    {
        disposed = true;
        timer.Stop();
        timer.Tick -= Poll;
        if (registered)
        {
            Win32Properties.RemoveWndProcHookCallback(window, OnWindowMessage);
            if (!RegisterDevices(RidevRemove, IntPtr.Zero))
                reportError(new Win32Exception(Marshal.GetLastWin32Error()));
            registered = false;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        DisposeResources();
        if (started)
        {
            FlushMotion();
            receive(new(NowUs, CaptureSampleKind.Ended, []));
        }
    }

    private void Poll(object? sender, EventArgs e)
    {
        if (disposed || failed) return;
        try
        {
            if (!UpdateFocus()) return;
            FlushMotion();
            PollPads();
        }
        catch (Exception error) when (BattleRecordingSession.IsExpectedError(error))
        {
            failed = true;
            reportError(error);
        }
    }

    private bool UpdateFocus()
    {
        bool next = IsGameFocused;
        if (started && next == focused) return focused;
        FlushMotion();
        down.Clear();
        Array.Clear(previousPads, 0, previousPads.Length);
        focused = next;
        var kind = !started ? CaptureSampleKind.Started :
            focused ? CaptureSampleKind.FocusGained : CaptureSampleKind.FocusLost;
        started = true;
        List<CapturedChange> changes = [];
        List<string> connected = [];
        List<string> disconnected = [];
        if (focused)
        {
            foreach (int key in keyMap.Keys)
                if ((GetAsyncKeyState(key) & 0x8000) != 0) AddEdge(key, true, changes);
            ReadPads(changes, connected, disconnected);
            // 重获焦点时重新报告四个槽位，以覆盖失焦期间拔出的手柄。
            foreach (string id in PadIds)
                if (!connected.Contains(id)) disconnected.Add(id);
        }
        receive(new(NowUs, kind, changes, Connected: connected, Disconnected: disconnected, Focused: focused));
        return focused;
    }

    private static void AddMotion(List<CapturedChange> changes, long x, long y)
    {
        if (x != 0) changes.Add(new("mouse", "DeltaX", x));
        if (y != 0) changes.Add(new("mouse", "DeltaY", y));
    }

    private void FlushMotion()
    {
        if (pendingX == 0 && pendingY == 0) return;
        List<CapturedChange> changes = [];
        AddMotion(changes, pendingX, pendingY);
        pendingX = pendingY = 0;
        receive(new(lastMotionTime, CaptureSampleKind.Sample, changes));
    }

    private void AddEdge(int key, bool pressed, List<CapturedChange> changes)
    {
        if (keyMap.TryGetValue(key, out var code) && (pressed ? down.Add(key) : down.Remove(key)))
            changes.Add(new(key <= 6 ? "mouse" : "keyboard", code, pressed ? 1 : 0));
    }

    private nint OnWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmInput || disposed || failed)
            return 0;
        try
        {
            if (UpdateFocus())
                ReadRaw(lParam);
        }
        catch (Exception error) when (BattleRecordingSession.IsExpectedError(error))
        {
            failed = true;
            reportError(error);
        }
        // Leave WM_INPUT cleanup to the window's default procedure.
        return 0;
    }

    private void ReadRaw(IntPtr raw)
    {
        uint header = (uint)(8 + IntPtr.Size * 2), size = 0;
        if (GetRawInputData(raw, RidInput, IntPtr.Zero, ref size, header) != 0 || size <= header) return;
        IntPtr data = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (GetRawInputData(raw, RidInput, data, ref size, header) == size)
                DecodePacket(Marshal.ReadInt32(data), IntPtr.Add(data, (int)header));
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    internal void DecodePacket(int type, IntPtr body)
    {
        List<CapturedChange> changes = [];
        if (type == 1)
        {
            int flags = (ushort)Marshal.ReadInt16(body, 2);
            int key = (ushort)Marshal.ReadInt16(body, 6);
            key = key switch
            {
                16 => Marshal.ReadInt16(body) == 0x36 ? 161 : 160,
                17 => (flags & 2) != 0 ? 163 : 162,
                18 => (flags & 2) != 0 ? 165 : 164,
                _ => key
            };
            AddEdge(key, (flags & 1) == 0, changes);
        }
        else if (type == 0)
        {
            int flags = (ushort)Marshal.ReadInt16(body, 4);
            if (flags != 0) FlushMotion();
            for (int i = 0; i < MouseKeys.Length; i++)
            {
                bool pressed = (flags & (1 << (2 * i))) != 0;
                if (pressed) AddEdge(MouseKeys[i], true, changes);
                if ((flags & (2 << (2 * i))) == 0) continue;
                if (pressed && changes.Count != 0)
                {
                    // A tap in one packet still has two distinct edges.
                    receive(new(NowUs, CaptureSampleKind.Sample, changes));
                    changes = [];
                }
                AddEdge(MouseKeys[i], false, changes);
            }
            short wheel = Marshal.ReadInt16(body, 6);
            if (wheel != 0 && (flags & 0xc00) != 0)
                changes.Add(new("mouse", (flags & 0x400) != 0 ? "WheelY" : "WheelX", wheel));
            if ((Marshal.ReadInt16(body) & 1) == 0)
            {
                int x = Marshal.ReadInt32(body, 12), y = Marshal.ReadInt32(body, 16);
                if (changes.Count != 0) AddMotion(changes, x, y);
                else if (x != 0 || y != 0)
                {
                    pendingX += x;
                    pendingY += y;
                    lastMotionTime = NowUs;
                }
            }
        }
        if (changes.Count == 0) return;
        FlushMotion();
        receive(new(NowUs, CaptureSampleKind.Sample, changes));
    }

    private void PollPads()
    {
        List<CapturedChange> changes = [];
        List<string> connected = [], disconnected = [];
        ReadPads(changes, connected, disconnected);
        if (changes.Count == 0 && connected.Count == 0 && disconnected.Count == 0) return;
        receive(new(NowUs, CaptureSampleKind.Sample, changes, Connected: connected, Disconnected: disconnected));
    }

    private void ReadPads(List<CapturedChange> changes, List<string> connected, List<string> disconnected)
    {
        for (int i = 0; i < previousPads.Length; i++)
            ApplyPad(i, XInputGetState((uint)i, out var pad) == 0 ? pad : null, changes, connected, disconnected);
    }

    internal void ApplyPad(int index, Pad? current, List<CapturedChange> changes, List<string> connected,
        List<string> disconnected)
    {
        string id = PadIds[index];
        var previous = previousPads[index];
        if (current is not {} next)
        {
            if (previous.HasValue) disconnected.Add(id);
            previousPads[index] = null;
            return;
        }
        if (previous?.Packet == next.Packet) return;
        if (!previous.HasValue) connected.Add(id);
        var last = previous.GetValueOrDefault();
        int changedButtons = last.Buttons ^ next.Buttons;
        for (int i = 0; i < PadButtons.Length; i++)
            if ((changedButtons & (1 << i)) != 0 && PadButtons[i] is {} code)
                changes.Add(new(id, code, (next.Buttons >> i) & 1));
        if (next.LT != last.LT) changes.Add(new(id, "LeftTrigger", next.LT / 255.0));
        if (next.RT != last.RT) changes.Add(new(id, "RightTrigger", next.RT / 255.0));
        next.LX = Stick("LeftX", next.LX, last.LX);
        next.LY = Stick("LeftY", next.LY, last.LY);
        next.RX = Stick("RightX", next.RX, last.RX);
        next.RY = Stick("RightY", next.RY, last.RY);
        previousPads[index] = next;

        short Stick(string axis, short value, short before)
        {
            // Compare against the last published position so slow movement accumulates.
            if (value == before || (previous.HasValue && value is not (0 or short.MaxValue or short.MinValue) &&
                Math.Abs(value - before) < 256)) return before;
            changes.Add(new(id, axis, value / (value < 0 ? 32768.0 : 32767.0)));
            return value;
        }
    }
}
