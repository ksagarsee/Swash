using Swash;

namespace Swash.App;

/// <summary>Turns pad strokes into a transparent PNG. The bitmap origin is the top-left of the pad.</summary>
public static class SignatureRaster
{
    /// <summary>Renders strokes as round stamps. Coordinates are pad pixels.</summary>
    public static byte[] Draw(IReadOnlyList<IReadOnlyList<Avalonia.Point>> strokes, int width, int height, double radius)
    {
        var pixels = new byte[width * height * 4];
        foreach (var stroke in strokes)
        {
            if (stroke.Count == 0)
                continue;
            if (stroke.Count == 1)
            {
                Stamp(pixels, width, height, stroke[0].X, stroke[0].Y, radius);
                continue;
            }

            for (var i = 1; i < stroke.Count; i++)
            {
                var start = stroke[i - 1];
                var end = stroke[i];
                var minX = (int)Math.Max(0, Math.Floor(Math.Min(start.X, end.X) - radius));
                var maxX = (int)Math.Min(width - 1, Math.Ceiling(Math.Max(start.X, end.X) + radius));
                var minY = (int)Math.Max(0, Math.Floor(Math.Min(start.Y, end.Y) - radius));
                var maxY = (int)Math.Min(height - 1, Math.Ceiling(Math.Max(start.Y, end.Y) + radius));
                for (var y = minY; y <= maxY; y++)
                {
                    for (var x = minX; x <= maxX; x++)
                    {
                        if (Distance(x, y, start.X, start.Y, end.X, end.Y) > radius)
                            continue;
                        var index = (y * width + x) * 4;
                        pixels[index] = 16;
                        pixels[index + 1] = 16;
                        pixels[index + 2] = 18;
                        pixels[index + 3] = 255;
                    }
                }
            }
        }

        return PngCodec.Encode(width, height, pixels);
    }

    private static void Stamp(byte[] pixels, int width, int height, double cx, double cy, double radius)
    {
        var minX = (int)Math.Max(0, Math.Floor(cx - radius));
        var maxX = (int)Math.Min(width - 1, Math.Ceiling(cx + radius));
        var minY = (int)Math.Max(0, Math.Floor(cy - radius));
        var maxY = (int)Math.Min(height - 1, Math.Ceiling(cy + radius));
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                if (Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) > radius)
                    continue;
                var index = (y * width + x) * 4;
                pixels[index] = 16;
                pixels[index + 1] = 16;
                pixels[index + 2] = 18;
                pixels[index + 3] = 255;
            }
        }
    }

    private static double Distance(double x, double y, double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var length = dx * dx + dy * dy;
        if (length < 0.01)
            return Math.Sqrt((x - x1) * (x - x1) + (y - y1) * (y - y1));
        var t = Math.Clamp(((x - x1) * dx + (y - y1) * dy) / length, 0, 1);
        var px = x - (x1 + t * dx);
        var py = y - (y1 + t * dy);
        return Math.Sqrt(px * px + py * py);
    }
}
