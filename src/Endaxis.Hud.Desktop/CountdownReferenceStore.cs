using System.Text.Json;
using Avalonia;
using Avalonia.Platform;
using Endaxis.Hud.Core;

namespace Endaxis.Hud.Desktop;

internal sealed record CountdownReference(
    int Version, string DisplayName, CountdownPixelRectangle Display, double Scaling,
    ScreenOrientation Orientation, CountdownPixelRectangle Region, byte[] Gray)
{
    internal static CountdownReference Create(CountdownSelection selection, CountdownTemplate template) => new(
        1, selection.DisplayName, CountdownPixelRectangle.From(selection.DisplayBounds), selection.Scaling,
        selection.Orientation, CountdownPixelRectangle.From(selection.Region), template.Gray.ToArray());

    internal CountdownTemplate? ReadTemplate()
    {
        if (Version != 1 || DisplayName is null || Display is null || Region is null ||
            !double.IsFinite(Scaling) || Scaling <= 0 || Region.X < 0 || Region.Y < 0 ||
            Region.Width < 16 || Region.Height < 8 ||
            Region.X + (long)Region.Width > Display.Width || Region.Y + (long)Region.Height > Display.Height)
            return null;
        return CountdownTemplate.TryFromGray(Gray);
    }

    internal PixelRect? ResolveRegion(IEnumerable<Screen> screens)
    {
        Screen? match = null;
        var ambiguous = false;
        foreach (var screen in screens)
        {
            if ((screen.DisplayName ?? string.Empty) != DisplayName ||
                screen.Bounds.Width != Display.Width || screen.Bounds.Height != Display.Height ||
                Math.Abs(screen.Scaling - Scaling) > 0.001 || screen.CurrentOrientation != Orientation)
                continue;
            if (screen.Bounds.X == Display.X && screen.Bounds.Y == Display.Y)
                return Region.At(screen.Bounds.Position);
            ambiguous |= match is not null;
            match = screen;
        }
        return match is not null && !ambiguous && DisplayName.Length != 0
            ? Region.At(match.Bounds.Position)
            : null;
    }
}

internal sealed record CountdownPixelRectangle(int X, int Y, int Width, int Height)
{
    internal static CountdownPixelRectangle From(PixelRect bounds) =>
        new(bounds.X, bounds.Y, bounds.Width, bounds.Height);

    internal PixelRect At(PixelPoint origin) => new(origin.X + X, origin.Y + Y, Width, Height);
}

internal sealed class CountdownReferenceStore(string path)
{
    private readonly string filePath = Path.GetFullPath(path);

    internal (CountdownReference Reference, CountdownTemplate Template)? Load()
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            if (stream.Length > 16 * 1024)
                return null;
            var reference = JsonSerializer.Deserialize(stream, HudDesktopJsonContext.Default.CountdownReference);
            return reference?.ReadTemplate() is { } template ? (reference, template) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(CountdownReference reference)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporaryPath))
                JsonSerializer.Serialize(stream, reference, HudDesktopJsonContext.Default.CountdownReference);
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Preserve the original write error if cleaning up the temporary file also fails.
            }
        }
    }

    internal void Clear() => File.Delete(filePath);
}
