using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Endaxis.Hud.Desktop;

internal static class HudTheme
{
    public static T Get<T>(string key) =>
        Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value) && value is T resource
            ? resource
            : throw new InvalidOperationException($"Missing HUD theme resource: {key}");

    public static IBrush Brush(string key) => Get<IBrush>(key);

    public static ShapePath Icon(string key) =>
        new() { Classes = { "hud-icon" }, Data = Get<Geometry>(key) };

    public static ShapePath Chevron(bool mirrored = false)
    {
        var icon = new ShapePath { Classes = { "hud-icon", "hud-chevron" } };
        icon.Classes.Set("hud-mirrored", mirrored);
        return icon;
    }
}
