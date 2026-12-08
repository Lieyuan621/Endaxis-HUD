using System.Text.Json;
using System.Text.Json.Serialization;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal sealed record HudDesktopPreferences(
    double SecondsAhead = 3,
    double StartDelaySeconds = 2,
    double InputTolerance = 0.25,
    bool ShowBasic = true,
    bool ShowHeavy = true,
    bool CompactMode = false,
    double HudOpacity = HudDesktopPreferences.DefaultHudOpacity,
    HudPlaybackMode Mode = HudPlaybackMode.Timed,
    int LayoutIndex = 0,
    int LabelIndex = 0,
    [property: JsonPropertyName("windowBounds")] HudWindowPosition? WindowPosition = null,
    int? CueRowHeight = null)
{
    internal const double DefaultHudOpacity = 0.5;
    private const int CurrentAppearanceVersion = 1;

    public int AppearanceVersion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseCenteredWidth { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RecordingDirectory { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HudBindingRow[]? KeyBindings { get; init; }

    [JsonPropertyName("cueHeight")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyCueHeight { get; init; }

    public HudDesktopPreferences Normalize()
    {
        var labels = LabelIndex is >= 0 and <= 2 ? LabelIndex : 0;
        var standard = HudCueSizing.StandardRowHeight(labels);
        var height = CueRowHeight ?? (LegacyCueHeight switch
        {
            1 => HudCueSizing.MinimumRowHeight(standard),
            2 => standard,
            _ => (int?)null,
        });
        return this with
        {
            SecondsAhead = Limit(SecondsAhead, 1, 10, 3),
            StartDelaySeconds = Limit(StartDelaySeconds, 0, 10, 2),
            InputTolerance = Limit(InputTolerance, 0.05, 1, 0.25),
            HudOpacity = Limit(HudOpacity, 0, 1, DefaultHudOpacity),
            AppearanceVersion = Math.Max(AppearanceVersion, CurrentAppearanceVersion),
            Mode = Mode == HudPlaybackMode.Practice ? Mode : HudPlaybackMode.Timed,
            LayoutIndex = LayoutIndex is 0 or 1 ? LayoutIndex : 0,
            LabelIndex = labels,
            CueRowHeight = height is { } manual
                ? Math.Clamp(manual, HudCueSizing.MinimumRowHeight(standard), HudCueSizing.MaximumRowHeight)
                : null,
            LegacyCueHeight = null,
            RecordingDirectory = RecordingDirectory is { Length: > 0 } directory && Path.IsPathFullyQualified(directory)
                ? directory : null,
        };
    }

    internal HudDesktopPreferences RestoreAppearance() =>
        // Unversioned settings stored 1 even when the user never touched the opacity setting.
        (AppearanceVersion == 0 && HudOpacity == 1
            ? this with { HudOpacity = DefaultHudOpacity }
            : this).Normalize();

    private static double Limit(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

internal sealed record HudWindowPosition(int X, int Y);

internal sealed class HudDesktopPreferencesStore(string? path)
{
    private readonly string? filePath = path is null ? null : Path.GetFullPath(path);

    public string? DefaultRecordingDirectory => filePath is { } path
        ? Path.Combine(Path.GetDirectoryName(path)!, "recordings") : null;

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
                    .RestoreAppearance() ?? new();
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
