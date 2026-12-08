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

    private int UnscaledCueRowHeight => HudCueSizing.StandardRowHeight(preferences.LabelIndex);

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
        HudWidthModes.SelectedIndex = preferences.UseCenteredWidth ? 1 : 0;
        PlaybackModes.SelectedIndex = (int)preferences.Mode;

        foreach (var field in new[] { AheadInput, DelayInput, ToleranceInput, OpacityInput })
            field.ValueChanged += (_, _) => UpdateSettings();
        foreach (var check in new[] { BasicInput, HeavyInput, CompactInput })
            check.IsCheckedChanged += (_, _) => UpdateSettings();
        CueLabels.SelectionChanged += (_, _) => UpdateSettings();
        CueLayout.SelectionChanged += (_, _) => UpdateSettings();
        HudWidthModes.SelectionChanged += (_, _) => UpdateSettings();
        InitializeCueHeight();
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
            UseCenteredWidth = HudWidthModes.SelectedIndex == 1,
        }).Normalize();
        if (preferences == previous)
            return;
        if (player is { } current)
        {
            current.UpdateOptions(PlaybackOptions());
            if (previous.ShowBasic != preferences.ShowBasic || previous.ShowHeavy != preferences.ShowHeavy ||
                previous.LabelIndex != preferences.LabelIndex)
                RefreshCueTimeline();
            if (previous.LayoutIndex != preferences.LayoutIndex && preferences.Mode == HudPlaybackMode.Timed)
                BeginCueLayoutTransition();
        }
        if (previous.LabelIndex != preferences.LabelIndex)
            ClearCueViews();
        if (previous.UseCenteredWidth != preferences.UseCenteredWidth)
            FitPlaybackToScreen();
        ApplyPresentationSettings();
        settingsStore?.Save(preferences);
        RenderPlayback();
    }

    private void ApplyPresentationSettings()
    {
        var color = HudTheme.Get<Color>("HudPanelColor");
        var opacity = (byte)Math.Round(preferences.HudOpacity * 255);
        CueStrip.Background = new SolidColorBrush(Color.FromArgb(opacity, color.R, color.G, color.B));
        PlaybackSummary.IsVisible = package is not null && !preferences.CompactMode;
        CompactPlaybackSummary.IsVisible = package is not null && preferences.CompactMode;
        UpdateHeaderControlsVisibility();
    }

    private void UpdateHeaderControlsVisibility()
    {
        var canInteract = windowsOverlay?.IsClickThrough != true;
        HeaderControls.IsVisible = canInteract;
        CueResizeHandle.IsVisible = canInteract && package is not null;
        if (!canInteract)
            EndCueResize();
        PlaceToolbar(DragHandle.Bounds.Width);
    }

    private void OnToolbarSizeChanged(object? sender, SizeChangedEventArgs e) =>
        PlaceToolbar(e.NewSize.Width);

    private void PlaceToolbar(double width)
    {
        var stacked = PlaybackControls.IsVisible && width < (RecorderButton.IsVisible ? 900 : 820);
        Grid.SetColumnSpan(HeaderControls, stacked ? 3 : 1);
        Grid.SetRow(HeaderCommands, stacked ? 1 : 0);
        Grid.SetColumnSpan(HeaderCommands, stacked ? 2 : 1);

        var besideToolbar = HeaderControls.IsVisible && PlaybackControls.IsVisible && !stacked;
        var besideCommands = HeaderControls.IsVisible && stacked;
        Grid.SetRow(HeaderNotices, besideToolbar || !HeaderControls.IsVisible ? 0 : besideCommands ? 1 : 2);
        Grid.SetColumn(HeaderNotices, besideToolbar ? 1 : 0);
        Grid.SetColumnSpan(HeaderNotices, besideToolbar ? 1 : besideCommands ? 2 : 4);
        HeaderNotices.HorizontalAlignment = besideToolbar ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    }

    private void OnReadoutSizeChanged(object? sender, SizeChangedEventArgs e) =>
        PlaceResourceReadout(e.NewSize.Width);

    private void PlaceResourceReadout(double width)
    {
        const double actionReadoutSpace = 540;
        const double resourceSeparatorSpace = 24;
        var meters = ResourceMeters.Children;
        var metersWidth = meters.Sum(meter => meter.Width) + Math.Max(0, meters.Count - 1) * ResourceMeters.ItemSpacing;
        var stacked = width < actionReadoutSpace + resourceSeparatorSpace + metersWidth;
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
        PlaybackControls.IsVisible = PlaybackModes.IsVisible = WindowControls.IsVisible = true;
        Feedback.TextWrapping = CountdownIndicator.TextWrapping = TextWrapping.NoWrap;
        CueStrip.IsVisible = true;
        Classes.Add("hud-playback");
        HudContent.Margin = new Thickness(0);
        HudContent.Spacing = 0;
        OpenButton.Classes.Remove("hud-primary");
        OpenButton.Classes.Add("hud-quiet");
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
        var screenBounds = screen.Bounds;
        var widthPixels = preferences.UseCenteredWidth ? (int)Math.Round(screenBounds.Width * 0.8) : screenBounds.Width;
        var left = screenBounds.X + (screenBounds.Width - widthPixels) / 2;
        var position = new PixelPoint(left, top);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (Position != position)
            Position = position;

        var width = widthPixels / screen.Scaling;
        if (MinWidth != width)
            MinWidth = width;
        if (Width != width)
            Width = width;
        return heightChanged;
    }

    private void SchedulePlaybackPlacement()
    {
        if (!CueStrip.IsVisible || !IsVisible || cueResize is not null)
            return;

        // Let dragging finish before placing the HUD on the current screen.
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
            SetSettingsExpanded(!settingsExpanded);
            RenderPlayback();
        }
    }

    private void SaveWindowSettings()
    {
        if (settingsStore is null || package is null)
            return;
        settingsStore.Save(preferences with { WindowPosition = new(Position.X, Position.Y) });
    }
}
