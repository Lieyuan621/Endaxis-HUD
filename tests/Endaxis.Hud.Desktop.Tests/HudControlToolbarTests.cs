using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class HudControlToolbarTests
{
    [AvaloniaFact]
    public void LockedHudHasIndependentPlaybackAndUnlockControls()
    {
        var actions = new List<string>();
        var owner = new Window();
        owner.Show();
        try
        {
            var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary!;
            owner.Position = new PixelPoint(screen.WorkingArea.X, screen.WorkingArea.Y);
            using var toolbar = new HudControlToolbar(owner,
                () => actions.Add("play"), _ => { }, () => { }, () => actions.Add("unlock"), () => { },
                () => actions.Add("settings"));
            toolbar.UpdatePlayback(canPlay: true, isPlaying: true);
            toolbar.SetLocked(true);
            var controls = Assert.Single(owner.OwnedWindows);
            Assert.True(controls.IsVisible);
            Assert.False(controls.ShowActivated);
            Assert.False(controls.ShowInTaskbar);
            Assert.InRange(controls.Position.Y - owner.Position.Y, 0, (int)Math.Ceiling(4 * screen.Scaling));
            var playback = FindButton("HudToolbarPlay");
            Assert.Equal("暂停", playback.Content);
            Assert.Equal(32, playback.MinHeight);
            Assert.Equal(Color.Parse("#F2DC87"), Assert.IsAssignableFrom<ISolidColorBrush>(playback.Foreground).Color);
            Dispatcher.UIThread.RunJobs();
            var backwardButton = FindButton("HudToolbarBackward");
            var forwardButton = FindButton("HudToolbarForward");
            var back = AssertCenteredArrow(backwardButton);
            var forward = AssertCenteredArrow(forwardButton);
            Assert.Same(back.Data, forward.Data);
            Assert.Equal(-1, Assert.IsType<ScaleTransform>(back.RenderTransform).ScaleX);

            foreach (var id in new[] { "Play", "Settings", "Unlock" })
            {
                var button = FindButton("HudToolbar" + id);
                Assert.Null(button.RenderTransform);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }
            Assert.Equal(["play", "settings", "unlock"], actions);

            toolbar.SetLocked(false);
            Assert.False(controls.IsVisible);

            Button FindButton(string id) => Assert.Single(controls.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == id);

            static ShapePath AssertCenteredArrow(Button button)
            {
                var arrow = Assert.IsType<ShapePath>(button.Content);
                var center = arrow.TranslatePoint(arrow.RenderedGeometry!.Bounds.Center, button)!.Value;
                Assert.InRange(center.X - button.Bounds.Width / 2, -0.75, 0.75);
                Assert.InRange(center.Y - button.Bounds.Height / 2, -0.75, 0.75);
                return arrow;
            }
        }
        finally
        {
            owner.Close();
        }
    }
}
