using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Endaxis.Hud.Desktop;

internal sealed partial class WindowsOverlay : IDisposable
{
    private const int ExtendedStyleIndex = -20;
    private const int Layered = 0x00080000;
    private const int Transparent = 0x00000020;
    private const int NoActivate = 0x08000000;
    private const int OverlayStyle = Layered | Transparent | NoActivate;
    private const uint SetLayeredAlpha = 2;
    private const uint ApplyFrameOnly = 0x0037; // Keep position, size, z-order, and activation.
    private const uint HotKeyMessage = 0x0312;
    private const uint ControlAltNoRepeat = 0x4003;
    private const int LockHotKey = 1;
    private const int PlaybackHotKey = 2;
    private const int RecordingHotKey = 8;

    private readonly Window window;
    private readonly nint handle;
    private readonly Dictionary<int, (uint Key, string Name, Action Command)> shortcuts = [];
    private readonly HashSet<int> registered = [];
    private readonly List<string> unavailableShortcuts = [];
    private int? styleBeforeLock;
    private bool shortcutsSuspended;
    private bool disposed;

    private WindowsOverlay(Window window, nint handle, Action toggleLock, Action togglePlayback,
        Action restart, Action<long> adjust, Action reload, Action toggleRecording)
    {
        this.window = window;
        this.handle = handle;
        Register(LockHotKey, 'O', "O", toggleLock);
        Register(PlaybackHotKey, 0x20, "Space", togglePlayback);
        Register(3, 0x24, "Home", restart);
        Register(4, 0x25, "←", () => adjust(-250));
        Register(5, 0x27, "→", () => adjust(250));
        Register(6, 'R', "R", reload);
        Register(7, 'Q', "Q", window.Close);
        Register(RecordingHotKey, 0x79, "F10", toggleRecording);
        Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);
    }

    public bool HasLockShortcut => registered.Contains(LockHotKey);
    public bool HasPlaybackShortcut => registered.Contains(PlaybackHotKey);
    public bool HasRecordingShortcut => registered.Contains(RecordingHotKey);
    public IReadOnlyList<string> UnavailableShortcuts => unavailableShortcuts;
    public bool IsClickThrough => styleBeforeLock is not null;

    public static WindowsOverlay? Attach(Window window, Action toggleLock, Action togglePlayback,
        Action restart, Action<long> adjust, Action reload, Action toggleRecording) =>
        OperatingSystem.IsWindows() && window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } native
            ? new WindowsOverlay(window, native.Handle, toggleLock, togglePlayback, restart, adjust, reload, toggleRecording)
            : null;

    private void Register(int id, uint key, string keyName, Action command)
    {
        shortcuts.Add(id, (key, keyName, command));
        TryRegister(id, key, keyName);
    }

    private void TryRegister(int id, uint key, string keyName)
    {
        if (RegisterHotKey(handle, id, ControlAltNoRepeat, key) != 0)
            registered.Add(id);
        else
            unavailableShortcuts.Add($"Ctrl+Alt+{keyName}");
    }

    public void SuspendShortcuts(bool suspended)
    {
        if (disposed || suspended == shortcutsSuspended)
            return;
        shortcutsSuspended = suspended;
        if (suspended)
        {
            UnregisterShortcuts();
            return;
        }

        unavailableShortcuts.Clear();
        foreach (var (id, shortcut) in shortcuts)
            TryRegister(id, shortcut.Key, shortcut.Name);
    }

    public bool ToggleClickThrough()
    {
        if (disposed)
            return false;

        var style = GetWindowLong(handle, ExtendedStyleIndex);
        if (style == 0 && Marshal.GetLastPInvokeError() != 0)
            return false;

        var entering = styleBeforeLock is null;
        var next = entering ? style | OverlayStyle : (style & ~OverlayStyle) | styleBeforeLock!.Value;
        if (!WriteStyle(next))
            return false;

        // If Avalonia did not create a layered window, initialize its alpha after
        // enabling WS_EX_LAYERED so that it stays visible while it ignores input.
        if ((entering && (style & Layered) == 0 &&
                SetLayeredWindowAttributes(handle, 0, 255, SetLayeredAlpha) == 0) ||
            SetWindowPos(handle, 0, 0, 0, 0, 0, ApplyFrameOnly) == 0)
        {
            WriteStyle(style);
            return false;
        }

        styleBeforeLock = entering ? style & OverlayStyle : null;
        return true;
    }

    private bool WriteStyle(int style) =>
        SetWindowLong(handle, ExtendedStyleIndex, style) != 0 || Marshal.GetLastPInvokeError() == 0;

    private nint OnWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != HotKeyMessage)
            return 0;

        var id = wParam.ToInt32();
        if (registered.Contains(id))
        {
            handled = true;
            var command = shortcuts[id].Command;
            Dispatcher.UIThread.Post(() =>
            {
                if (!disposed && !shortcutsSuspended)
                    command();
            });
        }
        return 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        UnregisterShortcuts();
        Win32Properties.RemoveWndProcHookCallback(window, OnWindowMessage);
    }

    private void UnregisterShortcuts()
    {
        foreach (var id in registered)
            UnregisterHotKey(handle, id);
        registered.Clear();
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    private static partial int UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static partial int GetWindowLong(nint window, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static partial int SetWindowLong(nint window, int index, int value);

    [LibraryImport("user32.dll")]
    private static partial int SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
