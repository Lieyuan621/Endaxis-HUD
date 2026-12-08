using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Endaxis.Hud.Core;
using Endaxis.Hud.Desktop.Recording;
using Xunit;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class HudBindingTests
{
    [AvaloniaFact]
    public void BindingDeviceColumnsHaveContinuousDividersAndAlignedAddIcons()
    {
        var window = new BindingWindow(HudBindings.Default.Rows, _ => { });
        window.Show();
        try
        {
            window.UpdateLayout();
            AssertDivider("KeyboardColumnDivider", "Keyboard-attack-0");
            AssertDivider("GamepadColumnDivider", "Gamepad-attack-0");
            AssertAligned("Keyboard-attack-add", "Keyboard-combo-add");
            AssertAligned("Gamepad-slotSkill1-add", "Gamepad-slotUltimate1-add");

            Click(window, "Keyboard-combo-add");
            SendKey(window, Key.R, pressed: true);
            SendKey(window, Key.R, pressed: false);
            window.UpdateLayout();
            AssertAligned("Keyboard-attack-add", "Keyboard-combo-add");
        }
        finally
        {
            window.Close();
        }

        void AssertDivider(string name, string firstButtonId)
        {
            var divider = Assert.IsType<Border>(window.FindControl<Border>(name));
            var table = window.FindControl<Grid>("BindingRows")!;
            Assert.Equal(1, divider.Bounds.Width);
            Assert.Equal(0, divider.Bounds.Top);
            Assert.Equal(table.Bounds.Height, divider.Bounds.Height);
            Assert.True(divider.TranslatePoint(default, window)!.Value.X <
                FindButton(window, firstButtonId).TranslatePoint(default, window)!.Value.X);
            Assert.False(divider.IsHitTestVisible);
        }

        void AssertAligned(string firstId, string secondId)
        {
            var first = FindButton(window, firstId);
            var second = FindButton(window, secondId);
            Assert.Equal(first.TranslatePoint(default, window)!.Value.X,
                second.TranslatePoint(default, window)!.Value.X, precision: 3);
            Assert.Equal(first.Bounds.Size, second.Bounds.Size);
            var firstIcon = Assert.IsType<ShapePath>(first.Content);
            var secondIcon = Assert.IsType<ShapePath>(second.Content);
            Assert.Same(firstIcon.Data, secondIcon.Data);
            Assert.Contains("hud-ghost", first.Classes);
            Assert.Contains("hud-ghost", second.Classes);
            Assert.Equal(10, firstIcon.Width);
            Assert.Equal(HudTheme.Get<double>("HudControlHeight"), first.Bounds.Width);
        }
    }

    [AvaloniaFact]
    public void CaptureKeyboardAlternateAndClearConflictingBinding()
    {
        HudBindings? saved = null;
        var window = new BindingWindow(HudBindings.Default.Rows, value => saved = value);
        var captureStates = new List<bool>();
        window.KeyboardCaptureChanged += captureStates.Add;
        window.Show();
        try
        {
            Click(window, "Keyboard-combo-0");
            SendKey(window, Key.R, pressed: true);
            Click(window, "BindingCancel");
            Assert.Equal("E", FindButton(window, "Keyboard-combo-0").Content);
            Assert.Equal([true, false], captureStates);

            Click(window, "Keyboard-combo-add");
            SendKey(window, Key.LeftCtrl, pressed: true);
            SendKey(window, Key.R, pressed: true);
            SendKey(window, Key.R, pressed: true);
            SendKey(window, Key.LeftCtrl, pressed: false);
            Assert.False(window.FindControl<Button>("BindingSave")!.IsEnabled);
            SendKey(window, Key.R, pressed: false);
            Assert.Equal("Ctrl+R", FindButton(window, "Keyboard-combo-1").Content);

            Click(window, "Keyboard-combo-0");
            SendKey(window, Key.D1, pressed: true);
            SendKey(window, Key.D1, pressed: false);
            Assert.False(window.FindControl<Button>("BindingSave")!.IsEnabled);
            Assert.Contains("战技 1", window.FindControl<TextBlock>("BindingError")!.Text);

            Click(window, "Keyboard-combo-0");
            Click(window, "BindingClear");
            Click(window, "BindingSave");
            Assert.Equal("Ctrl+R", saved?.PrimaryLabel("combo", gamepad: false));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CaptureMouseButtonFromTheInputArea()
    {
        HudBindings? saved = null;
        var window = new BindingWindow(HudBindings.Default.Rows, value => saved = value);
        window.Show();
        try
        {
            Click(window, "Keyboard-attack-0");
            window.UpdateLayout();
            var area = window.FindControl<Border>("BindingCaptureArea")!;
            Assert.True(area.Bounds.Width > 0 && area.Bounds.Height > 0);
            var point = area.TranslatePoint(area.Bounds.Center - area.Bounds.Position, window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            Assert.Contains("鼠标右键", window.FindControl<TextBlock>("BindingCaptureHint")!.Text);
            window.MouseUp(point, MouseButton.Right);
            Assert.Equal("鼠标右键", FindButton(window, "Keyboard-attack-0").Content);

            Click(window, "BindingSave");
            Assert.Equal("鼠标右键", saved?.PrimaryLabel("attack", gamepad: false));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CaptureControllerWaitsForNeutralAndKeepsTriggerFirst()
    {
        var state = default(WindowsControlState);
        HudBindings? saved = null;
        var window = new BindingWindow(HudBindings.Default.Rows, value => saved = value, () => state);
        window.Show();
        try
        {
            Click(window, "Gamepad-slotUltimate1-add");
            Assert.Contains("未连接", window.FindControl<TextBlock>("BindingCaptureHint")!.Text);
            const ushort x = 0x4000;
            state = new(0, 0, x);
            window.SampleControllerBinding();
            state = new(0, 0, 0);
            window.SampleControllerBinding();
            Assert.False(window.FindControl<Button>("BindingSave")!.IsEnabled);

            state = new(0, 0, x, RightTrigger: 160);
            window.SampleControllerBinding();
            state = new(0, 0, x, RightTrigger: 112);
            window.SampleControllerBinding();
            Assert.Contains("RT + X", window.FindControl<TextBlock>("BindingCaptureHint")!.Text);
            state = new(0, 0, 0x2000); // B arrives after the first chord is released.
            window.SampleControllerBinding();
            Click(window, "BindingSave");
            Assert.Equal("RT+X", saved?.PrimaryLabel("slotUltimate1", gamepad: true));
            Assert.Contains(saved!.Recording.Bindings, binding => binding.Action == "slotUltimate1" &&
                binding.Controls.SequenceEqual([new("pad1", "RightTrigger", 0.5, 0.4), new("pad1", "X")]));
        }
        finally
        {
            window.Close();
        }
    }

    private static Button FindButton(Window window, string id) => window.FindControl<Button>(id) ??
        window.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetAutomationId(button) == id);

    private static void Click(Window window, string id) =>
        FindButton(window, id).RaiseEvent(new(Button.ClickEvent));

    private static void SendKey(Window window, Key key, bool pressed) =>
        window.RaiseEvent(new KeyEventArgs
        {
            Key = key,
            RoutedEvent = pressed ? InputElement.KeyDownEvent : InputElement.KeyUpEvent,
        });

    [Fact]
    public void CustomChordsShareTheDisplayPracticeAndRecordingControls()
    {
        var bindings = new HudBindings([new("combo", "Ctrl+R", "LB+RB")]);
        Assert.Equal("Ctrl+R", bindings.Label("combo", gamepad: false));
        Assert.Equal("LB+RB", bindings.Label("combo", gamepad: true));
        Assert.Equal("KeyR", bindings.Recording.KeyMap['R']);
        Assert.Contains(bindings.Recording.Bindings, binding => binding.Action == "combo" &&
            binding.Controls.SequenceEqual([new("keyboard", "ControlRight"), new("keyboard", "KeyR")]));
        Assert.Contains(bindings.Recording.Bindings, binding => binding.Action == "combo" &&
            binding.Controls.SequenceEqual([new("pad2", "LeftShoulder"), new("pad2", "RightShoulder")]));

        var tracker = new ChordTracker(bindings.Keyboard);
        var rightControl = bindings.KeyboardBit(163);
        var r = bindings.KeyboardBit('R');
        tracker.Reset(0);
        Assert.Equal(0, tracker.Update(r));
        Assert.Equal(0, tracker.Update(r | rightControl)); // Main pressed before the modifier.
        tracker.Update(rightControl);
        Assert.Equal(1 << (int)LegacyKey.Combo, tracker.Update(rightControl | r));
    }

    [Fact]
    public void DirectUltimateDoesNotBecomeASkillWhenItsModifierIsReleasedFirst()
    {
        var bindings = new HudBindings([new("slotSkill1", "R", "LB+X"), new("slotUltimate1", "Alt+R", "RT+X")]);
        var tracker = new ChordTracker(bindings.Keyboard);
        var r = bindings.KeyboardBit('R');
        var alt = bindings.KeyboardBit(164);
        tracker.Reset(0);
        Assert.Equal(1 << (int)LegacyKey.Ultimate1, tracker.Update(alt | r));
        Assert.Equal(0, tracker.Update(r));
        Assert.Equal(0, tracker.Update(0));
        Assert.Equal(1 << (int)LegacyKey.Skill1, tracker.Update(r));
    }

    [Fact]
    public void DuplicatePracticeChordsAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => new HudBindings([new("combo", "1", "RB")]));
    }

    [Fact]
    public void CustomizedControllerTriggerUsesTheRecordedThresholds()
    {
        var bindings = new HudBindings([new("slotUltimate1", "Alt+1", "RT+X")]);
        var input = new WindowsGameInput(bindings);
        var events = new List<LegacyHudInput>();
        var keyboard = new LegacyKeyboard(events.Add);
        var controller = new LegacyKeyboard(events.Add);
        const ushort x = 0x4000;
        input.ApplySample(new(0, 0, 0), keyboard, controller, 0, useBackgroundKeyboard: true);
        input.ApplySample(new(0, 0, 0, RightTrigger: 153), keyboard, controller, 10, useBackgroundKeyboard: true);
        input.ApplySample(new(0, 0, x, RightTrigger: 112), keyboard, controller, 20, useBackgroundKeyboard: true);
        input.ApplySample(new(0, 0, x, RightTrigger: 90), keyboard, controller, 30, useBackgroundKeyboard: true);
        input.ApplySample(new(0, 0, 0), keyboard, controller, 40, useBackgroundKeyboard: true);
        Assert.Equal(new HudInput(HudInputKind.Ultimate, 1), Assert.Single(events).Input);
        Assert.Equal("RT+X", bindings.UltimateLabel(1, gamepad: true));
        Assert.Contains(bindings.Recording.Bindings, binding => binding.Action == "slotUltimate1" &&
            binding.Controls[0] == new BindingControl("pad1", "RightTrigger", 0.5, 0.4));
    }
}
