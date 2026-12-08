using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using Avalonia.VisualTree;
using Endaxis.Hud.Core;
using Endaxis.Hud.Desktop.Recording;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Endaxis.Hud.Desktop.Tests.TestAppBuilder))]

namespace Endaxis.Hud.Desktop.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<DesktopApp>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class HudWindowTests
{
    [AvaloniaFact]
    public void PracticeSleepsBetweenInputsAndWakesForBackgroundConfirmation()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Click(window, "ModeButton");
            Click(window, "PlayButton");
            var frameTimer = GetTimer("timer");
            var inputTimer = GetTimer("inputTimer");

            clock.Now = 1000;
            window.RenderPlayback(refreshImmediately: false);
            Assert.False(frameTimer.IsEnabled);
            Assert.True(inputTimer.IsEnabled);

            var applyInput = typeof(HudWindow).GetMethod("ApplyInput", BindingFlags.NonPublic | BindingFlags.Instance)!;
            applyInput.Invoke(window, [new LegacyHudInput(new(HudInputKind.BattleSkill, 1), clock.Now)]);
            Assert.True(frameTimer.IsEnabled);
            window.RenderPlayback(refreshImmediately: false);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);

            clock.Now = 1500;
            window.RenderPlayback(refreshImmediately: false);
            Assert.False(frameTimer.IsEnabled);
            Assert.True(inputTimer.IsEnabled);

            applyInput.Invoke(window, [new LegacyHudInput(new(HudInputKind.ComboSkill), clock.Now)]);
            Assert.True(frameTimer.IsEnabled);
            window.RenderPlayback(refreshImmediately: false);
            Assert.Equal("已完成", Find<TextBlock>(window, "ActionName").Text);
            Assert.False(inputTimer.IsEnabled);
        }
        finally
        {
            window.Close();
        }

        DispatcherTimer GetTimer(string name) => Assert.IsType<DispatcherTimer>(
            typeof(HudWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window));
    }

    [AvaloniaFact]
    public void ComboReadoutKeepsItsPriorityAcrossOverlapsAndReset()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(
                extraTracks: """,{"id":"op2","slot":2,"name":"队员乙"}""",
                resources: """
                    ,"resources":{"comboWindows":[
                      {"trackId":"op2","startMs":-500,"endMs":-100},
                      {"trackId":"op","startMs":-370,"endMs":-150},
                      {"trackId":"op","startMs":-400,"endMs":-50}
                    ]}
                    """);
            Assert.True(window.TryLoad(plan));
            var combo = Find<TextBlock>(window, "ComboAvailability");
            Click(window, "PlayButton");

            Assert.Contains("队员乙", combo.Text);
            At(2125);
            Assert.Contains("0.3s  ·  队员甲", combo.Text);
            At(2150);
            Assert.Contains("0.2s  ·  队员甲", combo.Text);
            At(2350);
            Assert.Contains("0.1s  ·  队员甲", combo.Text);
            At(2450);
            Assert.False(combo.IsVisible);
            Click(window, "ResetButton");
            Assert.Contains("队员乙", combo.Text);

            void At(long now)
            {
                clock.Now = now;
                window.RenderPlayback();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SavingCustomBindingsUpdatesPracticeCueAndRecordingSnapshot()
    {
        var folder = Directory.CreateTempSubdirectory("endaxis-hud-bindings-");
        var store = new HudDesktopPreferencesStore(Path.Combine(folder.FullName, "preferences.json"));
        store.Save(new() { RecordingDirectory = folder.FullName });
        var recording = new BattleRecordingSession((_, receive, _) => new TestRecordingCapture(receive));
        var window = new HudWindow(new ManualClock(), store, recording);
        window.Show();
        try
        {
            Assert.True(Find<Button>(window, "SettingsButton").IsVisible);
            Click(window, "SettingsButton");
            Click(window, "EditBindingsButton");
            var dialog = Assert.Single(window.OwnedWindows);
            var combo = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "Keyboard-combo-0");
            combo.RaiseEvent(new(Button.ClickEvent));
            Press(dialog, Key.R);
            Click(dialog, "BindingSave");
            Assert.Empty(window.OwnedWindows);
            Assert.Equal("R", Assert.Single(store.Load().KeyBindings!).Keyboard);

            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(Find<Canvas>(window, "CueStrip").GetVisualDescendants().OfType<TextBlock>(),
                cue => cue.Text == "R");
            Click(window, "ModeButton");
            Click(window, "PlayButton");
            Press(window, Key.D1);
            Press(window, Key.E);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            Press(window, Key.R);
            Assert.Equal("已完成", Find<TextBlock>(window, "ActionName").Text);

            Click(window, "RecorderButton");
            dialog = Assert.Single(window.OwnedWindows);
            Click(dialog, "RecordingToggle");
            Click(dialog, "RecordingToggle");
            var file = Assert.Single(folder.GetFiles("*.record.json"));
            using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName));
            Assert.Contains(doc.RootElement.GetProperty("bindings").EnumerateArray(), binding =>
                binding.GetProperty("action").GetString() == "combo" &&
                binding.GetProperty("controls")[0].GetProperty("code").GetString() == "KeyR");
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public void RecorderStartsWithoutAPromptPackageAndSavesWhenTheHudCloses()
    {
        var folder = Directory.CreateTempSubdirectory("endaxis-hud-recording-");
        var store = new HudDesktopPreferencesStore(Path.Combine(folder.FullName, "preferences.json"));
        store.Save(new() { RecordingDirectory = folder.FullName });
        var recording = new BattleRecordingSession((_, receive, _) => new TestRecordingCapture(receive));
        var window = new HudWindow(new ManualClock(), store, recording);
        window.Show();
        try
        {
            Click(window, "RecorderButton");
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal(WindowDecorations.None, dialog.WindowDecorations);
            var path = Find<TextBox>(dialog, "RecordingDirectory");
            var choose = Find<Button>(dialog, "RecordingChooseDirectory");
            Assert.Equal(folder.FullName, path.Text);
            Dispatcher.UIThread.RunJobs();
            Assert.True(path.Bounds.Height > 0);
            Assert.Equal(path.Bounds.Height, choose.Bounds.Height);
            Click(dialog, "RecordingToggle");
            Assert.True(recording.IsRecording);
            Assert.True(Find<TextBlock>(window, "RecordingIndicator").IsVisible);
            Assert.False(choose.IsEnabled);
            Click(dialog, "RecordingClose");
            Assert.Empty(window.OwnedWindows);
            Assert.True(recording.IsRecording);
            Assert.Empty(folder.GetFiles("*.record.json"));

            window.Close();
            Assert.False(recording.IsRecording);
            Assert.Single(folder.GetFiles("*.record.json"));
        }
        finally
        {
            if (window.IsVisible)
                window.Close();
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public void RecorderPausesPlaybackAndLeavesItPausedAfterSaving()
    {
        var folder = Directory.CreateTempSubdirectory("endaxis-hud-recording-playback-");
        var store = new HudDesktopPreferencesStore(Path.Combine(folder.FullName, "preferences.json"));
        store.Save(new() { RecordingDirectory = folder.FullName });
        var recording = new BattleRecordingSession((_, receive, _) => new TestRecordingCapture(receive));
        var window = new HudWindow(new ManualClock(), store, recording);
        window.Show();
        try
        {
            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Click(window, "PlayButton");
            Assert.Equal("暂停", Find<Button>(window, "PlayButton").Content);
            Click(window, "RecorderButton");
            var dialog = Assert.Single(window.OwnedWindows);
            Click(dialog, "RecordingToggle");
            Assert.Equal("播放", Find<Button>(window, "PlayButton").Content);
            Assert.False(Find<Button>(window, "PlayButton").IsEnabled);
            Click(dialog, "RecordingToggle");
            Assert.False(recording.IsRecording);
            Assert.True(Find<Button>(window, "PlayButton").IsEnabled);
            Assert.Equal("播放", Find<Button>(window, "PlayButton").Content);
            Assert.Single(folder.GetFiles("*.record.json"));
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    private sealed class TestRecordingCapture(Action<CaptureSample> receive) : IRecordingCapture
    {
        public bool IsGameFocused => false;
        public void Start() => receive(new(0, CaptureSampleKind.Started, [], Focused: false));
        public void Dispose() => receive(new(1_000, CaptureSampleKind.Ended, []));
    }

    [AvaloniaFact]
    public void LauncherRemainsCompactUntilAValidPackageRestoresPlayback()
    {
        var path = Path.GetTempFileName();
        var store = new HudDesktopPreferencesStore(path);
        File.WriteAllText(path, """{"windowBounds":{"x":20,"y":30,"width":800,"height":500,"autoHeight":false}}""");
        var window = new HudWindow(TimeProvider.System, store);
        window.Show();
        try
        {
            Assert.InRange(window.Width, 360, 440);
            Assert.Same(window.Content, Find<Border>(window, "HeaderSurface").Parent);
            Assert.True(Find<Button>(window, "OpenButton").IsEffectivelyVisible);
            Assert.False(Find<Button>(window, "PlayButton").IsEffectivelyVisible);
            var close = Find<Button>(window, "CloseButton");
            Assert.Equal(10, Assert.IsType<Avalonia.Controls.Shapes.Path>(close.Content).Width);
            Assert.Equal(32, close.Width);
            Dispatcher.UIThread.RunJobs();
            var closeCenter = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), window);
            window.MouseMove(closeCenter!.Value);
            Assert.True(close.IsPointerOver);
            Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(close.BorderBrush).Color.A);
            Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(close.Background).Color.A);
            using var malformed = new MemoryStream([0, 1, 2]);
            Assert.False(window.TryLoad(malformed));
            Assert.Contains("无法读取", Find<TextBlock>(window, "Feedback").Text);
            Assert.InRange(window.Width, 360, 440);

            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Dispatcher.UIThread.RunJobs();
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary!;
            Assert.Equal(screen.Bounds.Width / screen.Scaling, window.Width);
            Assert.Equal(screen.Bounds.X, window.Position.X);
            Assert.Equal(30, window.Position.Y);
            var panel = Find<Border>(window, "HeaderSurface");
            var strip = Find<Canvas>(window, "CueStrip");
            Assert.Equal(window.ClientSize.Width, strip.Bounds.Width);
            Assert.Equal(0, panel.TranslatePoint(default, window)!.Value.Y);
            Assert.Equal(panel.Bounds.Bottom, strip.Bounds.Top);
            Assert.False(window.CanResize);
            Assert.Equal(SizeToContent.Height, window.SizeToContent);
            Assert.Null(window.FindControl<Border>("ResizeGrip"));
            Assert.True(Find<Button>(window, "PlayButton").IsEffectivelyVisible);

            var trackTop = strip.Bounds.Top;
            Click(window, "ForwardButton");
            Dispatcher.UIThread.RunJobs();
            var feedback = Find<TextBlock>(window, "Feedback");
            Assert.Contains("已前进", feedback.Text);
            Assert.Contains(panel, feedback.GetVisualAncestors());
            Assert.Contains(panel, Find<TextBlock>(window, "CountdownIndicator").GetVisualAncestors());
            Assert.Same(strip, Assert.IsType<StackPanel>(window.Content).Children[^1]);
            Assert.Equal(trackTop, strip.Bounds.Top);
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void TypingSettingsDigitsDoesNotConsumePracticeSteps()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Click(window, "ModeButton");
            Click(window, "PlayButton");
            var strip = Find<Canvas>(window, "CueStrip");
            var controls = Find<Border>(window, "ControlsPanel");
            var panel = Find<Border>(window, "HeaderSurface");
            var summary = Find<Border>(window, "PlaybackSummary");
            Assert.Same(panel.Child, summary.Parent);
            Assert.Equal(new Thickness(0), summary.BorderThickness);
            Dispatcher.UIThread.RunJobs();
            double Top(Control control) => control.TranslatePoint(default, window)!.Value.Y;
            Assert.Equal(Top(Find<Grid>(window, "DragHandle")), Top(controls));
            Assert.InRange(panel.Bounds.Height, 1, 125);
            Assert.True(Top(controls) + controls.Bounds.Height <= Top(strip));

            Click(window, "SettingsButton");
            clock.Now = 250;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            var settingsContent = Find<StackPanel>(window, "SettingsPanel");
            Assert.True(Top(settingsContent) >= Top(controls) + controls.Bounds.Height);
            Assert.True(Top(settingsContent) + settingsContent.Bounds.Height <= Top(strip));
            var settings = Find<Button>(window, "SettingsButton");
            Assert.Contains("hud-selected", settings.Classes);
            Assert.Same(HudTheme.Brush("HudInputBrush"), Find<NumericUpDown>(window, "AheadInput").Background);
            var opacity = Find<NumericUpDown>(window, "OpacityInput");
            Assert.True(opacity.IsEffectivelyVisible);
            Assert.False(opacity.ShowButtonSpinner);
            var numberEditor = Assert.Single(opacity.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(Avalonia.Layout.VerticalAlignment.Center, numberEditor.VerticalContentAlignment);
            Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(Find<StackPanel>(window, "HudContent").Background).Color.A);
            Assert.Equal(0.5m, opacity.Value);
            Assert.Equal(128, Assert.IsAssignableFrom<ISolidColorBrush>(strip.Background).Color.A);
            Find<CheckBox>(window, "CompactInput").IsChecked = true;
            Assert.Equal(128, Assert.IsAssignableFrom<ISolidColorBrush>(strip.Background).Color.A);
            Assert.False(summary.IsVisible);
            Find<CheckBox>(window, "CompactInput").IsChecked = false;
            opacity.Value = 0;
            Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(strip.Background).Color.A);
            Assert.Equal(1, window.Opacity);
            var editor = new TextBox();
            Find<StackPanel>(window, "SettingsPanel").Children.Add(editor);
            editor.RaiseEvent(new KeyEventArgs { Key = Key.D1, RoutedEvent = InputElement.KeyDownEvent });
            editor.RaiseEvent(new KeyEventArgs { Key = Key.D1, RoutedEvent = InputElement.KeyUpEvent });
            Assert.Equal("准备战技", Find<TextBlock>(window, "ActionName").Text);
            Press(window, Key.D1);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            Click(window, "SettingsButton");
            Assert.DoesNotContain("hud-selected", settings.Classes);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void InputFeedbackPulsesOnMatchAndStopsAfterTheLastPracticeAction()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(firstActionFields: ",\"element\":\"nature\"");
            Assert.True(window.TryLoad(plan));
            Click(window, "ModeButton");
            Click(window, "PlayButton");
            Dispatcher.UIThread.RunJobs();
            var feedback = Find<Border>(window, "HitGlow");
            var strip = Find<Canvas>(window, "CueStrip");
            var battleKey = Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-operation-keycap") && border.Child is TextBlock { Text: "1" });
            var battleCue = Assert.IsType<StackPanel>(battleKey.Parent);
            var keycap = Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-operation-keycap") && border.Child is TextBlock { Text: "E" });
            var upcoming = Assert.IsType<StackPanel>(keycap.Parent);
            var offset = Assert.Single(Assert.IsType<TransformGroup>(upcoming.RenderTransform).Children.OfType<TranslateTransform>());
            var before = offset.X;
            Press(window, Key.D2);
            Assert.Equal(0, feedback.Opacity);

            Press(window, Key.D1);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            Assert.True(feedback.Opacity > 0);
            var ring = Assert.Single(battleCue.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>(),
                control => control.Classes.Contains("hud-hit-ring"));
            Assert.Equal(Color.Parse("#F0F0F0"), Assert.IsAssignableFrom<ISolidColorBrush>(ring.Stroke).Color);
            var marker = Assert.Single(battleCue.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-cue"));
            Assert.Equal(Color.Parse("#90EE90"), Assert.IsAssignableFrom<ISolidColorBrush>(marker.BorderBrush).Color);
            Assert.Equal(Color.Parse("#90EE90"), Assert.IsAssignableFrom<ISolidColorBrush>(battleKey.BorderBrush).Color);
            Assert.Equal(before, offset.X);
            clock.Now = 140;
            window.RenderPlayback();
            Assert.True(offset.X < before - 1,
                $"Cue X before {before:0.00}, after {offset.X:0.00}, attached {upcoming.Parent is not null}");

            clock.Now = 450;
            window.RenderPlayback();
            Assert.DoesNotContain(ring, battleCue.GetVisualDescendants());
            Assert.Contains(battleCue.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-cue-confirmed") && border.IsEffectivelyVisible);

            Press(window, Key.E);
            Assert.Equal("已完成", Find<TextBlock>(window, "ActionName").Text);
            Assert.True(feedback.Opacity > 0);
            clock.Now = 900;
            window.RenderPlayback();
            Assert.Equal(0, feedback.Opacity);
            Click(window, "ResetButton");
            Assert.DoesNotContain(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-cue-confirmed") && border.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void AltDigitMatchesAnUltimateWithoutAlsoMatchingATap()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(extraActions: """
                ,{"id":"ultimate","trackId":"op","type":"ultimate","name":"终结技","startMs":-400,"endMs":0}
                ,{"id":"follow","trackId":"op","type":"battleSkill","name":"后续战技","startMs":-350,"endMs":0}
                """);
            Assert.True(window.TryLoad(plan));
            Click(window, "ModeButton");
            Click(window, "PlayButton");
            Press(window, Key.D1);
            Assert.Equal("终结技", Find<TextBlock>(window, "ActionName").Text);

            Press(window, Key.D2, KeyModifiers.Alt);
            Assert.Equal("终结技", Find<TextBlock>(window, "ActionName").Text);
            window.RaiseEvent(new KeyEventArgs { Key = Key.D1, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent });
            Assert.Equal("后续战技", Find<TextBlock>(window, "ActionName").Text);
            window.RaiseEvent(new KeyEventArgs { Key = Key.D1, KeyModifiers = KeyModifiers.Alt, RoutedEvent = InputElement.KeyDownEvent });
            window.RaiseEvent(new KeyEventArgs { Key = Key.D1, RoutedEvent = InputElement.KeyUpEvent });
            Assert.Equal("后续战技", Find<TextBlock>(window, "ActionName").Text);
            Press(window, Key.D1);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TimedCuesBrightenWithoutPoppingOrChangingKeycapColor()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(extraActions: """
                ,{"id":"late","trackId":"op","type":"ultimate","name":"终结技","startMs":2500,"endMs":3200}
                """, endMs: 3200);
            Assert.True(window.TryLoad(plan));
            Click(window, "PlayButton");
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
            var keycap = Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-operation-keycap") && border.Child is TextBlock { Text: "1 (Hold)" });
            var cue = Assert.IsType<StackPanel>(keycap.Parent);
            var marker = Assert.Single(cue.GetVisualDescendants().OfType<Border>(), border => border.Classes.Contains("hud-cue"));
            var scale = Assert.IsType<ScaleTransform>(marker.RenderTransform);
            var color = Assert.IsAssignableFrom<ISolidColorBrush>(keycap.Background).Color;
            var distant = cue.Opacity;

            clock.Now = 3800;
            window.RenderPlayback();
            var closer = cue.Opacity;
            Assert.True(closer > distant);
            Assert.Equal(color, Assert.IsAssignableFrom<ISolidColorBrush>(keycap.Background).Color);
            Assert.Equal(1, scale.ScaleX);

            clock.Now = 4600;
            window.RenderPlayback();
            Assert.True(cue.Opacity > closer);
            Assert.Equal(color, Assert.IsAssignableFrom<ISolidColorBrush>(keycap.Background).Color);
            Assert.Equal(1, scale.ScaleX);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsCanReverseMidTransition()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            var panel = Find<LayoutTransformControl>(window, "SettingsMotionHost");

            Click(window, "SettingsButton");
            Assert.Equal(0, panel.Opacity);
            clock.Now = 80;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            var partial = panel.Opacity;
            var partialHeight = panel.Bounds.Height;
            Assert.InRange(partial, 0.1, 0.95);
            Assert.True(partialHeight > 0);

            Click(window, "SettingsButton");
            Assert.Equal(partial, panel.Opacity);
            Assert.False(panel.IsHitTestVisible);
            clock.Now = 310;
            window.RenderPlayback();
            Assert.False(panel.IsVisible);

            Click(window, "SettingsButton");
            clock.Now = 560;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            Assert.True(panel.Bounds.Height > partialHeight);
            Assert.Equal(1, panel.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PlaybackHeaderSeparatesWindowActionsAndKeepsTeamResourcesReadable()
    {
        var window = new HudWindow();
        window.Show();
        try
        {
            using var plan = MakePackage(extraTracks: """
                ,{"id":"op2","slot":2,"name":"队员乙"}
                ,{"id":"op3","slot":3,"name":"队员丙"}
                ,{"id":"op4","slot":4,"name":"队员丁"}
                """, resources: """
                ,"resources":{
                  "skillPoints":{"max":300,"points":[{"timeMs":-500,"value":47.3}]},
                  "ultimateEnergy":[
                    {"trackId":"op","max":100,"points":[{"timeMs":-500,"value":51.8}]},
                    {"trackId":"op2","max":90,"points":[{"timeMs":-500,"value":64.2}]},
                    {"trackId":"op3","max":80,"points":[{"timeMs":-500,"value":80}]},
                    {"trackId":"op4","max":160,"points":[{"timeMs":-500,"value":79.2}]}
                  ]
                }
                """);
            Assert.True(window.TryLoad(plan));
            Dispatcher.UIThread.RunJobs();

            double Left(Control control) => control.TranslatePoint(default, window)!.Value.X;
            var mode = Find<Button>(window, "ModeButton");
            var open = Find<Button>(window, "OpenButton");
            var close = Find<Button>(window, "CloseButton");
            var meters = Find<WrapPanel>(window, "ResourceMeters");
            var resourcePanel = Find<Border>(window, "ResourcesPanel");
            var names = new[] { "技力", "队员甲", "队员乙", "队员丙", "队员丁" };
            var values = new[] { "47.3/300", "51.8/100", "64.2/90", "蓄满", "79.2/160" };

            Assert.True(Left(Find<Button>(window, "PlayButton")) < Left(mode));
            Assert.True(Left(mode) + mode.Bounds.Width < Left(open));
            Assert.True(Left(open) < Left(close));
            Assert.True(Left(Find<TextBlock>(window, "ClockValue")) < Left(Find<TextBlock>(window, "ActionName")));
            Assert.Equal(1, Grid.GetColumn(resourcePanel));
            Assert.Equal(names.Length, meters.Children.Count);
            for (var i = 0; i < names.Length; i++)
            {
                var meter = Assert.IsType<StackPanel>(meters.Children[i]);
                Assert.Equal(names[i], Assert.IsType<TextBlock>(meter.Children[0]).Text);
                var value = Assert.IsType<TextBlock>(meter.Children[1]);
                Assert.Equal(values[i], value.Text);
                Assert.Equal(TextTrimming.None, value.TextTrimming);
                Assert.Equal(meters.Children[0].Bounds.Top, meter.Bounds.Top);
            }

            window.MinWidth = 0;
            window.Width = 680;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Grid.GetRow(resourcePanel));
            Assert.Equal(0, Grid.GetColumn(resourcePanel));
            Assert.True(open.TranslatePoint(default, window)!.Value.Y > mode.TranslatePoint(default, window)!.Value.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DisplaysKnownGroupCostAndUpdatesShortageWhenSkillPointsChange()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(firstActionFields: ",\"spCost\":20", resources: """
                ,"resources":{"skillPoints":{"max":100,"points":[{"timeMs":-500,"value":8},{"timeMs":0,"value":30}]}}
                """);
            Assert.True(window.TryLoad(plan));
            var meter = Assert.IsType<StackPanel>(Assert.Single(Find<WrapPanel>(window, "ResourceMeters").Children));
            var label = Assert.IsType<TextBlock>(meter.Children[1]);
            Assert.Equal(0, Assert.IsType<ProgressBar>(meter.Children[2]).MinWidth);
            var cost = Find<TextBlock>(window, "SkillPointStatus");
            Assert.Contains("下组 20 · 技力不足", cost.Text);
            var resourcePanel = Find<Border>(window, "ResourcesPanel");
            var readout = Find<Grid>(window, "PlaybackReadoutGrid");
            readout.Width = 720;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Grid.GetColumn(resourcePanel));
            readout.Width = 500;
            Find<Grid>(window, "DragHandle").Width = 520;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Grid.GetRow(resourcePanel));
            Assert.Equal(0, Grid.GetColumn(resourcePanel));
            var strip = Find<Canvas>(window, "CueStrip");
            var summary = Find<Border>(window, "PlaybackSummary");
            var originalHeight = summary.Bounds.Height;
            var originalTop = strip.Bounds.Top;

            Click(window, "PlayButton");
            clock.Now = 2500;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("30/100", label.Text);
            Assert.False(cost.IsEffectivelyVisible);
            Assert.Equal(originalHeight, summary.Bounds.Height);
            Assert.Equal(originalTop, strip.Bounds.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, true)]
    [InlineData(680, true)]
    [InlineData(680, false)]
    public void CombatReadoutsDoNotMoveTheCueStrip(int width, bool withMeter)
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            var meter = withMeter ? """ ,"skillPoints":{"max":100,"points":[{"timeMs":-500,"value":30}]}""" : "";
            using var plan = MakePackage(resources: $$"""
                ,"resources":{
                  "comboWindows":[{"trackId":"op","startMs":-350,"endMs":-50}]
                  {{meter}}
                }
                """);
            Assert.True(window.TryLoad(plan));
            Find<Grid>(window, "PlaybackReadoutGrid").Width = width;
            Find<Grid>(window, "DragHandle").Width = width;
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
            var summary = Find<Border>(window, "PlaybackSummary");
            var combo = Find<TextBlock>(window, "ComboAvailability");
            var elapsed = Find<TextBlock>(window, "TimelineStatus");

            void MoveClock(long now)
            {
                clock.Now = now;
                window.RenderPlayback();
                Dispatcher.UIThread.RunJobs();
            }

            Click(window, "PlayButton");
            MoveClock(2120);
            Assert.False(combo.IsEffectivelyVisible);
            var originalTop = strip.Bounds.Top;
            var originalHeight = summary.Bounds.Height;

            MoveClock(2250);
            Assert.True(combo.IsEffectivelyVisible);
            Assert.Contains("连携可用", combo.Text);
            Assert.Contains("队员甲", combo.Text);
            Assert.Contains("0.2s", combo.Text);
            Assert.True(combo.TranslatePoint(default, window)!.Value.X >
                elapsed.TranslatePoint(new Point(elapsed.Bounds.Width, 0), window)!.Value.X);
            Assert.Equal(originalHeight, summary.Bounds.Height);
            Assert.Equal(originalTop, strip.Bounds.Top);

            MoveClock(2480);
            Assert.False(combo.IsEffectivelyVisible);
            Assert.Equal(originalHeight, summary.Bounds.Height);
            Assert.Equal(originalTop, strip.Bounds.Top);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RowHeightCanBeEnteredDraggedAndResetToAutomatic()
    {
        var path = Path.GetTempFileName();
        var store = new HudDesktopPreferencesStore(path);
        var clock = new ManualClock();
        var window = new HudWindow(clock, store);
        window.Show();
        try
        {
            using var plan = MakePackage(extraTracks: """
                ,{"id":"op2","slot":2,"name":"队员乙"}
                ,{"id":"op3","slot":3,"name":"队员丙"}
                ,{"id":"op4","slot":4,"name":"队员丁"}
                """);
            Assert.True(window.TryLoad(plan));
            Find<ListBox>(window, "CueLayout").SelectedIndex = 1;
            var strip = Find<Canvas>(window, "CueStrip");
            clock.Now = 250;
            window.RenderPlayback();
            var automaticHeight = strip.Height;
            var height = Find<NumericUpDown>(window, "CueHeightInput");
            height.Value = 80;
            Assert.Equal(320, strip.Height);
            Assert.Equal(80, store.Load().CueRowHeight);
            Dispatcher.UIThread.RunJobs();

            var handle = Find<Border>(window, "CueResizeHandle");
            var start = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), window)!.Value;
            window.MouseDown(start, MouseButton.Left);
            var end = start + new Point(0, 40);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(360, strip.Height);
            Assert.Equal(80, store.Load().CueRowHeight);
            window.MouseUp(end, MouseButton.Left);
            Assert.Equal(90, height.Value);
            Assert.Equal(90, store.Load().CueRowHeight);

            Click(window, "CueHeightAutoButton");
            Assert.Null(store.Load().CueRowHeight);
            Assert.Equal(automaticHeight, strip.Height);
            Assert.Equal(automaticHeight / 4, (double)height.Value!.Value);
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public void FullTeamUsesFourRowsAndReturningFromPracticeRestoresTheTimedLayout()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(extraTracks: """
                ,{"id":"op2","slot":2,"name":"队员乙"}
                ,{"id":"op3","slot":3,"name":"队员丙"}
                ,{"id":"op4","slot":4,"name":"队员丁"}
                """);
            Assert.True(window.TryLoad(plan));
            var strip = Find<Canvas>(window, "CueStrip");
            var labels = Find<ListBox>(window, "CueLabels");
            var layout = Find<ListBox>(window, "CueLayout");
            var play = Find<Button>(window, "PlayButton");
            Assert.Equal(32, play.MinHeight);
            Assert.Equal(new CornerRadius(0), play.CornerRadius);
            Assert.Equal(new CornerRadius(0), Find<Border>(window, "PlaybackSummary").CornerRadius);
            Assert.Equal(Color.Parse("#F2DC87"), Assert.IsAssignableFrom<ISolidColorBrush>(play.Foreground).Color);
            Assert.Equal(0, layout.SelectedIndex);
            Assert.False(labels.IsEffectivelyVisible);
            Assert.False(layout.IsEffectivelyVisible);
            Click(window, "SettingsButton");
            clock.Now = 250;
            window.RenderPlayback();
            Assert.True(labels.IsEffectivelyVisible);
            Assert.True(layout.IsEffectivelyVisible);

            labels.SelectedIndex = 2;
            var singleHeight = strip.Height;
            layout.SelectedIndex = 1;
            Assert.Equal(singleHeight, strip.Height);
            clock.Now += 250;
            window.RenderPlayback();
            var heightSetting = Find<NumericUpDown>(window, "CueHeightInput");
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary!;
            var automaticHeight = HudCueSizing.GetRowHeight(null, (int)singleHeight, screen.WorkingArea.Height / screen.Scaling, 4);
            Assert.Equal(automaticHeight, heightSetting.Value);
            Assert.Equal(automaticHeight * 4, strip.Height);
            heightSetting.Value = 70;
            Assert.Equal(280, strip.Height);
            heightSetting.Value = (decimal)singleHeight;
            Assert.Equal(singleHeight * 4, strip.Height);
            Dispatcher.UIThread.RunJobs();
            var dividers = CueDividers(strip).ToArray();
            Assert.Equal(3, dividers.Length);
            Assert.Equal(new[] { singleHeight, singleHeight * 2, singleHeight * 3 },
                dividers.Select(Canvas.GetTop));
            var markers = strip.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Classes.Contains("hud-cue")).ToArray();
            Assert.NotEmpty(markers);
            Assert.All(markers, marker =>
            {
                Assert.Equal(marker.Width, marker.Height);
                Assert.Equal(new CornerRadius(marker.Width / 2), marker.CornerRadius);
            });
            var readout = Find<StackPanel>(window, "ClockReadout");
            Click(window, "ModeButton");
            Assert.Equal(singleHeight * 4, strip.Height);
            Assert.InRange(readout.Opacity, 0.1, 0.99);
            Assert.Empty(CueDividers(strip));
            Assert.False(layout.IsEnabled);
            Assert.True(layout.IsEffectivelyVisible);
            clock.Now += 70;
            window.RenderPlayback();
            Assert.InRange(strip.Height, singleHeight + 1, singleHeight * 4 - 1);
            var inBetween = strip.Height;

            Click(window, "ModeButton");
            Assert.Equal(inBetween, strip.Height);
            Assert.True(layout.IsEnabled);
            clock.Now += 250;
            window.RenderPlayback();
            Assert.Equal(singleHeight * 4, strip.Height);
            Assert.Equal(1, readout.Opacity);

            Click(window, "ModeButton");
            clock.Now += 250;
            window.RenderPlayback();
            Assert.Equal(singleHeight, strip.Height);
            Assert.Empty(CueDividers(strip));
            var mode = Find<Button>(window, "ModeButton");
            Dispatcher.UIThread.RunJobs();
            var center = mode.TranslatePoint(new Point(mode.Bounds.Width / 2, mode.Bounds.Height / 2), window);
            window.MouseMove(center!.Value);
            Assert.True(mode.IsPointerOver);
            Assert.Contains("hud-selected", mode.Classes);
            window.MouseMove(default);
            Click(window, "ModeButton");
            Assert.True(layout.IsEnabled);
            Assert.Equal(2, labels.SelectedIndex);
            Assert.Equal(1, layout.SelectedIndex);
            Assert.Equal(singleHeight, strip.Height);
            clock.Now += 250;
            window.RenderPlayback();
            Assert.Equal(singleHeight * 4, strip.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TimedHudShowsTheNextGroupAndEndsAtTheEndFrame()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(firstActionFields: ",\"element\":\"nature\"", extraActions: """
                ,{"id":"same","trackId":"op","type":"comboSkill","name":"同帧连携","startMs":-500,"endMs":0}
                ,{"id":"near","trackId":"op","type":"switch","name":"邻近切人","startMs":-400,"endMs":-400}
                ,{"id":"end","trackId":"op","type":"switch","name":"末尾切人","startMs":500,"endMs":500}
                """);
            Assert.True(window.TryLoad(plan));
            Assert.Contains("同帧连携", Find<TextBlock>(window, "RelatedActions").Text);
            Assert.Equal("2.0s", Find<TextBlock>(window, "ClockValue").Text);
            Click(window, "SettingsButton");
            Find<NumericUpDown>(window, "CueHeightInput").Value = 71;
            clock.Now = 250;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
            Assert.Equal(2, strip.Children.OfType<Border>()
                .Count(line => line.Classes.Contains("hud-cue-connection") && line.IsVisible));
            var cues = new[] { "1", "E", "F1" }.Select(key => strip.Children.OfType<StackPanel>()
                .Where(item => item.GetVisualDescendants().OfType<Border>()
                    .Any(border => border.Classes.Contains("hud-operation-keycap") && border.Child is TextBlock label &&
                        label.Text == key))
                .MinBy(item => item.TranslatePoint(new Point(0, 0), strip)!.Value.X)!)
                .ToArray();
            Assert.All(cues, Assert.NotNull);
            var battleKey = Assert.Single(cues[0].GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-operation-keycap"));
            Assert.Equal(Color.Parse("#90EE90"), Assert.IsAssignableFrom<ISolidColorBrush>(battleKey.BorderBrush).Color);
            foreach (var (left, right) in cues.Zip(cues.Skip(1)))
            {
                var leftEdge = left.TranslatePoint(new Point(left.Bounds.Width, 0), strip)!.Value.X;
                Assert.True(leftEdge < right.TranslatePoint(new Point(0, 0), strip)!.Value.X);
            }
            Assert.All(cues, cue => Assert.InRange(
                cue.TranslatePoint(new Point(0, cue.Bounds.Height), strip)!.Value.Y, 1, strip.Height));
            Assert.Equal(2, cues.Take(2).Count(cue => cue.GetVisualDescendants().OfType<Border>()
                .Any(border => border.Classes.Contains("hud-emphasis"))));
            var stripTop = strip.Bounds.Top;
            Click(window, "PlayButton");
            clock.Now = 2300;
            window.RenderPlayback();
            Assert.Equal("邻近切人", Find<TextBlock>(window, "ActionName").Text);
            Assert.Contains(cues[2], strip.Children);
            Assert.Contains(cues[2].GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-emphasis"));

            clock.Now = 2_850;
            window.RenderPlayback();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            Assert.False(Find<TextBlock>(window, "RelatedActions").IsEffectivelyVisible);
            Assert.Equal(stripTop, strip.Bounds.Top);
            clock.Now = 3_250;
            window.RenderPlayback();
            Assert.Equal("已完成", Find<TextBlock>(window, "ActionName").Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CueKeycapsUseEndaxisBindingsAndOmitAttackPrompts()
    {
        var window = new HudWindow();
        window.Show();
        try
        {
            using var plan = MakePackage(extraTracks: """
                ,{"id":"op4","slot":4,"name":"队员丁"}
                """, extraActions: """
                ,{"id":"basic","trackId":"op","type":"basicAttack","name":"普通攻击","actionLabel":"A1","startMs":-400,"endMs":0}
                ,{"id":"dive","trackId":"op","type":"dive","name":"下落攻击","icon":"assets/action.png","startMs":-300,"endMs":0}
                ,{"id":"finisher","trackId":"op","type":"finisher","name":"处决","icon":"assets/action.png","startMs":-200,"endMs":0}
                ,{"id":"ultimate","trackId":"op4","type":"ultimate","name":"终结技","element":"cryo","startMs":300,"endMs":400}
                ,{"id":"switch","trackId":"op4","type":"switch","name":"切人","startMs":500,"endMs":500}
                """, includeActionIcon: true);
            Assert.True(window.TryLoad(plan));
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
            Click(window, "SettingsButton");
            Find<ListBox>(window, "CueLayout").SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var keyboard = CueLabels();
            Assert.DoesNotContain("鼠标左键", keyboard);
            Assert.Contains("1", keyboard);
            Assert.Contains("E", keyboard);
            Assert.Contains("4 (Hold)", keyboard);
            Assert.Contains("F4", keyboard);
            var cap = Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border =>
                border.Classes.Contains("hud-combo-keycap"));
            var caption = Assert.IsType<TextBlock>(cap.Child);
            Assert.Equal(TextAlignment.Center, caption.TextAlignment);
            Assert.Equal(13, caption.FontSize);
            Assert.InRange(cap.Bounds.Height, 20, 24);
            var first = FindKeycap("1");
            Assert.Equal(Color.Parse("#18181C"), Assert.IsAssignableFrom<ISolidColorBrush>(first.Background).Color);
            Assert.Equal(Color.Parse("#F0F0F0"),
                Assert.IsAssignableFrom<ISolidColorBrush>(Assert.IsType<TextBlock>(first.Child).Foreground).Color);
            Assert.Equal(Color.Parse("#463E16"), Assert.IsAssignableFrom<ISolidColorBrush>(cap.Background).Color);
            var ultimate = FindKeycap("4 (Hold)");
            Assert.Equal(Color.Parse("#87CEFA"), Assert.IsAssignableFrom<ISolidColorBrush>(ultimate.BorderBrush).Color);
            Assert.NotEqual(Color.Parse("#18181C"), Assert.IsAssignableFrom<ISolidColorBrush>(ultimate.Background).Color);
            Assert.Equal(Color.Parse("#F0F0F0"),
                Assert.IsAssignableFrom<ISolidColorBrush>(Assert.IsType<TextBlock>(ultimate.Child).Foreground).Color);
            AssertFits(ultimate);
            AssertActionColors();

            var height = Find<NumericUpDown>(window, "CueHeightInput");
            height.Value = 71;
            Dispatcher.UIThread.RunJobs();
            AssertFits(FindKeycap("4 (Hold)"));
            height.Value = 94;
            var preference = Find<ListBox>(window, "CueLabels");
            preference.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var controller = CueLabels();
            Assert.DoesNotContain("X", controller);
            Assert.Contains("LB+X", controller);
            Assert.Contains("RB", controller);
            Assert.Contains("LB+A (Hold)", controller);
            Assert.Contains("LB+↓", controller);
            AssertFits(FindKeycap("LB+A (Hold)"));
            height.Value = 71;
            Dispatcher.UIThread.RunJobs();
            var compact = Assert.IsType<TextBlock>(FindKeycap("LB+A (Hold)").Child);
            Assert.InRange(compact.FontSize * (71d / 94), 11, 13);
            AssertFits(FindKeycap("LB+A (Hold)"));
            AssertFits(FindKeycap("LB+↓"));
            AssertActionColors();

            preference.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("A1", CueLabels());
            AssertActionColors();

            Border FindKeycap(string text) => Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-operation-keycap") &&
                    border.Child is TextBlock { Text: var label } && label == text);

            static void AssertFits(Border keycap)
            {
                var label = Assert.IsType<TextBlock>(keycap.Child);
                var measured = new FormattedText(label.Text!, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new Typeface(label.FontFamily, label.FontStyle, label.FontWeight),
                    label.FontSize, label.Foreground);
                Assert.InRange(measured.Width, 1, label.Bounds.Width + 0.5);
                Assert.InRange(measured.Height, 1, label.Bounds.Height + 0.5);
            }

            void AssertActionColors()
            {
                Assert.DoesNotContain(CueLabels(), label => label is "下落" or "下落攻击" or "处决");
                AssertMarker("#69C0FF", "#18181C");
                AssertMarker("#A61D24", "#F0F0F0");
            }

            void AssertMarker(string background, string foreground)
            {
                var marker = Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border =>
                    border.Classes.Contains("hud-cue") &&
                    border.Background is ISolidColorBrush brush && brush.Color == Color.Parse(background));
                var symbol = Assert.IsType<Avalonia.Controls.Shapes.Ellipse>(marker.Child);
                Assert.IsType<ImageBrush>(symbol.OpacityMask);
                Assert.Equal(Color.Parse(foreground), Assert.IsAssignableFrom<ISolidColorBrush>(symbol.Fill).Color);
            }

            string?[] CueLabels() => strip.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(156, 104, 156, 104)]
    [InlineData(512, 256, 256, 128)]
    public void WebpAvatarKeepsUsableResolution(int width, int height, int expectedWidth, int expectedHeight)
    {
        using var source = new SKBitmap(width, height);
        source.Erase(SKColors.White);
        using var webp = source.Encode(SKEncodedImageFormat.Webp, 100);
        using var plan = MakePackage(avatar: webp.ToArray());

        var window = new HudWindow();
        window.Show();
        try
        {
            Assert.True(window.TryLoad(plan));
            var avatar = Assert.IsAssignableFrom<Bitmap>(Find<Image>(window, "OperatorAvatar").Source);
            Assert.Equal(new PixelSize(expectedWidth, expectedHeight), avatar.PixelSize);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RejectedPackageKeepsTheDisplayedPlanAndNoImageFallsBackToTheName()
    {
        var window = new HudWindow();
        window.Show();
        try
        {
            using var plan = MakePackage();
            Assert.True(window.TryLoad(plan));
            Assert.Equal("练习方案", Find<TextBlock>(window, "PlanName").Text);
            Assert.Equal("1  队员甲", Find<TextBlock>(window, "OperatorName").Text);
            Assert.Null(Find<Image>(window, "OperatorAvatar").Source);
            Assert.Equal("准备战技", Find<TextBlock>(window, "ActionName").Text);

            using var invalid = new MemoryStream([1, 2, 3]);
            Assert.False(window.TryLoad(invalid));
            Assert.Equal("练习方案", Find<TextBlock>(window, "PlanName").Text);
            Assert.Contains("无法读取", Find<TextBlock>(window, "Feedback").Text);
            Assert.True(Find<Button>(window, "PlayButton").IsEnabled);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Press(Window window, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        window.RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = modifiers, RoutedEvent = InputElement.KeyDownEvent });
        window.RaiseEvent(new KeyEventArgs { Key = key, KeyModifiers = modifiers, RoutedEvent = InputElement.KeyUpEvent });
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static IEnumerable<Border> CueDividers(Canvas strip) =>
        strip.Children.OfType<Border>().Where(divider => divider.IsVisible && divider.Classes.Contains("hud-cue-divider"));

    private static void Click(Window window, string name)
    {
        var button = Find<Button>(window, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static MemoryStream MakePackage(string extraActions = "", string extraTracks = "",
        string firstActionFields = "", string resources = "", bool includeActionIcon = false, byte[]? avatar = null,
        int endMs = 500)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("plan.json").Open(), new UTF8Encoding(false)))
            {
                entry.Write($$"""
                    {
                      "kind":"EndaxisHudPlan","schemaVersion":1,"name":"练习方案","startMs":-500,"endMs":{{endMs}},
                      "tracks":[{"id":"op","slot":1,"name":"队员甲","avatar":"assets/avatar.webp"}{{extraTracks}}],
                      "actions":[
                        {"id":"first","trackId":"op","type":"battleSkill","name":"准备战技","startMs":-500,"endMs":0{{firstActionFields}}},
                        {"id":"second","trackId":"op","type":"comboSkill","name":"结束连携","startMs":100,"endMs":500}
                        {{extraActions}}
                      ]{{resources}}
                    }
                    """);
            }
            if (avatar is not null)
            {
                using var entry = zip.CreateEntry("assets/avatar.webp").Open();
                entry.Write(avatar);
            }
            if (includeActionIcon)
            {
                using var icon = zip.CreateEntry("assets/action.png").Open();
                icon.Write(Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAADklEQVR4nGP4DwQMQAAAGe8D/WzIlAgAAAAASUVORK5CYII="));
            }
        }
        stream.Position = 0;
        return stream;
    }

    private sealed class ManualClock : TimeProvider
    {
        public long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }
}
