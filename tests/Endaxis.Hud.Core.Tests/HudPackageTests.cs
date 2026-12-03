using System.IO.Compression;
using System.Text;

namespace Endaxis.Hud.Core.Tests;

public sealed class HudPackageTests
{
    internal const string Plan = """
        {"kind":"EndaxisHudPlan","schemaVersion":1,"name":"练习","startMs":-1000,"endMs":5000,
         "tracks":[{"id":"first","slot":1,"name":"一号","avatar":"assets/a.webp"},
                   {"id":"second","slot":2,"name":"二号","avatar":"assets/missing.png"}],
         "actions":[{"id":"b","trackId":"second","type":"comboSkill","name":"连携","startMs":0,"endMs":150},
                    {"id":"a","trackId":"first","type":"battleSkill","name":"战技","startMs":-500,"endMs":0},
                    {"id":"c","trackId":"first","type":"comboSkill","name":"连携","startMs":0,"endMs":200},
                    {"id":"d","trackId":"first","type":"basicAttack","name":"普攻","startMs":1000,"endMs":1500},
                    {"id":"e","trackId":"first","type":"dodge","name":"闪避","startMs":2000,"endMs":2200}],
         "resources":{"skillPoints":{"max":300,"points":[{"timeMs":-1000,"value":90},{"timeMs":0,"value":100}]},
                      "ultimateEnergy":[{"trackId":"second","max":100,"points":[{"timeMs":0,"value":20}]}],
                      "comboWindows":[{"trackId":"second","startMs":0,"endMs":1100}]}}
        """;

    [Fact]
    public void ReadsPlanWithStableOrderOptionalImagesAndResources()
    {
        using var zip = Zip(Plan, ("assets/a.webp", [1, 2]));
        var package = HudPackage.Read(zip);

        Assert.Equal("练习", package.Plan.Name);
        Assert.Equal(-1000, package.Plan.StartMs);
        Assert.Equal(new[] { "a", "b", "c", "d", "e" }, package.Plan.Actions.Select(a => a.Id));
        Assert.Equal(new byte[] { 1, 2 }, package.FindAsset(package.Plan.Tracks[0].Avatar)!.Value.ToArray());
        Assert.Null(package.FindAsset(package.Plan.Tracks[1].Avatar));
        Assert.Equal(300, package.Plan.Resources!.SkillPoints!.Max);
        Assert.Equal(100, package.Plan.Resources.SkillPoints.Points[1].Value);
        Assert.Equal("second", Assert.Single(package.Plan.Resources.UltimateEnergy!).TrackId);
        Assert.Equal(1100, Assert.Single(package.Plan.Resources.ComboWindows!).EndMs);
        Assert.Equal("dodge", package.Plan.Actions[^1].Type);
        Assert.Null(package.Plan.Actions[0].SpCost);
        Assert.Null(package.Plan.Actions[0].ActionLabel);
        Assert.Null(package.Plan.Actions[0].Element);
        Assert.Null(package.Plan.Actions[0].StatusEffects);
        Assert.Null(package.Plan.Resources.EnemyBuffs);
    }

    [Fact]
    public void ReadsOptionalLegacyCueDataInVersionOnePackages()
    {
        const string manifest = """
            {"kind":"EndaxisHudPlan","schemaVersion":1,"name":"排轴","startMs":-500,"endMs":1000,
             "tracks":[{"id":"first","slot":1,"name":"一号"}],
             "actions":[{"id":"cast","trackId":"first","type":"battleSkill","name":"战技","startMs":0,"endMs":100,
                         "spCost":35.5,"actionLabel":"战技","element":"cryo",
                         "statusEffects":[{"result":"冻结","from":"灼热附着","icon":"assets/a.webp","fromIcon":"assets/missing.png"}]}],
             "resources":{"enemyBuffs":[{"id":"frozen:4","buffId":"frozen","name":"冻结","startMs":100,"endMs":750,
                                        "layers":2,"displayCount":2,"icon":"assets/a.webp","maxStackCount":1,
                                        "startSequence":4,"endReason":"stackChanged"}]}}
            """;

        using var zip = Zip(manifest, ("assets/a.webp", [1, 2]));
        var package = HudPackage.Read(zip);
        var action = Assert.Single(package.Plan.Actions);
        Assert.Equal(35.5, action.SpCost);
        Assert.Equal("战技", action.ActionLabel);
        Assert.Equal("cryo", action.Element);
        var effect = Assert.Single(action.StatusEffects!);
        Assert.Equal(new HudActionEffect("冻结", "灼热附着", "assets/a.webp", "assets/missing.png"), effect);
        Assert.Equal(new byte[] { 1, 2 }, package.FindAsset(effect.Icon)!.Value.ToArray());
        Assert.Null(package.FindAsset(effect.FromIcon));
        Assert.Equal(
            new HudEnemyBuff("frozen:4", "frozen", "冻结", 100, 750, 2, 2, "assets/a.webp", 1, 4, "stackChanged"),
            Assert.Single(package.Plan.Resources!.EnemyBuffs!));
    }

    [Theory]
    [InlineData("\"spCost\":-1,")]
    [InlineData("\"statusEffects\":[{\"result\":\"冻结\",\"icon\":\"assets/../unsafe.png\"}],")]
    public void RejectsInvalidOptionalActionData(string fields)
    {
        using var zip = Zip(Plan.Replace("\"id\":\"a\",", fields + "\"id\":\"a\",", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(zip));
    }

    [Theory]
    [InlineData("\"schemaVersion\":1", "\"schemaVersion\":2")]
    [InlineData("\"kind\":\"EndaxisHudPlan\"", "\"kind\":\"EndaxisProject\"")]
    [InlineData("\"slot\":2", "\"slot\":1")]
    [InlineData("\"trackId\":\"first\"", "\"trackId\":\"unknown\"")]
    [InlineData("\"startMs\":-500", "\"startMs\":-1500")]
    [InlineData("\"timeMs\":0,\"value\":100", "\"timeMs\":-9999,\"value\":100")]
    public void RejectsInvalidManifests(string original, string replacement)
    {
        using var zip = Zip(Plan.Replace(original, replacement, StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(zip));
    }

    [Theory]
    [InlineData("assets/../outside.png")]
    [InlineData("payload.exe")]
    public void RejectsArchiveEntriesOutsideTheAssetContract(string name)
    {
        using var zip = Zip(Plan, (name, [1]));
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(zip));
    }

    [Fact]
    public void RejectsCaseInsensitiveDuplicates()
    {
        using var zip = Zip(Plan, ("assets/a.webp", [1]), ("assets/A.webp", [2]));
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(zip));
    }

    [Fact]
    public void RejectsOversizedAssetBeforeDecompressing()
    {
        using var zip = Zip(Plan, ("assets/a.webp", new byte[4 * 1024 * 1024 + 1]));
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(zip));
    }

    [Fact]
    public void RejectsMalformedZip()
    {
        using var invalid = new MemoryStream([0, 1, 2]);
        Assert.Throws<InvalidDataException>(() => HudPackage.Read(invalid));
    }

    internal static MemoryStream Zip(string plan, params (string Name, byte[] Bytes)[] assets)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var manifest = archive.CreateEntry("plan.json").Open())
                manifest.Write(Encoding.UTF8.GetBytes(plan));
            foreach (var (name, bytes) in assets)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
