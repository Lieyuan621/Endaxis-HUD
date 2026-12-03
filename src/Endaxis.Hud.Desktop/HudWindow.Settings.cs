using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private readonly HudDesktopPreferencesStore? settingsStore;
    private HudDesktopPreferences preferences = new();
    private bool manualSize;

    private void InitializeSettings()
    {
        preferences = settingsStore?.Load() ?? new();
        AheadInput.Value = (decimal)preferences.SecondsAhead;
        DelayInput.Value = (decimal)preferences.StartDelaySeconds;
        ToleranceInput.Value = (decimal)preferences.InputTolerance;
        OpacityInput.Value = (decimal)preferences.HudOpacity;
        BasicInput.IsChecked = preferences.ShowBasic;
        HeavyInput.IsChecked = preferences.ShowHeavy;
        StatusInput.IsChecked = preferences.ShowStatusEffects;
        CompactInput.IsChecked = preferences.CompactMode;
        CueLayout.SelectedIndex = preferences.LayoutIndex;
        CueLabels.SelectedIndex = preferences.LabelIndex;

        if (preferences.WindowBounds is { } bounds)
        {
            bounds.Restore(this);
            manualSize = SizeToContent == SizeToContent.Manual;
        }

        foreach (var field in new[] { AheadInput, DelayInput, ToleranceInput, OpacityInput })
            field.ValueChanged += (_, _) => UpdateSettings();
        foreach (var check in new[] { BasicInput, HeavyInput, StatusInput, CompactInput })
            check.IsCheckedChanged += (_, _) => UpdateSettings();
        CueLabels.SelectionChanged += (_, _) => UpdateSettings();
        CueLayout.SelectionChanged += (_, _) => UpdateSettings();
        SettingsButton.Click += (_, _) => ToggleSettingsPanel();
        ResizeGrip.PointerPressed += ResizeWindow;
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
            HudOpacity = (double)(OpacityInput.Value ?? 1),
            ShowBasic = BasicInput.IsChecked == true,
            ShowHeavy = HeavyInput.IsChecked == true,
            ShowStatusEffects = StatusInput.IsChecked == true,
            CompactMode = CompactInput.IsChecked == true,
            LayoutIndex = Math.Max(0, CueLayout.SelectedIndex),
            LabelIndex = Math.Max(0, CueLabels.SelectedIndex),
        }).Normalize();
        if (preferences == previous)
            return;
        if (player is { } current)
        {
            current.UpdateOptions(PlaybackOptions());
            if (previous.ShowBasic != preferences.ShowBasic || previous.ShowHeavy != preferences.ShowHeavy)
                RefreshCueTimeline();
        }
        if (previous.ShowStatusEffects != preferences.ShowStatusEffects ||
            previous.CompactMode != preferences.CompactMode)
            ClearCueViews();
        ApplyPresentationSettings();
        settingsStore?.Save(preferences);
        RenderPlayback();
    }

    private void ApplyPresentationSettings()
    {
        HudSurface.Background = preferences.CompactMode ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(preferences.HudOpacity * 255), 0x22, 0x25, 0x2a));
        PlaybackSummary.IsVisible = !preferences.CompactMode;
    }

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

    private void ResizeWindow(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Pointer.IsPrimary || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        Width = Bounds.Width;
        Height = Bounds.Height;
        manualSize = true;
        SizeToContent = SizeToContent.Manual;
        BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    private void SaveWindowSettings()
    {
        if (settingsStore is null)
            return;
        // Auto-height follows the selected layout. Save a height only after a user resize.
        settingsStore.Save(preferences with { WindowBounds = HudWindowBounds.Capture(this) });
    }
}
