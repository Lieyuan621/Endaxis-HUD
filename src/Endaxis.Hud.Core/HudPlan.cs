using System.Text.Json.Serialization;

namespace Endaxis.Hud.Core;

public sealed record HudTrack(string Id, int Slot, string Name, string? Avatar = null);

public sealed record HudAction(
    string Id, string TrackId, string Type, string Name, long StartMs, long EndMs,
    string? Icon = null, bool HeavyAttack = false, double? SpCost = null,
    string? ActionLabel = null, string? Element = null);

public sealed record HudResourcePoint(long TimeMs, double Value);
public sealed record HudSkillPoints(double Max, IReadOnlyList<HudResourcePoint> Points);
public sealed record HudUltimateEnergy(string TrackId, double Max, IReadOnlyList<HudResourcePoint> Points);
public sealed record HudComboWindow(string TrackId, long StartMs, long EndMs);
public sealed record HudResources(
    HudSkillPoints? SkillPoints = null,
    IReadOnlyList<HudUltimateEnergy>? UltimateEnergy = null,
    IReadOnlyList<HudComboWindow>? ComboWindows = null);

public sealed record HudPlan(
    string Name, long StartMs, long EndMs, IReadOnlyList<HudTrack> Tracks,
    IReadOnlyList<HudAction> Actions, HudResources? Resources);

internal sealed record HudPlanDocument(
    string Kind, int SchemaVersion, string Name, long StartMs, long EndMs,
    IReadOnlyList<HudTrack> Tracks, IReadOnlyList<HudAction> Actions, HudResources? Resources = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(HudPlanDocument))]
internal partial class HudJsonContext : JsonSerializerContext;
