namespace Swash;

/// <summary>A point in PDF user space. Origin is the bottom-left of the page.</summary>
public readonly record struct PdfPoint(double X, double Y);

/// <summary>An axis-aligned rectangle in PDF user space.</summary>
public readonly record struct PdfRect(double X, double Y, double Width, double Height)
{
    /// <summary>The right edge, X plus width.</summary>
    public double Right => X + Width;

    /// <summary>The top edge in PDF user space, which is the larger Y.</summary>
    public double Top => Y + Height;

    /// <summary>The same box as an Aspose rectangle.</summary>
    public Aspose.Pdf.Rectangle ToAspose() => new(X, Y, Right, Top);

    /// <summary>Reads an Aspose rectangle as a <see cref="PdfRect"/>.</summary>
    public static PdfRect From(Aspose.Pdf.Rectangle rect) =>
        new(rect.LLX, rect.LLY, rect.Width, rect.Height);

    /// <summary>True when the point lies inside the box, edges included.</summary>
    public bool Contains(PdfPoint point) =>
        point.X >= X && point.X <= Right && point.Y >= Y && point.Y <= Top;

    /// <summary>True when the boxes overlap. Touching edges do not count.</summary>
    public bool Intersects(PdfRect other) =>
        X < other.Right && Right > other.X && Y < other.Top && Top > other.Y;

    /// <summary>Grows the box by <paramref name="pad"/> on every side.</summary>
    public PdfRect Inflated(double pad) =>
        new(X - pad, Y - pad, Width + pad * 2, Height + pad * 2);

    /// <summary>Eight quad values: lower-left, lower-right, upper-left, upper-right.</summary>
    public double[] Quads() =>
    [
        X, Y,
        Right, Y,
        X, Top,
        Right, Top,
    ];

    /// <summary>
    /// The largest rectangle of the bitmap's aspect ratio that fits inside
    /// <paramref name="bounds"/>, centered. Used so a signature is not stretched.
    /// </summary>
    public static PdfRect AspectFit(PdfRect bounds, int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            return bounds;

        var scale = Math.Min(bounds.Width / pixelWidth, bounds.Height / pixelHeight);
        var width = pixelWidth * scale;
        var height = pixelHeight * scale;
        return new PdfRect(
            bounds.X + (bounds.Width - width) / 2,
            bounds.Y + (bounds.Height - height) / 2,
            width,
            height);
    }
}

/// <summary>One search match. <see cref="PageIndex"/> is 0-based.</summary>
public readonly record struct SearchHit(int PageIndex, string Text, PdfRect Bounds);

/// <summary>A sticky note. <see cref="Id"/> is the annotation name, or a legacy id when the file has none.</summary>
public readonly record struct PdfNote(string Id, PdfRect Bounds, string Text);

/// <summary>The field kinds Swash creates and can edit.</summary>
public enum PdfFieldKind
{
    /// <summary>A single-line text field.</summary>
    Text,

    /// <summary>A checkbox.</summary>
    Checkbox,

    /// <summary>A signature field.</summary>
    Signature,
}

/// <summary>A form field on one page. Bounds are PDF user space.</summary>
public readonly record struct PdfFieldInfo(
    string Name,
    PdfFieldKind Kind,
    PdfRect Bounds,
    Rgb TextColor,
    double FontSize,
    string Value,
    bool Checked);

/// <summary>
/// Maps a rendered page back to PDF user space.
/// Rotation is clockwise degrees: 0, 90, 180, or 270.
/// Visual coordinates start at the top-left of the rendered page.
/// </summary>
public static class PdfCoords
{
    /// <summary>Width and height of the page as displayed, swapping axes at 90 and 270.</summary>
    public static (double Width, double Height) VisualSize(PdfRect media, int rotation) =>
        Normalize(rotation) is 90 or 270
            ? (media.Height, media.Width)
            : (media.Width, media.Height);

    /// <summary>
    /// Converts a point on the rendered page to PDF user space.
    /// Visual origin is the top-left. Units are the rendered page's own width and height.
    /// </summary>
    public static PdfPoint VisualToPdf(
        PdfRect media,
        int rotation,
        double visualX,
        double visualY,
        double visualWidth,
        double visualHeight)
    {
        var u = visualWidth <= 0 ? 0 : visualX / visualWidth;
        var v = visualHeight <= 0 ? 0 : visualY / visualHeight;
        return Normalize(rotation) switch
        {
            90 => new PdfPoint(media.X + v * media.Width, media.Y + u * media.Height),
            180 => new PdfPoint(media.X + (1 - u) * media.Width, media.Y + v * media.Height),
            270 => new PdfPoint(media.X + (1 - v) * media.Width, media.Y + (1 - u) * media.Height),
            _ => new PdfPoint(media.X + u * media.Width, media.Y + (1 - v) * media.Height),
        };
    }

    /// <summary>Converts a PDF user-space point to the rendered page. Visual origin is the top-left.</summary>
    public static PdfPoint PdfToVisual(
        PdfRect media,
        int rotation,
        PdfPoint pdf,
        double visualWidth,
        double visualHeight)
    {
        var u = media.Width <= 0 ? 0 : (pdf.X - media.X) / media.Width;
        var v = media.Height <= 0 ? 0 : (pdf.Y - media.Y) / media.Height;
        var (nx, ny) = Normalize(rotation) switch
        {
            90 => (v, u),
            180 => (1 - u, v),
            270 => (1 - v, 1 - u),
            _ => (u, 1 - v),
        };
        return new PdfPoint(nx * visualWidth, ny * visualHeight);
    }

    /// <summary>
    /// Converts an axis-aligned rectangle on the rendered page into PDF user space.
    /// Rotation can swap the corners, so the result is the bounding box of both.
    /// </summary>
    public static PdfRect VisualRectToPdf(
        PdfRect media,
        int rotation,
        double visualX,
        double visualY,
        double visualWidth,
        double visualHeight,
        double pagePixelWidth,
        double pagePixelHeight)
    {
        var a = VisualToPdf(media, rotation, visualX, visualY, pagePixelWidth, pagePixelHeight);
        var b = VisualToPdf(
            media,
            rotation,
            visualX + visualWidth,
            visualY + visualHeight,
            pagePixelWidth,
            pagePixelHeight);
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new PdfRect(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    }

    /// <summary>Folds a rotation into 0–359. Negative angles wrap the other way.</summary>
    public static int Normalize(int rotation)
    {
        var turns = rotation % 360;
        if (turns < 0)
            turns += 360;
        return turns;
    }
}
