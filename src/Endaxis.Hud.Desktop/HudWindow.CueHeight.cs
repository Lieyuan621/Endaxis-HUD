using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Endaxis.Hud.Desktop;

internal static class HudCueSizing
{
    internal const int OperationKeycapHeight = 22;
    internal const int MaximumRowHeight = 160;

    internal static int StandardRowHeight(int labelIndex) => labelIndex == 2 ? 86 : 86 + OperationKeycapHeight - 14;

    internal static int MinimumRowHeight(int standardHeight) => (int)Math.Ceiling(standardHeight * 0.75);

    internal static int GetRowHeight(int? requested, int standardHeight, double workAreaHeight, int rows)
    {
        var minimum = MinimumRowHeight(standardHeight);
        return requested is { } manual ? Math.Clamp(manual, minimum, MaximumRowHeight)
            : (int)Math.Ceiling(Math.Clamp(workAreaHeight * 0.32 / rows, minimum, standardHeight));
    }
}

public sealed partial class HudWindow
{
    private bool updatingCueHeightInput;
    private CueResizeDrag? cueResize;
    private int displayedCueRowHeight;

    private sealed record CueResizeDrag(IPointer Pointer, int ScreenY, double Scaling,
        int Rows, int StartHeight, int MaximumHeight, int? Before);

    private void InitializeCueHeight()
    {
        CueHeightInput.ValueChanged += (_, _) =>
        {
            if (!updatingCueHeightInput && CueHeightInput.Value is { } value)
                SetCueRowHeight((int)Math.Round(value, MidpointRounding.AwayFromZero));
        };
        CueHeightAutoButton.Click += (_, _) => SetCueRowHeight(null);
        CueResizeHandle.PointerPressed += BeginCueResize;
        CueResizeHandle.PointerMoved += MoveCueResize;
        CueResizeHandle.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && cueResize?.Pointer == e.Pointer)
            {
                e.Handled = true;
                EndCueResize();
            }
        };
        CueResizeHandle.PointerCaptureLost += (_, e) =>
        {
            if (cueResize?.Pointer == e.Pointer)
                EndCueResize();
        };
    }

    private void SetCueRowHeight(int? height, bool save = true)
    {
        if (preferences.CueRowHeight == height)
            return;

        EndCueLayoutTransition();
        preferences = (preferences with { CueRowHeight = height }).Normalize();
        if (save)
            settingsStore?.Save(preferences);
        RenderPlayback();
    }

    private void UpdateCueHeightControls(int rowHeight)
    {
        displayedCueRowHeight = rowHeight;
        var minimum = HudCueSizing.MinimumRowHeight(UnscaledCueRowHeight);
        if (CueHeightInput.Minimum != minimum || CueHeightInput.Value != rowHeight)
        {
            updatingCueHeightInput = true;
            try
            {
                CueHeightInput.Minimum = minimum;
                CueHeightInput.Value = rowHeight;
            }
            finally
            {
                updatingCueHeightInput = false;
            }
        }
        CueHeightAutoButton.Classes.Set("hud-selected", preferences.CueRowHeight is null);
        Canvas.SetLeft(CueResizeHandle, Math.Max(0, (CueStrip.Bounds.Width - CueResizeHandle.Width) / 2));
        Canvas.SetTop(CueResizeHandle, CueStrip.Height - CueResizeHandle.Height);
    }

    private void BeginCueResize(object? sender, PointerPressedEventArgs e)
    {
        if (cueResize is not null || displayedCueRowHeight <= 0 ||
            !e.GetCurrentPoint(CueResizeHandle).Properties.IsLeftButtonPressed)
            return;

        if (cueLayoutTransition is not null)
        {
            EndCueLayoutTransition();
            RenderPlayback();
        }

        var y = this.PointToScreen(e.GetPosition(this)).Y;
        var scaling = RenderScaling;
        var rows = playbackFrame.RowCount;
        var maximum = HudCueSizing.MaximumRowHeight;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is not null)
        {
            // Keep the handle within reach at the edge of the active display.
            var remaining = (screen.WorkingArea.Bottom - y) / scaling - CueResizeHandle.Height;
            maximum = Math.Min(maximum, displayedCueRowHeight + (int)Math.Max(0, remaining / rows));
        }
        cueResize = new(e.Pointer, y, scaling, rows, displayedCueRowHeight, maximum, preferences.CueRowHeight);
        placementTimer.Stop();
        CueResizeHandle.Classes.Add("hud-resizing");
        e.Pointer.Capture(CueResizeHandle);
        e.Handled = true;
    }

    private void MoveCueResize(object? sender, PointerEventArgs e)
    {
        if (cueResize is not { } drag || drag.Pointer != e.Pointer)
            return;

        var y = this.PointToScreen(e.GetPosition(this)).Y;
        var perRow = (y - drag.ScreenY) / (drag.Scaling * drag.Rows);
        var minimum = HudCueSizing.MinimumRowHeight(UnscaledCueRowHeight);
        var height = Math.Clamp(drag.StartHeight + (int)Math.Round(perRow, MidpointRounding.AwayFromZero),
            minimum, Math.Max(minimum, drag.MaximumHeight));
        SetCueRowHeight(height == drag.StartHeight ? drag.Before : height, save: false);
        e.Handled = true;
    }

    private void EndCueResize()
    {
        if (cueResize is not { } drag)
            return;
        cueResize = null;
        CueResizeHandle.Classes.Remove("hud-resizing");
        if (drag.Pointer.Captured == CueResizeHandle)
            drag.Pointer.Capture(null);
        if (drag.Before != preferences.CueRowHeight && !closed)
            settingsStore?.Save(preferences);
        SchedulePlaybackPlacement();
    }
}
