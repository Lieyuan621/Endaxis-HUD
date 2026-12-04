using Endaxis.Hud.Core;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class HudDesktopPreferencesTests
{
    [Fact]
    public void SettingsRoundTripAndMalformedFileRecoversLegacyDefaults()
    {
        var path = Path.GetTempFileName();
        try
        {
            var store = new HudDesktopPreferencesStore(path);
            var preferences = new HudDesktopPreferences
            {
                SecondsAhead = 5.5,
                StartDelaySeconds = 1.5,
                InputTolerance = 0.4,
                HudOpacity = 0.7,
                ShowBasic = false,
                ShowHeavy = false,
                CompactMode = true,
                Mode = HudPlaybackMode.Practice,
                LayoutIndex = 1,
                LabelIndex = 2,
                CueHeight = HudCueHeight.Compact,
                WindowPosition = new(-300, 40),
            };
            store.Save(preferences);
            Assert.Equal(preferences.Normalize(), store.Load());

            File.WriteAllText(path, """
                {"hudOpacity":1,"startDelaySeconds":3,"showStatusEffects":false,"windowBounds":{"x":-300,"y":40,"width":950,"height":280,"autoHeight":false}}
                """);
            var upgraded = store.Load();
            Assert.Equal(0.5, upgraded.HudOpacity);
            Assert.Equal(HudCueHeight.Auto, upgraded.CueHeight);
            Assert.Equal(3, upgraded.StartDelaySeconds);
            Assert.Equal(new HudWindowPosition(-300, 40), upgraded.WindowPosition);
            store.Save(upgraded with { HudOpacity = 1 });
            Assert.Equal(1, store.Load().HudOpacity);

            File.WriteAllText(path, "{\"secondsAhead\":");
            Assert.Equal(new HudDesktopPreferences(), store.Load());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
