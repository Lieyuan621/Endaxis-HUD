using System.Globalization;
using Avalonia.Input;
using Avalonia.Media;
using Endaxis.Hud.Core;
using Endaxis.Hud.Desktop.Recording;

namespace Endaxis.Hud.Desktop;

public sealed partial class HudWindow
{
    private HudBindings bindings = HudBindings.Default;
    private BindingWindow? bindingWindow;
    private ChordTracker localChords = new(HudBindings.Default.Keyboard);
    private UInt128 localKeys;
    private UInt128 localMouseMask;
    private int localActions;
    private readonly Dictionary<string, double> keycapWidths = [];

    private void InitializeBindings()
    {
        try
        {
            if (preferences.KeyBindings is { } configured)
                bindings = new(configured);
        }
        catch (InvalidDataException)
        {
            notice = "无法读取自定义键位，当前使用默认键位。";
        }
        localChords = new(bindings.Keyboard);
        localMouseMask = Bindings.MouseControls.Values.Aggregate(UInt128.Zero, (mask, key) => mask | bindings.KeyboardBit(key));
        EditBindingsButton.Click += (_, _) => OpenBindingWindow();
    }

    private void OpenBindingWindow()
    {
        if (IsRecording || countdownPicker is not null)
            return;
        if (bindingWindow is not null)
        {
            bindingWindow.Activate();
            return;
        }

        player?.Pause();
        DisarmCountdown();
        ClearHeldInputs();
        var window = new BindingWindow(bindings.Rows, SaveBindings);
        window.KeyboardCaptureChanged += capturing => windowsOverlay?.SuspendShortcuts(capturing);
        bindingWindow = window;
        window.Closed += (_, _) =>
        {
            bindingWindow = null;
            RenderPlayback();
        };
        RenderPlayback();
        window.Show(this);
    }

    private void SaveBindings(HudBindings updated)
    {
        ClearHeldInputs();
        bindings = updated;
        localChords = new(updated.Keyboard);
        if (windowsOverlay is not null)
            windowsGameInput = new(updated);
        preferences = preferences with
        {
            KeyBindings = updated.Rows.Where((row, index) => row != HudBindings.Default.Rows[index]).ToArray(),
        };
        settingsStore?.Save(preferences);
        keycapWidths.Clear();
        RefreshCueTimeline();
        ClearCueViews();
    }

    private bool IsMappedKey(int virtualKey) => bindings.UsesKey(virtualKey);

    private void UpdateLocalControl(int key, bool pressed, KeyModifiers modifiers)
    {
        var bit = bindings.KeyboardBit(key);
        localKeys = pressed ? localKeys | bit : localKeys & ~bit;
        SyncModifier(KeyModifiers.Shift, 160);
        SyncModifier(KeyModifiers.Control, 162);
        SyncModifier(KeyModifiers.Alt, 164);
        UpdateLocalActions();

        // Some platforms send modifier flags on the main key without reporting a separate modifier edge.
        void SyncModifier(KeyModifiers flag, int left)
        {
            if (key == left || key == left + 1)
                return;
            var family = bindings.KeyboardBit(left) | bindings.KeyboardBit(left + 1);
            if ((modifiers & flag) == 0)
                localKeys &= ~family;
            else if ((localKeys & family) == 0)
                localKeys |= bindings.KeyboardBit(left);
        }
    }

    private void UpdateLocalActions()
    {
        var next = localChords.Update(localKeys);
        WindowsGameInput.ApplyChanges(localActions, next, keyboard, clock.GetTimestamp());
        localActions = next;
        RenderPlayback();
    }

    private void ReleaseLocalMouse()
    {
        if ((localKeys & localMouseMask) == 0)
            return;
        localKeys &= ~localMouseMask;
        UpdateLocalActions();
    }

    private void ResetLocalControls()
    {
        localKeys = 0;
        localActions = 0;
        localChords.Reset(0);
        if (windowsGameInput is null)
            keyboard.Reset(clock.GetTimestamp());
        else
            keyboard.ResetKeys();
    }

    internal static int VirtualKey(KeyEventArgs e)
    {
        var physical = e.PhysicalKey;
        if (physical is >= PhysicalKey.A and <= PhysicalKey.Z)
            return 'A' + (physical - PhysicalKey.A);
        if (physical != PhysicalKey.None && Bindings.KeyboardControls.TryGetValue(physical.ToString(), out var code))
            return code;

        return e.Key switch
        {
            >= Key.A and <= Key.Z => 'A' + (e.Key - Key.A),
            >= Key.D0 and <= Key.D9 => '0' + (e.Key - Key.D0),
            >= Key.F1 and <= Key.F24 => 112 + (e.Key - Key.F1),
            Key.LeftShift => 160, Key.RightShift => 161, Key.LeftCtrl => 162, Key.RightCtrl => 163,
            Key.LeftAlt => 164, Key.RightAlt => 165,
            Key.Left => 37, Key.Up => 38, Key.Right => 39, Key.Down => 40,
            Key.Back => 8, Key.Return => 13,
            Key.Oem1 => 186, Key.OemPlus => 187, Key.OemComma => 188, Key.OemMinus => 189,
            Key.OemPeriod => 190, Key.Oem2 => 191, Key.Oem3 => 192, Key.Oem4 => 219,
            Key.Oem5 => 220, Key.Oem6 => 221, Key.Oem7 => 222,
            _ => Bindings.KeyboardControls.GetValueOrDefault(e.Key.ToString()),
        };
    }

    private double OperationCueWidth(HudAction action, bool gamepad)
    {
        var minimum = LegacyCueTimeline.GetCueWidth(action, gamepad);
        if (preferences.LabelIndex == 2 || OperationKeyLabel(action, gamepad) is not { } label)
            return minimum;
        if (!keycapWidths.TryGetValue(label, out var width))
        {
            var text = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI", weight: FontWeight.Bold), MinScaledKeycapFontSize / 0.75, cueTextBrush);
            width = Math.Ceiling(text.Width + 10);
            keycapWidths.Add(label, width);
        }
        return Math.Max(minimum, width);
    }
}
