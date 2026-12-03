using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Endaxis.Hud.Desktop;

internal sealed record CountdownSelection(string DisplayName, PixelRect DisplayBounds, double Scaling,
    ScreenOrientation Orientation, PixelRect Region, byte[] Bgra);

internal static class CountdownRegionPicker
{
    internal static async Task<CountdownSelection?> PickAsync(Screen screen, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        var displayName = screen.DisplayName ?? string.Empty;
        var displayBounds = screen.Bounds;
        var scaling = screen.Scaling;
        var orientation = screen.CurrentOrientation;
        if (!double.IsFinite(scaling) || scaling <= 0)
            throw new IOException("无法确定选区显示器的缩放比例。");

        // Give the compositor time to remove the HUD before freezing the reference frame.
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        var pixels = await Task.Run(() => WindowsCountdownCapture.FreezeDisplay(displayBounds), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        using var screenshot = CreateBitmap(pixels, displayBounds.Size);
        var picker = new SelectionWindow(screenshot, displayBounds, scaling);
        using var cancellation = cancellationToken.Register(() => Dispatcher.UIThread.Post(picker.Cancel));
        PixelRect? selected;
        try
        {
            picker.Show();
            selected = await picker.Selection;
        }
        finally
        {
            picker.Cancel();
        }
        if (selected is not { } region || cancellationToken.IsCancellationRequested)
            return null;

        var pattern = WindowsCountdownCapture.ResizePattern(pixels, displayBounds.Size, region);
        return new CountdownSelection(displayName, displayBounds, scaling, orientation, region, pattern);
    }

    private static unsafe Bitmap CreateBitmap(byte[] pixels, PixelSize size)
    {
        fixed (byte* start = pixels)
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Opaque, (nint)start, size, new Vector(96, 96), size.Width * 4);
    }

    internal static PixelRect? RegionFromDrag(Point start, Point end, Size viewport, PixelSize frame)
    {
        if (!double.IsFinite(viewport.Width) || !double.IsFinite(viewport.Height) ||
            viewport.Width <= 0 || viewport.Height <= 0 || frame.Width <= 0 || frame.Height <= 0)
            return null;

        var bounds = DragBounds(start, end, viewport);
        var widthScale = frame.Width / viewport.Width;
        var heightScale = frame.Height / viewport.Height;
        if (!double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width < 8 || bounds.Height < 8 || bounds.Width * widthScale < 16 || bounds.Height * heightScale < 8)
            return null;

        var x = (int)Math.Floor(bounds.X * widthScale);
        var y = (int)Math.Floor(bounds.Y * heightScale);
        var right = Math.Min(frame.Width, (int)Math.Ceiling(bounds.Right * widthScale));
        var bottom = Math.Min(frame.Height, (int)Math.Ceiling(bounds.Bottom * heightScale));
        return new PixelRect(x, y, right - x, bottom - y);
    }

    private static Rect DragBounds(Point start, Point end, Size viewport)
    {
        var left = Math.Clamp(Math.Min(start.X, end.X), 0, viewport.Width);
        var top = Math.Clamp(Math.Min(start.Y, end.Y), 0, viewport.Height);
        var right = Math.Clamp(Math.Max(start.X, end.X), 0, viewport.Width);
        var bottom = Math.Clamp(Math.Max(start.Y, end.Y), 0, viewport.Height);
        return new Rect(left, top, right - left, bottom - top);
    }

    private sealed class SelectionWindow : Window
    {
        private const string PickerInstructions = "框住游戏中用于触发开播的倒计时图样，再确认选区。";
        private readonly TaskCompletionSource<PixelRect?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly PixelSize frame;
        private readonly Canvas canvas = new()
        {
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Cross),
            ClipToBounds = true,
        };
        private readonly Border outline = new()
        {
            IsVisible = false,
            IsHitTestVisible = false,
            BorderThickness = new Thickness(2),
            BorderBrush = Brushes.Gold,
        };
        private readonly TextBlock prompt = new() { Text = PickerInstructions, Foreground = Brushes.White };
        private readonly Button confirm = new() { Content = "确认选区", IsEnabled = false, IsDefault = true };
        private readonly Button reselect = new() { Content = "重新框选", IsEnabled = false };
        private readonly Border controls;

        private IPointer? activePointer;
        private Point start;
        private PixelRect? region;
        private PixelRect? result;
        private bool isClosed;

        internal SelectionWindow(Bitmap screenshot, PixelRect display, double scaling)
        {
            frame = display.Size;
            Title = "选择倒计时区域";
            WindowDecorations = WindowDecorations.None;
            ShowInTaskbar = false;
            Topmost = true;
            CanResize = false;
            CanMinimize = false;
            CanMaximize = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = display.Position;
            Width = Math.Min(640, display.Width / scaling);
            Height = Math.Min(360, display.Height / scaling);
            WindowState = WindowState.FullScreen;
            Background = Brushes.Black;

            var cancel = new Button { Content = "取消" };
            confirm.Click += (_, _) => Confirm();
            reselect.Click += (_, _) => Reset();
            cancel.Click += (_, _) => Cancel();
            KeyDown += (_, args) =>
            {
                if (args.Key != Key.Escape)
                    return;
                args.Handled = true;
                Cancel();
            };
            Closed += (_, _) =>
            {
                isClosed = true;
                completion.TrySetResult(result);
            };

            controls = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(245, 28, 29, 31)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 12),
                Margin = new Thickness(16),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        prompt,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Spacing = 8,
                            Children = { confirm, reselect, cancel },
                        },
                    },
                },
            };

            canvas.Children.Add(outline);
            canvas.PointerPressed += StartDrag;
            canvas.PointerMoved += (_, args) =>
            {
                if (args.Pointer == activePointer)
                    ShowDrag(args.GetPosition(canvas));
            };
            canvas.PointerReleased += EndDrag;
            canvas.PointerCaptureLost += (_, args) =>
            {
                if (args.Pointer != activePointer)
                    return;
                activePointer = null;
                Reset();
            };
            Content = new Grid
            {
                Children =
                {
                    new Image { Source = screenshot, Stretch = Stretch.Fill, IsHitTestVisible = false },
                    canvas,
                    controls,
                },
            };
        }

        internal Task<PixelRect?> Selection => completion.Task;

        internal void Cancel()
        {
            if (!isClosed)
                Close();
        }

        private void Confirm()
        {
            if (region is null)
                return;
            result = region;
            Close();
        }

        private void Reset()
        {
            region = null;
            outline.IsVisible = false;
            confirm.IsEnabled = false;
            reselect.IsEnabled = false;
            prompt.Text = PickerInstructions;
        }

        private void StartDrag(object? sender, PointerPressedEventArgs args)
        {
            if (activePointer is not null || !args.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed)
                return;
            Reset();
            start = args.GetPosition(canvas);
            controls.VerticalAlignment = start.Y < canvas.Bounds.Height / 2
                ? VerticalAlignment.Bottom
                : VerticalAlignment.Top;
            activePointer = args.Pointer;
            activePointer.Capture(canvas);
            ShowDrag(start);
            args.Handled = true;
        }

        private void EndDrag(object? sender, PointerReleasedEventArgs args)
        {
            if (args.Pointer != activePointer || args.InitialPressMouseButton != MouseButton.Left)
                return;
            var end = args.GetPosition(canvas);
            ShowDrag(end);
            region = RegionFromDrag(start, end, canvas.Bounds.Size, frame);
            activePointer = null;
            args.Pointer.Capture(null);
            confirm.IsEnabled = region.HasValue;
            reselect.IsEnabled = region.HasValue;
            if (region is null)
                outline.IsVisible = false;
            prompt.Text = region is { } selected
                ? $"已选中 {selected.Width} × {selected.Height} 像素。"
                : "选区太小，请重新框选。";
            args.Handled = true;
        }

        private void ShowDrag(Point end)
        {
            var bounds = DragBounds(start, end, canvas.Bounds.Size);
            Canvas.SetLeft(outline, bounds.X);
            Canvas.SetTop(outline, bounds.Y);
            outline.Width = bounds.Width;
            outline.Height = bounds.Height;
            outline.IsVisible = true;
        }
    }
}
