using System.IO.Compression;
using System.Text;
using Endaxis.Hud.Core;

Console.OutputEncoding = Encoding.UTF8;

try
{
    switch (args)
    {
        case ["pack", var manifest, var output]:
            PackFixture(manifest, output);
            return 0;
        case ["inspect", var path]:
            PrintPlan(Open(path));
            return 0;
        case ["demo", var path]:
            var package = Open(path);
            PrintPlan(package);
            RunDemo(package);
            return 0;
        default:
            Console.Error.WriteLine("Usage: pack <fixture.json> <output.endaxis-hud> | inspect <package> | demo <package>");
            return 2;
    }
}
catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"HUD: {error.Message}");
    return 1;
}

static HudPackage Open(string path)
{
    using var input = File.OpenRead(path);
    return HudPackage.Read(input);
}

static void PackFixture(string manifest, string output)
{
    using var input = File.OpenRead(manifest);
    if (input.Length > 2 * 1024 * 1024)
        throw new InvalidDataException("The demo manifest is too large.");

    using var buffer = new MemoryStream();
    using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
    using (var entry = zip.CreateEntry("plan.json").Open())
        input.CopyTo(entry);

    buffer.Position = 0;
    var package = HudPackage.Read(buffer);
    using var file = File.Open(output, FileMode.CreateNew, FileAccess.Write);
    buffer.WriteTo(file);
    Console.WriteLine($"Packed {package.Plan.Name} ({file.Length} bytes).");
}

static void PrintPlan(HudPackage package)
{
    var plan = package.Plan;
    Console.WriteLine($"{plan.Name} [{plan.StartMs}, {plan.EndMs}] ms");
    foreach (var track in plan.Tracks)
    {
        var label = package.FindAsset(track.Avatar) is null ? "text fallback" : "embedded avatar";
        Console.WriteLine($"  Slot {track.Slot}: {track.Name} ({label})");
    }
    foreach (var action in plan.Actions)
        Console.WriteLine($"  {action.StartMs,6} ms  {action.TrackId}  {action.Name} ({action.Type})");
    if (plan.Resources is { } resources)
        Console.WriteLine($"  Resources: {resources.SkillPoints?.Points.Count ?? 0} SP samples, " +
            $"{resources.UltimateEnergy?.Count ?? 0} energy tracks, {resources.ComboWindows?.Count ?? 0} combo windows.");
}

static void RunDemo(HudPackage package)
{
    var time = new DemoClock();
    var player = new HudPlayer(package, time);
    if (player.Play())
    {
        var start = player.Snapshot();
        Console.WriteLine($"Timed: countdown {start.WaitRemainingMs} ms.");
        time.Advance(start.WaitRemainingMs + package.Plan.EndMs - start.PositionMs);
        var end = player.Snapshot();
        Console.WriteLine($"Timed: finished={end.IsFinished}, position={end.PositionMs} ms.");
    }

    player.SetMode(HudPlaybackMode.Practice);
    if (!player.Play())
        return;

    var slots = package.Plan.Tracks.ToDictionary(track => track.Id, track => track.Slot);
    while (player.Snapshot().NextAction is { } next)
    {
        var slot = slots[next.TrackId];
        HudInput input = next.Type switch
        {
            "battleSkill" => new(HudInputKind.BattleSkill, slot),
            "ultimate" => new(HudInputKind.Ultimate, slot),
            "switch" => new(HudInputKind.Switch, slot),
            "comboSkill" => new(HudInputKind.ComboSkill),
            _ => new(HudInputKind.Attack),
        };
        var confirmed = player.Match(input);
        if (confirmed is null)
            throw new InvalidDataException($"Demo could not confirm {next.Id}.");
        Console.WriteLine($"Practice: confirmed {confirmed.Name} (slot {slot}).");
    }
    Console.WriteLine($"Practice: finished={player.Snapshot().IsFinished}.");
}

internal sealed class DemoClock : TimeProvider
{
    private long timeMs;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => timeMs;
    public void Advance(long milliseconds) => timeMs += milliseconds;
}
