using System.IO.Compression;
using System.Text;
using Avalonia;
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
            Assert.Equal(0, layout.SelectedIndex);
            Assert.False(labels.IsEffectivelyVisible);
            Assert.False(layout.IsEffectivelyVisible);
            Click(window, "SettingsButton");
            Assert.True(labels.IsEffectivelyVisible);
            Assert.True(layout.IsEffectivelyVisible);

            labels.SelectedIndex = 2;
            var singleHeight = strip.Height;
            layout.SelectedIndex = 1;
            var heightSetting = Find<ListBox>(window, "CueHeightSetting");
            Assert.Equal(0, heightSetting.SelectedIndex);
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary!;
            var scale = HudWindow.GetCueScale(HudCueHeight.Auto, screen.WorkingArea.Height / screen.Scaling, singleHeight, 4);
            Assert.Equal(Math.Ceiling(singleHeight * scale) * 4, strip.Height);
            heightSetting.SelectedIndex = (int)HudCueHeight.Compact;
            Assert.Equal(Math.Ceiling(singleHeight * 0.75) * 4, strip.Height);
            heightSetting.SelectedIndex = (int)HudCueHeight.Standard;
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
            Click(window, "SettingsButton");
            Find<ListBox>(window, "CueHeightSetting").SelectedIndex = (int)HudCueHeight.Compact;
            Dispatcher.UIThread.RunJobs();
            var strip = Find<Canvas>(window, "CueStrip");
            var badge = Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.IsEffectivelyVisible && border.Classes.Contains("hud-cue-count"));
            Assert.Equal("+1", Assert.IsType<TextBlock>(badge.Child).Text);
            var marker = Assert.Single(Assert.IsType<Grid>(badge.Parent).Children.OfType<Border>(),
                border => border.Classes.Contains("hud-cue"));
            var left = marker.TranslatePoint(default, strip)!.Value;
            var right = marker.TranslatePoint(new Point(marker.Bounds.Width, marker.Bounds.Height), strip)!.Value;
            Assert.Equal(marker.Width * 0.75, right.X - left.X, 5);
            Assert.InRange((left.X + right.X) / 2 - Canvas.GetLeft(Find<Border>(window, "CueGate")), -0.5, 0.5);
            Assert.InRange(right.Y, 1, strip.Height);
            AssertReadyKey("1");
            Click(window, "PlayButton");
            clock.Now = 2_600;
            window.RenderPlayback();
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
            AssertReadyKey("E");
            clock.Now = 3_000;
            window.RenderPlayback();
            Assert.Equal("已完成", Find<TextBlock>(window, "ActionName").Text);

            void AssertReadyKey(string key)
            {
                var ready = Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                    border => border.Classes.Contains("hud-keycap-ready"));
                Assert.Equal(key, Assert.IsType<TextBlock>(ready.Child).Text);
            }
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
                ,{"id":"ultimate","trackId":"op4","type":"ultimate","name":"终结技","startMs":300,"endMs":400}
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
            Assert.Equal(Color.Parse("#FFD700"), Assert.IsAssignableFrom<ISolidColorBrush>(first.Background).Color);
            Assert.Equal(Color.Parse("#18181C"),
                Assert.IsAssignableFrom<ISolidColorBrush>(Assert.IsType<TextBlock>(first.Child).Foreground).Color);
            Assert.NotEqual(Color.Parse("#FFD700"), Assert.IsAssignableFrom<ISolidColorBrush>(cap.Background).Color);
            AssertFits(FindKeycap("4 (Hold)"));
            AssertActionColors();

            var height = Find<ListBox>(window, "CueHeightSetting");
            height.SelectedIndex = (int)HudCueHeight.Compact;
            Dispatcher.UIThread.RunJobs();
            AssertFits(FindKeycap("4 (Hold)"));
            height.SelectedIndex = (int)HudCueHeight.Standard;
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
            height.SelectedIndex = (int)HudCueHeight.Compact;
            Dispatcher.UIThread.RunJobs();
            var compact = Assert.IsType<TextBlock>(FindKeycap("LB+A (Hold)").Child);
            Assert.InRange(compact.FontSize * 0.75, 11, 13);
            AssertFits(FindKeycap("LB+A (Hold)"));
            AssertFits(FindKeycap("LB+↓"));
            AssertActionColors();

            preference.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("A1", CueLabels());
            AssertActionColors();

            Border FindKeycap(string text) => Assert.Single(strip.GetVisualDescendants().OfType<Border>(),
                border => border.Classes.Contains("hud-keycap") && border.Child is TextBlock { Text: var label } && label == text);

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
        string firstCost = "", string resources = "", bool includeActionIcon = false, byte[]? avatar = null)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("plan.json").Open(), new UTF8Encoding(false)))
            {
                entry.Write($$"""
                    {
                      "kind":"EndaxisHudPlan","schemaVersion":1,"name":"练习方案","startMs":-500,"endMs":500,
                      "tracks":[{"id":"op","slot":1,"name":"队员甲","avatar":"assets/avatar.webp"}{{extraTracks}}],
                      "actions":[
                        {"id":"first","trackId":"op","type":"battleSkill","name":"准备战技","startMs":-500,"endMs":0{{firstCost}}},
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
