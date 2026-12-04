using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private readonly DispatcherTimer placementTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly HudDesktopPreferencesStore? settingsStore;
    private HudDesktopPreferences preferences = new();
    private double playbackWorkAreaHeight = double.PositiveInfinity;

    private double UnscaledCueRowHeight => CueRowHeight
        + (preferences.LabelIndex == 2 ? 0 : OperationKeycapHeight - 14);

    private void InitializeSettings()
    {
        preferences = settingsStore?.Load() ?? new();
        AheadInput.Value = (decimal)preferences.SecondsAhead;
        DelayInput.Value = (decimal)preferences.StartDelaySeconds;
        ToleranceInput.Value = (decimal)preferences.InputTolerance;
        OpacityInput.Value = (decimal)preferences.HudOpacity;
        BasicInput.IsChecked = preferences.ShowBasic;
        HeavyInput.IsChecked = preferences.ShowHeavy;
        CompactInput.IsChecked = preferences.CompactMode;
        CueLayout.SelectedIndex = preferences.LayoutIndex;
        CueLabels.SelectedIndex = preferences.LabelIndex;
        CueHeightSetting.SelectedIndex = (int)preferences.CueHeight;

        foreach (var field in new[] { AheadInput, DelayInput, ToleranceInput, OpacityInput })
            field.ValueChanged += (_, _) => UpdateSettings();
        foreach (var check in new[] { BasicInput, HeavyInput, CompactInput })
            check.IsCheckedChanged += (_, _) => UpdateSettings();
        CueLabels.SelectionChanged += (_, _) => UpdateSettings();
        CueLayout.SelectionChanged += (_, _) => UpdateSettings();
        CueHeightSetting.SelectionChanged += (_, _) => UpdateSettings();
        SettingsButton.Click += (_, _) => ToggleSettingsPanel();
        placementTimer.Tick += (_, _) =>
        {
            placementTimer.Stop();
            if (IsVisible && FitPlaybackToScreen())
                RenderPlayback();
        };
        PositionChanged += (_, _) => SchedulePlaybackPlacement();
        SizeChanged += (_, _) => SchedulePlaybackPlacement();
        ScalingChanged += (_, _) => SchedulePlaybackPlacement();
        ApplyPresentationSettings();
    }

    internal static double GetCueScale(HudCueHeight height, double workAreaHeight, double rowHeight, int rows) =>
        height switch
        {
            HudCueHeight.Compact => 0.75,
            HudCueHeight.Standard => 1,
            _ => Math.Clamp(workAreaHeight * 0.32 / (rowHeight * rows), 0.75, 1),
        };

    private HudPlaybackOptions PlaybackOptions() => new(
        StartDelayMs: (int)Math.Round(preferences.StartDelaySeconds * 1000),
        InputToleranceMs: (int)Math.Round(preferences.InputTolerance * 1000),
        ShowBasic: preferences.ShowBasic,
        ShowHeavy: preferences.ShowHeavy,
        OrderPracticeTiesBySlot: true,
        EndAtLastAction: true,
        MatchHiddenTimedActions: true);

    private void UpdateSettings()
    {
        var previous = preferences;
        preferences = (preferences with
        {
            SecondsAhead = (double)(AheadInput.Value ?? 3),
            StartDelaySeconds = (double)(DelayInput.Value ?? 2),
            InputTolerance = (double)(ToleranceInput.Value ?? 0.25m),
            HudOpacity = (double)(OpacityInput.Value ?? (decimal)previous.HudOpacity),
            ShowBasic = BasicInput.IsChecked == true,
            ShowHeavy = HeavyInput.IsChecked == true,
            CompactMode = CompactInput.IsChecked == true,
            LayoutIndex = Math.Max(0, CueLayout.SelectedIndex),
            LabelIndex = Math.Max(0, CueLabels.SelectedIndex),
            CueHeight = (HudCueHeight)CueHeightSetting.SelectedIndex,
        }).Normalize();
        if (preferences == previous)
            return;
        if (player is { } current)
        {
            current.UpdateOptions(PlaybackOptions());
            if (previous.ShowBasic != preferences.ShowBasic || previous.ShowHeavy != preferences.ShowHeavy)
                RefreshCueTimeline();
        }
        if (previous.LabelIndex != preferences.LabelIndex)
            ClearCueViews();
        ApplyPresentationSettings();
        settingsStore?.Save(preferences);
        RenderPlayback();
    }

    private void ApplyPresentationSettings()
    {
        var color = HudTheme.Get<Color>("HudPanelColor");
        var opacity = (byte)Math.Round(preferences.HudOpacity * 255);
        CueStrip.Background = preferences.CompactMode ? Brushes.Transparent
            : new SolidColorBrush(Color.FromArgb(opacity, color.R, color.G, color.B));
        PlaybackSummary.IsVisible = package is not null && !preferences.CompactMode;
        UpdateHeaderControlsVisibility();
    }

    private void UpdateHeaderControlsVisibility()
    {
        HeaderControls.IsVisible = windowsOverlay?.IsClickThrough != true;
        PlaceHeaderNotices(DragHandle.Bounds.Width);
    }

    private void OnToolbarSizeChanged(object? sender, SizeChangedEventArgs e) =>
        PlaceHeaderNotices(e.NewSize.Width);

    private void PlaceHeaderNotices(double width)
    {
        var stacked = HeaderControls.IsVisible && width < 1040;
        var besideToolbar = HeaderControls.IsVisible && !stacked;
        Grid.SetRow(HeaderNotices, stacked ? 1 : 0);
        Grid.SetColumn(HeaderNotices, besideToolbar ? 1 : 0);
        Grid.SetColumnSpan(HeaderNotices, stacked ? 3 : 1);
        HeaderNotices.HorizontalAlignment = besideToolbar ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }

    private void OnReadoutSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Leave space for the action readout and a full team's resource meters.
        var stacked = e.NewSize.Width < 665;
        if (ResourcesPanel.Classes.Contains("hud-stacked") == stacked)
            return;

        Grid.SetRow(ResourcesPanel, stacked ? 1 : 0);
        Grid.SetColumn(ResourcesPanel, stacked ? 0 : 1);
        Grid.SetColumnSpan(ResourcesPanel, stacked ? 2 : 1);
        ResourcesPanel.Classes.Set("hud-stacked", stacked);
    }

    private void ShowPlaybackWorkspace()
    {
        var saved = CueStrip.IsVisible ? null : preferences.WindowPosition;
        LauncherPrompt.IsVisible = false;
        PlaybackControls.IsVisible = ModeButton.IsVisible = WindowControls.IsVisible = true;
        CueStrip.IsVisible = true;
        Classes.Add("hud-playback");
        HudContent.Margin = new Thickness(0);
        HudContent.Spacing = 0;
        OpenButton.Classes.Remove("hud-primary");
        FitPlaybackToScreen(saved is null ? null : new PixelPoint(saved.X, saved.Y));
        ApplyPresentationSettings();
    }

    private bool FitPlaybackToScreen(PixelPoint? saved = null)
    {
        if (!CueStrip.IsVisible)
            return false;

        var screen = (saved is { } point ? Screens.ScreenFromPoint(point) : Screens.ScreenFromWindow(this))
            ?? Screens.Primary;
        if (screen is null)
            return false;

        var workArea = screen.WorkingArea;
        var workAreaHeight = workArea.Height / screen.Scaling;
        var heightChanged = playbackWorkAreaHeight != workAreaHeight;
        playbackWorkAreaHeight = workAreaHeight;
        var height = PixelSize.FromSize(ClientSize, screen.Scaling).Height;
        var top = Math.Clamp(saved?.Y ?? Position.Y, workArea.Y, Math.Max(workArea.Y, workArea.Bottom - height));
        var position = new PixelPoint(screen.Bounds.X, top);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (Position != position)
            Position = position;

        var width = screen.Bounds.Width / screen.Scaling;
        if (MinWidth != width)
            MinWidth = width;
        if (Width != width)
            Width = width;
        return heightChanged;
    }

    private void SchedulePlaybackPlacement()
    {
        if (!CueStrip.IsVisible || !IsVisible)
            return;

        // Let native title-bar dragging finish before snapping to the current screen edges.
        placementTimer.Stop();
        placementTimer.Start();
    }

    private void OnPlaybackScreensChanged(object? sender, EventArgs e) => SchedulePlaybackPlacement();

    private void UpdateShortcutStatus()
    {
        var unavailable = windowsOverlay?.UnavailableShortcuts;
        ShortcutStatus.Text = unavailable is { Count: > 0 }
            ? $"快捷键被占用：{string.Join("、", unavailable)}"
            : "";
        ShortcutStatus.IsVisible = unavailable is { Count: > 0 };
    }

    private void ToggleSettingsPanel()
    {
        if (windowsOverlay?.IsClickThrough == true)
            ToggleClickThrough();
        if (windowsOverlay?.IsClickThrough != true)
        {
            SettingsPanel.IsVisible = !SettingsPanel.IsVisible;
            UpdateCountdownControls(player?.Snapshot());
        }
    }

    private void SaveWindowSettings()
    {
        if (settingsStore is null || package is null)
            return;
        settingsStore.Save(preferences with { WindowPosition = new(Position.X, Position.Y) });
    }
}
