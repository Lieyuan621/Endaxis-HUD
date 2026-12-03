using Avalonia;
using Avalonia.Platform;
using Endaxis.Hud.Core;
using Xunit;

namespace Endaxis.Hud.Desktop.Tests;

public sealed class CountdownReferenceStoreTests
{
    [Fact]
    public void PersistsOnlyTheSmallTemplateAndCanClearIt()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        var store = new CountdownReferenceStore(path);
        var frame = new CountdownSelection("Monitor 2", new PixelRect(-1920, 0, 1920, 1080),
            1.25, ScreenOrientation.Landscape, new PixelRect(34, 50, 32, 52), Pattern());
        var template = Assert.IsType<CountdownTemplate>(CountdownTemplate.TryCreate(frame.Bgra));
        var reference = CountdownReference.Create(frame, template);
        try
        {
            Assert.Null(store.Load());
            store.Save(reference);
            var saved = Assert.IsType<ValueTuple<CountdownReference, CountdownTemplate>>(store.Load());
            Assert.Equal(reference, saved.Item1 with { Gray = reference.Gray });
            Assert.Equal(template.Gray.ToArray(), saved.Item2.Gray.ToArray());
            Assert.InRange(new FileInfo(path).Length, 2048, 4096);
            Assert.Equal(1, saved.Item2.Score(frame.Bgra), 6);
            store.Clear();
            Assert.Null(store.Load());
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static byte[] Pattern()
    {
        var pattern = new byte[CountdownTemplate.Width * CountdownTemplate.Height * 4];
        for (var y = 0; y < CountdownTemplate.Height; y++)
        {
            for (var x = 0; x < CountdownTemplate.Width; x++)
            {
                var offset = (y * CountdownTemplate.Width + x) * 4;
                var value = x % 12 < 4 && y % 8 < 5 ? (byte)215 : (byte)15;
                pattern[offset] = pattern[offset + 1] = pattern[offset + 2] = value;
                pattern[offset + 3] = 255;
            }
        }
        return pattern;
    }
}
