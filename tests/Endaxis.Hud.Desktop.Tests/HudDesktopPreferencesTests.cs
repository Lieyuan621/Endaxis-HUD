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
                ShowStatusEffects = false,
                CompactMode = true,
                Mode = HudPlaybackMode.Practice,
                LayoutIndex = 1,
                LabelIndex = 2,
                WindowBounds = new(-300, 40, 950, 280, AutoHeight: false),
            };
            store.Save(preferences);
            Assert.Equal(preferences, store.Load());

            File.WriteAllText(path, "{\"secondsAhead\":");
            Assert.Equal(new HudDesktopPreferences(), store.Load());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
