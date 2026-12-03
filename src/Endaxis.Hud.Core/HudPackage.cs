using System.IO.Compression;
using System.Text.Json;

namespace Endaxis.Hud.Core;

public sealed class HudPackage
{
    private const int MiB = 1024 * 1024;
    private const int MaxEntries = 512;
    private const int MaxArchiveBytes = 32 * MiB;
    private const int MaxManifestBytes = 2 * MiB;
    private const int MaxAssetBytes = 4 * MiB;
    private const long MaxTimeMs = 7 * 24 * 60 * 60 * 1000;

    private readonly Dictionary<string, byte[]> assets;
    public HudPlan Plan { get; }

    private HudPackage(HudPlan plan, Dictionary<string, byte[]> assets)
    {
        Plan = plan;
        this.assets = assets;
    }

    public ReadOnlyMemory<byte>? FindAsset(string? path)
    {
        if (path is null || !assets.TryGetValue(path, out var bytes))
            return null;

        return bytes;
    }

    /// <summary>Reads a bounded package from a seekable stream without extracting files or closing the stream.</summary>
    public static HudPackage Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
            throw new ArgumentException("HUD packages require a readable, seekable stream.", nameof(stream));
        if (stream.Length > MaxArchiveBytes)
            throw Invalid("The HUD package is too large.");

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaxEntries)
            throw Invalid("The HUD package has too many entries.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var images = new List<ZipArchiveEntry>();
        ZipArchiveEntry? manifest = null;
        long totalBytes = 0;

        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (!names.Add(name))
                throw Invalid($"Duplicate package entry: {name}");

            var maxBytes = MaxAssetBytes;
            if (name == "plan.json")
            {
                manifest = entry;
                maxBytes = MaxManifestBytes;
            }
            else if (IsAssetPath(name))
            {
                images.Add(entry);
            }
            else if (name.EndsWith('/') && IsAssetLocation(name[..^1]) && entry.Length == 0)
            {
                continue;
            }
            else
            {
                throw Invalid($"Invalid package entry: {name}");
            }

            if (entry.Length > maxBytes || totalBytes > MaxArchiveBytes - entry.Length)
                throw Invalid("The uncompressed HUD package exceeds the size limit.");
            totalBytes += entry.Length;
        }

        if (manifest is null)
            throw Invalid("The HUD package is missing plan.json.");
        var plan = ParseManifest(ReadEntry(manifest));
        var assets = images.ToDictionary(entry => entry.FullName, ReadEntry, StringComparer.Ordinal);
        return new HudPackage(plan, assets);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        var buffer = new byte[(int)entry.Length];
        using var source = entry.Open();
        try
        {
            source.ReadExactly(buffer);
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("A ZIP entry ended before its declared size.", error);
        }
        if (source.ReadByte() >= 0)
            throw Invalid("A ZIP entry exceeds its declared size.");
        return buffer;
    }

    private static HudPlan ParseManifest(byte[] utf8)
    {
        HudPlanDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(utf8, HudJsonContext.Default.HudPlanDocument);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Invalid plan.json.", error);
        }
        if (document is null || document.Kind != "EndaxisHudPlan")
            throw Invalid("Unsupported HUD plan kind.");
        if (document.SchemaVersion != 1)
            throw Invalid($"Unsupported HUD plan version: {document.SchemaVersion}");
        if (!IsText(document.Name) || document.StartMs < -MaxTimeMs ||
            document.EndMs > MaxTimeMs || document.EndMs < document.StartMs)
            throw Invalid("Invalid plan name or time range.");
        if (document.Tracks.Count > 4 || document.Actions.Count > 20_000)
            throw Invalid("Too many tracks or actions.");

        var trackIds = new HashSet<string>(StringComparer.Ordinal);
        var slots = new HashSet<int>();
        foreach (var track in document.Tracks)
        {
            if (track is null || !IsText(track.Id) || !IsText(track.Name) ||
                track.Slot is < 1 or > 4 || !trackIds.Add(track.Id) || !slots.Add(track.Slot))
                throw Invalid("Invalid track or duplicate track ID or slot.");
            ValidateAssetReference(track.Avatar);
        }

        var actionIds = new HashSet<string>(StringComparer.Ordinal);
        var actions = new List<HudAction>(document.Actions.Count);
        foreach (var action in document.Actions)
        {
            if (action is null || !IsText(action.Id) || !IsText(action.Name) || !IsText(action.Type) ||
                !actionIds.Add(action.Id) || !trackIds.Contains(action.TrackId) ||
                !InRange(document, action.StartMs, action.EndMs))
                throw Invalid("Invalid action identity, track or time range.");
            ValidateAssetReference(action.Icon);
            if ((action.SpCost is { } spCost && (!double.IsFinite(spCost) || spCost < 0)) ||
                !IsOptionalText(action.ActionLabel) || !IsOptionalText(action.Element))
                throw Invalid("Invalid action cue data.");

            if (action.StatusEffects is not { } effects)
            {
                actions.Add(action);
                continue;
            }

            foreach (var effect in effects)
            {
                if (effect is null || !IsText(effect.Result) || !IsOptionalText(effect.From))
                    throw Invalid("Invalid action status effect.");
                ValidateAssetReference(effect.Icon);
                ValidateAssetReference(effect.FromIcon);
            }
            actions.Add(action with { StatusEffects = Freeze(effects) });
        }

        return new HudPlan(document.Name, document.StartMs, document.EndMs,
            Freeze(document.Tracks), Freeze(actions.OrderBy(action => action.StartMs)),
            ValidateResources(document, trackIds));
    }

    private static HudResources? ValidateResources(HudPlanDocument document, HashSet<string> trackIds)
    {
        if (document.Resources is not { } resources)
            return null;

        var skillPoints = resources.SkillPoints is { } skill
            ? skill with { Points = ValidatePoints(document, skill.Max, skill.Points) }
            : null;

        var energyTracks = new HashSet<string>(StringComparer.Ordinal);
        var energy = new List<HudUltimateEnergy>();
        foreach (var item in resources.UltimateEnergy ?? [])
        {
            if (item is null || !trackIds.Contains(item.TrackId) || !energyTracks.Add(item.TrackId))
                throw Invalid("Invalid or duplicate ultimate energy track.");
            energy.Add(item with { Points = ValidatePoints(document, item.Max, item.Points) });
        }

        var windows = resources.ComboWindows ?? [];
        if (windows.Any(window => window is null || !trackIds.Contains(window.TrackId) ||
            !InRange(document, window.StartMs, window.EndMs)))
            throw Invalid("Invalid combo window.");
        var enemyBuffs = resources.EnemyBuffs;
        if (enemyBuffs is not null)
        {
            var buffIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var buff in enemyBuffs)
            {
                if (buff is null || !IsText(buff.Id) || !buffIds.Add(buff.Id) ||
                    !IsText(buff.BuffId) || !IsText(buff.Name) || !IsOptionalText(buff.EndReason) ||
                    !InRange(document, buff.StartMs, buff.EndMs) ||
                    buff.Layers < 1 || buff.DisplayCount is < 0 || buff.MaxStackCount is < 0 ||
                    buff.StartSequence is < 0)
                    throw Invalid("Invalid enemy buff.");
                ValidateAssetReference(buff.Icon);
            }
        }
        return new HudResources(skillPoints, Freeze(energy), Freeze(windows),
            enemyBuffs is null ? null : Freeze(enemyBuffs));
    }

    private static IReadOnlyList<HudResourcePoint> ValidatePoints(
        HudPlanDocument document, double max, IReadOnlyList<HudResourcePoint> points)
    {
        if (!double.IsFinite(max) || max <= 0)
            throw Invalid("Invalid resource maximum.");
        var previous = document.StartMs;
        foreach (var point in points)
        {
            if (point is null || point.TimeMs < previous || point.TimeMs > document.EndMs ||
                !double.IsFinite(point.Value) || point.Value < 0 || point.Value > max)
                throw Invalid("Invalid or unsorted resource sample.");
            previous = point.TimeMs;
        }
        return Freeze(points);
    }

    private static bool InRange(HudPlanDocument document, long start, long end) =>
        start >= document.StartMs && end >= start && end <= document.EndMs;

    private static bool IsText(string value) => value.Length <= 512 && !string.IsNullOrWhiteSpace(value);
    private static bool IsOptionalText(string? value) => value is null || IsText(value);

    private static void ValidateAssetReference(string? path)
    {
        if (path is not null && !IsAssetPath(path))
            throw Invalid("An icon reference must point to a PNG or WebP file under assets/.");
    }

    private static bool IsAssetPath(string path) => path.StartsWith("assets/", StringComparison.Ordinal) &&
        IsAssetLocation(path) && (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));

    private static bool IsAssetLocation(string path) => path.Length <= 240 &&
        (path == "assets" || path.StartsWith("assets/", StringComparison.Ordinal)) &&
        path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..") &&
            segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'));

    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());

    private static InvalidDataException Invalid(string message) => new(message);
}
