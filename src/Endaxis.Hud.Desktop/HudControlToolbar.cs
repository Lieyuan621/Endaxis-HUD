using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Endaxis.Hud.Desktop;

internal sealed partial class HudControlToolbar : IDisposable
{
    private const uint MouseActivateMessage = 0x0021;
    private const int DoNotActivate = 3;
    private static readonly TimeSpan HoverGrace = TimeSpan.FromSeconds(3);

    private readonly Window owner;
    private readonly Window window;
    private readonly DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Button play;
    private readonly Button backward;
    private readonly Button forward;
    private readonly Button reset;
    private readonly bool usesNativeHover;
    private bool locked;
    private bool windowClosed;
    private bool disposed;
    private long lastHoveredAt;

    public HudControlToolbar(Window owner, Action togglePlayback, Action<long> adjust, Action reset,
        Action unlock, Action close, Action settings)
    {
        this.owner = owner;
        play = MakeButton("Play", "播放", "播放／暂停", togglePlayback);
        play.Classes.Add("hud-primary");
        backward = MakeButton("Backward", "后退", "定时后退 0.25 秒／练习上一项",
            () => adjust(-250), HudTheme.Chevron(mirrored: true));
        forward = MakeButton("Forward", "前进", "定时前进 0.25 秒／练习下一项",
            () => adjust(250), HudTheme.Chevron());
        this.reset = MakeButton("Reset", "重置", "回到开头", reset);
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { play, backward, forward, this.reset },
        };
        controls.Children.Add(MakeButton("Settings", "设置", "打开 HUD 设置", settings));
        var unlockButton = MakeButton("Unlock", "解锁", "恢复 HUD 鼠标操作", unlock);
        unlockButton.Classes.Add("hud-selected");
        controls.Children.Add(unlockButton);
        var closeButton = MakeButton("Close", "关闭", "关闭 HUD", close, HudTheme.Icon("HudCloseIcon"));
        closeButton.Classes.Add("hud-ghost");
        controls.Children.Add(closeButton);

        window = new Window
        {
            Title = "Endaxis HUD 控制",
            Width = 356,
            Height = 42,
            WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = HudTheme.Brush("HudPanelBrush"),
            ShowInTaskbar = false,
            ShowActivated = false,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            Topmost = true,
            Content = new Border
            {
                Classes = { "hud-frame" },
                Padding = new Thickness(8, 4),
                Child = controls,
            },
        };

        usesNativeHover = OperatingSystem.IsWindows() && owner.TryGetPlatformHandle()?.HandleDescriptor == "HWND";
        if (usesNativeHover)
            Win32Properties.AddWndProcHookCallback(window, OnWindowMessage);
        hoverTimer.Tick += OnHover;
        window.Closed += (_, _) =>
        {
            windowClosed = true;
            hoverTimer.Stop();
        };
        UpdatePlayback(canPlay: false, isPlaying: false);
    }

    public void SetLocked(bool value)
    {
        if (disposed || windowClosed || locked == value)
            return;

        locked = value;
        if (locked)
        {
            lastHoveredAt = Stopwatch.GetTimestamp();
            if (CanShow)
                Show();
            if (usesNativeHover)
                hoverTimer.Start();
        }
        else
        {
            hoverTimer.Stop();
            window.Hide();
        }
    }

    public void UpdatePlayback(bool canPlay, bool isPlaying)
    {
        play.Content = isPlaying ? "暂停" : "播放";
        play.IsEnabled = backward.IsEnabled = forward.IsEnabled = reset.IsEnabled = canPlay;
    }

    private bool CanShow => owner.IsVisible && owner.WindowState != WindowState.Minimized;

    private void OnHover(object? sender, EventArgs e)
    {
        if (!CanShow)
        {
            window.Hide();
            return;
        }

        if (GetCursorPos(out var native) == 0)
        {
            // Keep the unlock control available if cursor polling is temporarily unavailable.
            Show();
            return;
        }

        var cursor = new PixelPoint(native.X, native.Y);
        var hudBounds = GetBounds(owner);
        if (hudBounds.Contains(cursor) || (window.IsVisible && GetBounds(window).Contains(cursor)))
        {
            lastHoveredAt = Stopwatch.GetTimestamp();
            Show();
        }
        else if (window.IsVisible)
        {
            if (Stopwatch.GetElapsedTime(lastHoveredAt) >= HoverGrace)
                window.Hide();
            else
                Follow(hudBounds);
        }
    }

    private void Show()
    {
        Follow(GetBounds(owner));
        if (!window.IsVisible)
            window.Show(owner);
    }

    private void Follow(PixelRect hudBounds)
    {
        var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
        if (screen is null)
            return;
        var scale = screen.Scaling;
        var toolbarSize = PixelSize.FromSize(new Size(window.Width, window.Height), scale);
        var gap = (int)Math.Ceiling(4 * scale);
        var area = screen.WorkingArea;
        var left = Math.Max(area.X, Math.Min(hudBounds.Right - toolbarSize.Width, area.Right - toolbarSize.Width));
        var above = hudBounds.Y - toolbarSize.Height - gap;
        var top = above >= area.Y ? above : Math.Min(hudBounds.Y + gap, area.Bottom - toolbarSize.Height);
        var position = new PixelPoint(left, Math.Max(top, area.Y));
        if (window.Position != position)
            window.Position = position;
    }

    private static PixelRect GetBounds(Window window) =>
        new(window.Position, PixelSize.FromSize(window.ClientSize, window.RenderScaling));

    private static Button MakeButton(string id, string text, string hint, Action command, Control? icon = null)
    {
        var button = new Button
        {
            Content = icon is null ? text : icon,
            Focusable = false,
        };
        if (icon is not null)
        {
            button.Classes.Add("hud-icon-button");
            AutomationProperties.SetName(button, text);
        }
        AutomationProperties.SetAutomationId(button, "HudToolbar" + id);
        ToolTip.SetTip(button, hint);
        button.Click += (_, _) => command();
        return button;
    }

    private static nint OnWindowMessage(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != MouseActivateMessage)
            return 0;

        // The click is delivered to the tool button without stealing focus from the game.
        handled = true;
        return DoNotActivate;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        hoverTimer.Stop();
        hoverTimer.Tick -= OnHover;
        if (!windowClosed)
        {
            if (usesNativeHover)
                Win32Properties.RemoveWndProcHookCallback(window, OnWindowMessage);
            window.Close();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetCursorPos(out NativePoint point);
}
