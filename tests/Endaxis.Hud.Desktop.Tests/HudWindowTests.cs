using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
        var window = new HudWindow();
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
    public void DisplaysKnownGroupCostAndUpdatesShortageWhenSkillPointsChange()
    {
        var clock = new ManualClock();
        var window = new HudWindow(clock);
        window.Show();
        try
        {
            using var plan = MakePackage(firstCost: ",\"spCost\":20", resources: """
                ,"resources":{"skillPoints":{"max":100,"points":[{"timeMs":-500,"value":8},{"timeMs":0,"value":30}]}}
                """);
            Assert.True(window.TryLoad(plan));
            var meter = Assert.IsType<StackPanel>(Assert.Single(Find<WrapPanel>(window, "ResourceMeters").Children));
            var label = Assert.IsType<TextBlock>(meter.Children[0]);
            Assert.Equal(0, Assert.IsType<ProgressBar>(meter.Children[1]).MinWidth);
            var cost = Find<TextBlock>(window, "SkillPointStatus");
            Assert.Contains("下组 20 · 技力不足", cost.Text);
            var resourcePanel = Find<Border>(window, "ResourcesPanel");
            Dispatcher.UIThread.RunJobs();
            window.MinWidth = 0;
            window.Width = 720;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Grid.GetColumn(resourcePanel));
            window.Width = 520;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, Grid.GetRow(resourcePanel));
            Assert.Equal(0, Grid.GetColumn(resourcePanel));

            Click(window, "PlayButton");
            clock.Now = 2500;
            window.RenderPlayback();
            Assert.Contains("技力 30/100", label.Text);
            Assert.DoesNotContain("技力不足", cost.Text ?? string.Empty);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FullTeamUsesFourRowsAndReturningFromPracticeRestoresTheTimedLayout()
    {
        var window = new HudWindow();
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
            var singleHeight = strip.Height;
            Assert.Equal(0, layout.SelectedIndex);
            Assert.False(labels.IsEffectivelyVisible);
            Assert.False(layout.IsEffectivelyVisible);
            Click(window, "SettingsButton");
            Assert.True(labels.IsEffectivelyVisible);
            Assert.True(layout.IsEffectivelyVisible);

            labels.SelectedIndex = 2;
            layout.SelectedIndex = 1;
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
            Click(window, "ModeButton");
            Assert.Equal(singleHeight, strip.Height);
            Assert.Empty(CueDividers(strip));
            Assert.False(layout.IsEnabled);
            Assert.True(layout.IsEffectivelyVisible);
            var mode = Find<Button>(window, "ModeButton");
            var selected = Assert.IsAssignableFrom<ISolidColorBrush>(mode.Background).Color;
            Dispatcher.UIThread.RunJobs();
            var center = mode.TranslatePoint(new Point(mode.Bounds.Width / 2, mode.Bounds.Height / 2), window);
            window.MouseMove(center!.Value);
            Assert.True(mode.IsPointerOver);
            var hover = Assert.IsAssignableFrom<ISolidColorBrush>(mode.Background).Color;
            Assert.Equal((selected.R, selected.G, selected.B), (hover.R, hover.G, hover.B));
            Assert.True(hover.A >= selected.A);
            window.MouseMove(default);
            Click(window, "ModeButton");
            Assert.True(layout.IsEnabled);
            Assert.Equal(2, labels.SelectedIndex);
            Assert.Equal(1, layout.SelectedIndex);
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
            using var plan = MakePackage(extraActions: """
                ,{"id":"same","trackId":"op","type":"comboSkill","name":"同帧连携","startMs":-500,"endMs":0}
                ,{"id":"end","trackId":"op","type":"switch","name":"末尾切人","startMs":500,"endMs":500}
                """);
            Assert.True(window.TryLoad(plan));
            Assert.Contains("同帧连携", Find<TextBlock>(window, "RelatedActions").Text);
            Assert.Equal("2.0s", Find<TextBlock>(window, "ClockValue").Text);
            Click(window, "PlayButton");
            clock.Now = 2_600;
            window.RenderPlayback();
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            clock.Now = 3_000;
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
                ,{"id":"dive","trackId":"op","type":"dive","name":"下落攻击","startMs":-300,"endMs":0}
                ,{"id":"finisher","trackId":"op","type":"finisher","name":"处决","startMs":-200,"endMs":0}
                ,{"id":"ultimate","trackId":"op4","type":"ultimate","name":"终结技","startMs":300,"endMs":400}
                ,{"id":"switch","trackId":"op4","type":"switch","name":"切人","startMs":500,"endMs":500}
                """);
            Assert.True(window.TryLoad(plan));
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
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
            AssertActionTag("下落", "#69C0FF");
            AssertActionTag("处决", "#A61D24");

            Click(window, "SettingsButton");
            var preference = Find<ListBox>(window, "CueLabels");
            preference.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var controller = CueLabels();
            Assert.DoesNotContain("X", controller);
            Assert.Contains("LB+X", controller);
            Assert.Contains("RB", controller);
            Assert.Contains("LB+A (Hold)", controller);
            Assert.Contains("LB+↓", controller);
            AssertActionTag("下落", "#69C0FF");
            AssertActionTag("处决", "#A61D24");

            preference.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("A1", CueLabels());
            AssertActionTag("下落攻击", "#69C0FF");
            AssertActionTag("处决", "#A61D24");

            void AssertActionTag(string text, string color)
            {
                var tag = Assert.Single(strip.GetVisualDescendants().OfType<Border>(), border =>
                    border.Classes.Contains("hud-keycap") && border.Child is TextBlock { Text: var label } && label == text);
                Assert.Equal(Color.Parse(color), Assert.IsAssignableFrom<ISolidColorBrush>(tag.Background).Color);
            }

            string?[] CueLabels() => strip.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible).Select(text => text.Text).ToArray();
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

    private static void Press(Window window, Key key)
    {
        window.RaiseEvent(new KeyEventArgs { Key = key, RoutedEvent = InputElement.KeyDownEvent });
        window.RaiseEvent(new KeyEventArgs { Key = key, RoutedEvent = InputElement.KeyUpEvent });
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
        string firstCost = "", string resources = "")
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("plan.json").Open(), new UTF8Encoding(false)))
            {
                entry.Write($$"""
                    {
                      "kind":"EndaxisHudPlan","schemaVersion":1,"name":"练习方案","startMs":-500,"endMs":500,
                      "tracks":[{"id":"op","slot":1,"name":"队员甲","avatar":"assets/avatar.png"}{{extraTracks}}],
                      "actions":[
                        {"id":"first","trackId":"op","type":"battleSkill","name":"准备战技","startMs":-500,"endMs":0{{firstCost}}},
                        {"id":"second","trackId":"op","type":"comboSkill","name":"结束连携","startMs":100,"endMs":500}
                        {{extraActions}}
                      ]{{resources}}
                    }
                    """);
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
