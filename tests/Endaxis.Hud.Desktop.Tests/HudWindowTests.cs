using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
            Click(window, "SettingsButton");
            var editor = new TextBox();
            Find<StackPanel>(window, "SettingsPanel").Children.Add(editor);
            editor.RaiseEvent(new KeyEventArgs { Key = Key.D1, RoutedEvent = InputElement.KeyDownEvent });
            editor.RaiseEvent(new KeyEventArgs { Key = Key.D1, RoutedEvent = InputElement.KeyUpEvent });
            Assert.Equal("准备战技", Find<TextBlock>(window, "ActionName").Text);
            Press(window, Key.D1);
            Assert.Equal("结束连携", Find<TextBlock>(window, "ActionName").Text);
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
            Assert.Contains("下组 20 · 技力不足", label.Text);

            Click(window, "PlayButton");
            clock.Now = 2500;
            window.RenderPlayback();
            Assert.Contains("技力 30/100", label.Text);
            Assert.DoesNotContain("技力不足", label.Text);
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
            var layout = Find<ComboBox>(window, "CueLayout");
            var singleHeight = strip.Height;
            Assert.Equal(0, layout.SelectedIndex);

            layout.SelectedIndex = 1;
            Assert.Equal(singleHeight * 4, strip.Height);
            Click(window, "ModeButton");
            Assert.Equal(singleHeight, strip.Height);
            Assert.False(layout.IsEnabled);
            Click(window, "ModeButton");
            Assert.True(layout.IsEnabled);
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
