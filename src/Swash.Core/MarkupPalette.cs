namespace Swash;

/// <summary>sRGB markup colors shared with the Mac app. Components are 0–1.</summary>
public readonly record struct Rgb(double R, double G, double B)
{
    /// <summary>Red, green, and blue, each clamped to 0–1.</summary>
    public double[] Components => [Clamp(R), Clamp(G), Clamp(B)];

    /// <summary>The same color as an Aspose PDF color.</summary>
    public Aspose.Pdf.Color ToPdfColor() =>
        Aspose.Pdf.Color.FromRgb(Clamp(R), Clamp(G), Clamp(B));

    /// <summary>Builds a color from 0–255 channels.</summary>
    public static Rgb FromBytes(byte r, byte g, byte b) =>
        new(r / 255d, g / 255d, b / 255d);

    private static double Clamp(double value) => Math.Clamp(value, 0, 1);
}

/// <summary>One entry in the ink and highlight color row.</summary>
public readonly record struct Swatch(string Id, string Name, Rgb Color);

/// <summary>
/// Colors, ink widths, and font sizes shared with the Mac app.
/// Black is the near-black field default, not pure black.
/// </summary>
public static class MarkupPalette
{
    /// <summary>Near-black used for text and the default ink.</summary>
    public static readonly Rgb Black = new(0.07, 0.07, 0.08);

    /// <summary>Red ink and highlight.</summary>
    public static readonly Rgb Red = new(0.86, 0.15, 0.15);

    /// <summary>Orange ink and highlight.</summary>
    public static readonly Rgb Orange = new(0.95, 0.45, 0.08);

    /// <summary>Yellow ink, highlight, and note color.</summary>
    public static readonly Rgb Yellow = new(0.96, 0.72, 0.08);

    /// <summary>Green ink and highlight.</summary>
    public static readonly Rgb Green = new(0.12, 0.58, 0.26);

    /// <summary>Blue ink, highlight, and the signature-field box.</summary>
    public static readonly Rgb Blue = new(0.13, 0.39, 0.89);

    /// <summary>Purple ink and highlight.</summary>
    public static readonly Rgb Purple = new(0.50, 0.24, 0.80);

    /// <summary>Pink ink and highlight.</summary>
    public static readonly Rgb Pink = new(0.90, 0.28, 0.55);

    /// <summary>The color row, in display order.</summary>
    public static readonly IReadOnlyList<Swatch> Swatches =
    [
        new("black", "Black", Black),
        new("red", "Red", Red),
        new("orange", "Orange", Orange),
        new("yellow", "Yellow", Yellow),
        new("green", "Green", Green),
        new("blue", "Blue", Blue),
        new("purple", "Purple", Purple),
        new("pink", "Pink", Pink),
    ];

    /// <summary>Ink widths in points: 1, 2, 4, and 8.</summary>
    public static readonly IReadOnlyList<double> Widths = [1, 2, 4, 8];

    /// <summary>Field font sizes in points.</summary>
    public static readonly IReadOnlyList<double> FontSizes = [10, 12, 14, 18, 24, 32];

    /// <summary>Default ink width, 2 pt.</summary>
    public const double DefaultWidth = 2;

    /// <summary>Default field size, 12 pt.</summary>
    public const double DefaultFontSize = 12;

    /// <summary>Highlight annotation opacity.</summary>
    public const double HighlightOpacity = 0.45;

    /// <summary>Looks up a swatch by id. Throws if the id is not in <see cref="Swatches"/>.</summary>
    public static Swatch ById(string id) =>
        Swatches.First(swatch => swatch.Id == id);
}
