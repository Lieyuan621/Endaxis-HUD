using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal sealed record HudDesktopPreferences(
    double SecondsAhead = 3,
    double StartDelaySeconds = 2,
    double InputTolerance = 0.25,
    bool ShowBasic = true,
    bool ShowHeavy = true,
    bool ShowStatusEffects = true,
    bool CompactMode = false,
    double HudOpacity = 1,
    HudPlaybackMode Mode = HudPlaybackMode.Timed,
    int LayoutIndex = 0,
    int LabelIndex = 0,
    HudWindowBounds? WindowBounds = null)
{
    public HudDesktopPreferences Normalize() => this with
    {
        SecondsAhead = Limit(SecondsAhead, 1, 10, 3),
        StartDelaySeconds = Limit(StartDelaySeconds, 0, 10, 2),
        InputTolerance = Limit(InputTolerance, 0.05, 1, 0.25),
        HudOpacity = Limit(HudOpacity, 0.2, 1, 1),
        Mode = Mode == HudPlaybackMode.Practice ? Mode : HudPlaybackMode.Timed,
        LayoutIndex = LayoutIndex is 0 or 1 ? LayoutIndex : 0,
        LabelIndex = LabelIndex is >= 0 and <= 2 ? LabelIndex : 0,
        WindowBounds = WindowBounds?.HasValidSize == true ? WindowBounds : null,
    };

    private static double Limit(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

internal sealed record HudWindowBounds(int X, int Y, double Width, double Height, bool AutoHeight = true)
{
    internal bool HasValidSize =>
        double.IsFinite(Width) && Width > 0 && double.IsFinite(Height) && Height > 0;

    public static HudWindowBounds? Capture(Window window)
    {
        var bounds = new HudWindowBounds(window.Position.X, window.Position.Y,
            window.ClientSize.Width, window.ClientSize.Height, window.SizeToContent.HasFlag(SizeToContent.Height));
        return bounds.HasValidSize ? bounds : null;
    }

    public void Restore(Window window)
    {
        if (!HasValidSize)
            return;

        var screen = window.Screens.ScreenFromPoint(new PixelPoint(X, Y)) ?? window.Screens.Primary;
        if (screen is null)
            return;

        var fitted = Fit(screen.WorkingArea, screen.Scaling);
        window.Width = fitted.Width;
        window.SizeToContent = AutoHeight ? SizeToContent.Height : SizeToContent.Manual;
        if (!AutoHeight)
            window.Height = fitted.Height;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(fitted.X, fitted.Y);
    }

    internal HudWindowBounds Fit(PixelRect workArea, double scaling)
    {
        var width = Math.Min(Width, workArea.Width / scaling);
        var height = Math.Min(Height, workArea.Height / scaling);
        var widthInPixels = (int)Math.Ceiling(width * scaling);
        var heightInPixels = (int)Math.Ceiling(height * scaling);
        return this with
        {
            X = Math.Clamp(X, workArea.X, workArea.Right - Math.Min(widthInPixels, workArea.Width)),
            Y = Math.Clamp(Y, workArea.Y, workArea.Bottom - Math.Min(heightInPixels, workArea.Height)),
            Width = width,
            Height = height,
        };
    }
}

internal sealed class HudDesktopPreferencesStore(string? path)
{
    private readonly string? filePath = path is null ? null : Path.GetFullPath(path);

    public CountdownReferenceStore? CreateCountdownStore() => filePath is { } path
        ? new CountdownReferenceStore(Path.Combine(Path.GetDirectoryName(path)!, "countdown-reference.json"))
        : null;

    public static HudDesktopPreferencesStore CreateDefault()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new(string.IsNullOrEmpty(localData)
            ? null : Path.Combine(localData, "Endaxis HUD", "preferences.json"));
    }

    public HudDesktopPreferences Load()
    {
        if (filePath is not null)
        {
            try
            {
                using var stream = File.OpenRead(filePath);
                return JsonSerializer.Deserialize(stream, HudDesktopJsonContext.Default.HudDesktopPreferences)?
                    .Normalize() ?? new();
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                // A settings file can be missing, damaged or inaccessible.
            }
        }
        return new();
    }

    public void Save(HudDesktopPreferences preferences)
    {
        if (filePath is null)
            return;

        // Replace the settings in one move so an interrupted write preserves the last valid file.
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            using (var stream = File.Create(temporaryPath))
                JsonSerializer.Serialize(stream, preferences.Normalize(), HudDesktopJsonContext.Default.HudDesktopPreferences);
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException)
            {
                // The same access failure can prevent removal of the unfinished write.
            }
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(HudDesktopPreferences))]
[JsonSerializable(typeof(CountdownReference))]
internal partial class HudDesktopJsonContext : JsonSerializerContext;
