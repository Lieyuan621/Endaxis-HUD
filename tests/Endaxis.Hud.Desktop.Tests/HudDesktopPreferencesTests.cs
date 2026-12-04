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
                CueRowHeight = 87,
                WindowPosition = new(-300, 40),
            };
            store.Save(preferences);
            Assert.Equal(preferences.Normalize(), store.Load());

            File.WriteAllText(path, """
                {"hudOpacity":1,"startDelaySeconds":3,"showStatusEffects":false,"windowBounds":{"x":-300,"y":40,"width":950,"height":280,"autoHeight":false}}
                """);
            var upgraded = store.Load();
            Assert.Equal(0.5, upgraded.HudOpacity);
            Assert.Null(upgraded.CueRowHeight);
            Assert.Equal(3, upgraded.StartDelaySeconds);
            Assert.Equal(new HudWindowPosition(-300, 40), upgraded.WindowPosition);
            store.Save(upgraded with { HudOpacity = 1 });
            Assert.Equal(1, store.Load().HudOpacity);

            File.WriteAllText(path, "{\"secondsAhead\":");
            Assert.Equal(new HudDesktopPreferences(), store.Load());

            File.WriteAllText(path, """{"cueHeight":1,"labelIndex":2,"motionEnabled":false}""");
            Assert.Equal(65, store.Load().CueRowHeight);
            File.WriteAllText(path, """{"cueHeight":2,"labelIndex":0}""");
            Assert.Equal(94, store.Load().CueRowHeight);
            File.WriteAllText(path, """{"cueHeight":2,"cueRowHeight":110}""");
            Assert.Equal(110, store.Load().CueRowHeight);
            store.Save(store.Load());
            Assert.DoesNotContain("\"cueHeight\"", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
