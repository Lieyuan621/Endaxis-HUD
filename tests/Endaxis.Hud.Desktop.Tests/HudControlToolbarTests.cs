using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Xunit;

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
            using var toolbar = new HudControlToolbar(owner,
                () => actions.Add("play"), _ => { }, () => { }, () => actions.Add("unlock"), () => { });
            toolbar.UpdatePlayback(canPlay: true, isPlaying: true);
            toolbar.SetLocked(true);
            var controls = Assert.Single(owner.OwnedWindows);
            Assert.True(controls.IsVisible);
            Assert.False(controls.ShowActivated);
            Assert.False(controls.ShowInTaskbar);
            Assert.Equal("暂停", FindButton("HudToolbarPlay").Content);

            foreach (var id in new[] { "Play", "Unlock" })
            {
                var button = FindButton("HudToolbar" + id);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }
            Assert.Equal(["play", "unlock"], actions);

            toolbar.SetLocked(false);
            Assert.False(controls.IsVisible);

            Button FindButton(string id) => Assert.Single(controls.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == id);
        }
        finally
        {
            owner.Close();
        }
    }
}
