using Aspose.Pdf;
using Aspose.Pdf.Forms;
using Aspose.Pdf.Operators;
using Aspose.Pdf.Text;

namespace Swash.Tests;

public sealed class PdfSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "swash-tests-" + Guid.NewGuid().ToString("N"));

    public PdfSessionTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void PngRoundTripKeepsAMarkedPixel()
    {
        var source = new byte[4 * 4 * 4];
        source[0] = 10;
        source[1] = 20;
        source[2] = 30;
        source[3] = 255;
        var png = PngCodec.Encode(4, 4, source);
        var (width, height, pixels) = PngCodec.Decode(png);
        Assert.Equal(4, width);
        Assert.Equal(4, height);
        Assert.Equal(10, pixels[0]);
        Assert.Equal(20, pixels[1]);
        Assert.Equal(255, pixels[3]);
    }

    [Fact]
    public void VisualCornersMatchPageRotation()
    {
        var media = new PdfRect(10, 20, 200, 400);

        var topLeft = PdfCoords.VisualToPdf(media, 0, 0, 0, 200, 400);
        Assert.Equal(10, topLeft.X, 3);
        Assert.Equal(420, topLeft.Y, 3);

        var rotated = PdfCoords.VisualToPdf(media, 90, 0, 0, 400, 200);
        Assert.Equal(10, rotated.X, 3);
        Assert.Equal(20, rotated.Y, 3);

        var upsideDown = PdfCoords.VisualToPdf(media, 180, 0, 0, 200, 400);
        Assert.Equal(210, upsideDown.X, 3);
        Assert.Equal(20, upsideDown.Y, 3);

        var turned = PdfCoords.VisualToPdf(media, 270, 0, 0, 400, 200);
        Assert.Equal(210, turned.X, 3);
        Assert.Equal(420, turned.Y, 3);

        var back = PdfCoords.PdfToVisual(media, 90, rotated, 400, 200);
        Assert.Equal(0, back.X, 3);
        Assert.Equal(0, back.Y, 3);

        var edge = PdfCoords.VisualToPdf(media, 90, 400, 0, 400, 200);
        var edgeBack = PdfCoords.PdfToVisual(media, 90, edge, 400, 200);
        Assert.Equal(400, edgeBack.X, 3);
        Assert.Equal(0, edgeBack.Y, 3);
    }

    [Fact]
    public void HighlightNoteInkAndSearchRoundTrip()
    {
        var path = NewPdf("Hello Swash");
        using (var session = PdfSession.Open(path))
        {
            session.Highlight(0, new PdfRect(60, 700, 220, 40), MarkupPalette.Yellow);
            session.AddNote(0, new PdfRect(72, 640, 24, 24), "A margin note");
            session.AddInk(0, [[new PdfPoint(80, 400), new PdfPoint(240, 420), new PdfPoint(300, 390)]], MarkupPalette.Black, 2);
            session.Save();

            var hits = session.Search("swash");
            Assert.NotEmpty(hits);
            Assert.Equal(0, hits[0].PageIndex);
            Assert.Contains("Swash", hits[0].Text, StringComparison.OrdinalIgnoreCase);
        }

        using var reopened = new Document(path);
        Assert.Equal(2, reopened.Pages[1].Annotations.Count);
        var note = reopened.Pages[1].Annotations.Cast<Aspose.Pdf.Annotations.Annotation>()
            .First(annotation => (annotation.Contents ?? "").Contains("margin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("margin note", note.Contents, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TextFieldDefaultsToPaletteBlackAndKeepsSizeAndColor()
    {
        var path = NewPdf("Form");
        using (var session = PdfSession.Open(path))
        {
            session.AddTextField(0, new PdfRect(72, 680, 180, 22), MarkupPalette.Black, 12);
            var styled = session.AddTextField(0, new PdfRect(72, 640, 180, 28), MarkupPalette.Red, 18);
            session.SetTextFieldStyle(styled, MarkupPalette.Red, 18);
            session.Save();
        }

        using var reopened = new Document(path);
        var fields = reopened.Form.Fields.OfType<TextBoxField>().ToList();
        Assert.Equal(2, fields.Count);

        var black = fields.Single(field => Math.Abs(field.DefaultAppearance.FontSize - 12) < 0.6);
        var red = fields.Single(field => Math.Abs(field.DefaultAppearance.FontSize - 18) < 0.6);
        AssertNear(black.DefaultAppearance.TextColor, MarkupPalette.Black);
        AssertNear(red.DefaultAppearance.TextColor, MarkupPalette.Red);
        Assert.True(red.DefaultAppearance.TextColor.R > 180, Describe(red.DefaultAppearance.TextColor));
        Assert.True(black.DefaultAppearance.TextColor.R < 40, Describe(black.DefaultAppearance.TextColor));
    }

    [Fact]
    public void SignatureStaysUprightAndReplacesTheEmptyField()
    {
        var path = BlankPdf();
        var png = LShape();
        using (var session = PdfSession.Open(path))
        {
            var name = session.AddSignatureField(0, new PdfRect(100, 500, 80, 80));
            Assert.Contains(session.Fields(0), field => field.Kind == PdfFieldKind.Signature && field.Name == name);
            Assert.True(session.SignField(name, png));
            Assert.DoesNotContain(session.Fields(0), field => field.Kind == PdfFieldKind.Signature);
            session.Save();
        }

        using var check = PdfSession.Open(path);
        Assert.Empty(check.Fields(0).Where(field => field.Kind == PdfFieldKind.Signature));
        var rendered = check.RenderPage(0, 72);
        var (width, height, pixels) = PngCodec.Decode(rendered);
        var bounds = InkBounds(pixels, width, height);
        Assert.True(bounds.Count > 40, $"signature ink count {bounds.Count} in {width}x{height}");

        var boxWidth = bounds.MaxX - bounds.MinX + 1;
        var boxHeight = bounds.MaxY - bounds.MinY + 1;
        var top = Math.Max(8, boxHeight * 35 / 100);
        var side = Math.Max(8, boxWidth * 40 / 100);
        var topLeft = Count(pixels, width, bounds.MinX, bounds.MinY, side, top);
        var topRight = Count(pixels, width, bounds.MaxX - side + 1, bounds.MinY, side, top);
        var bottomRight = Count(
            pixels,
            width,
            bounds.MinX + boxWidth / 2,
            bounds.MinY + boxHeight * 60 / 100,
            boxWidth / 2,
            Math.Max(8, boxHeight * 40 / 100));

        Assert.True(
            topLeft > 10 && topRight * 5 < topLeft && bottomRight > 10,
            $"topLeft={topLeft} topRight={topRight} bottomRight={bottomRight} bounds={bounds.MinX},{bounds.MinY}-{bounds.MaxX},{bounds.MaxY} png={width}x{height}");
    }

    [Fact]
    public void RotateDeleteMoveMergeAndUndo()
    {
        var path = NewPdf("ALPHA", "BETA");
        var extra = NewPdf("GAMMA");
        using var session = PdfSession.Open(path);

        session.RotateClockwise(0);
        Assert.Equal(90, session.RotationDegrees(0));
        session.RotateClockwise(0);
        session.RotateClockwise(0);
        session.RotateClockwise(0);
        Assert.Equal(0, session.RotationDegrees(0));

        Assert.Equal(2, session.PageCount);
        Assert.True(session.DeletePage(1));
        Assert.Equal(1, session.PageCount);
        Assert.False(session.DeletePage(0));
        Assert.Contains("ALPHA", session.PageText(0));

        session.Undo();
        Assert.Equal(2, session.PageCount);
        session.MovePage(0, 1);
        Assert.Contains("BETA", session.PageText(0));
        Assert.Contains("ALPHA", session.PageText(1));

        session.Merge(extra);
        Assert.Equal(3, session.PageCount);
        Assert.Contains("GAMMA", session.PageText(2));

        var before = session.PageCount;
        session.Highlight(0, new PdfRect(60, 700, 160, 40), MarkupPalette.Blue);
        session.Undo();
        Assert.Equal(before, session.PageCount);
        Assert.DoesNotContain("Highlight", DescribeAnnotations(session.ToBytes()));
        session.Redo();
        Assert.Contains("Highlight", DescribeAnnotations(session.ToBytes()));
    }

    [Fact]
    public void HighlightFollowsTheTextInsteadOfTheDrag()
    {
        var path = NewPdf("Hello Swash");
        using var session = PdfSession.Open(path);
        Assert.Empty(session.HighlightRuns(0, new PdfPoint(60, 500), new PdfPoint(300, 750)));
        var marks = session.Highlight(0, new PdfPoint(70, 724), new PdfPoint(220, 724), MarkupPalette.Yellow);
        Assert.True(marks >= 1);
        Assert.Equal(0, session.Highlight(0, new PdfRect(400, 200, 80, 40), MarkupPalette.Yellow));
        session.Save();

        using var reopened = new Document(path);
        var highlights = reopened.Pages[1].Annotations
            .Cast<Aspose.Pdf.Annotations.Annotation>()
            .Where(annotation => annotation.AnnotationType == Aspose.Pdf.Annotations.AnnotationType.Highlight)
            .ToList();
        var mark = Assert.Single(highlights);
        var rect = mark.Rect;
        Assert.NotNull(rect);
        Assert.True(rect.Height < 40, $"highlight height {rect.Height} still looks like the drag block");
        Assert.True(rect.URY > 700, $"highlight top {rect.URY} is not on the text line");
    }

    [Fact]
    public void HighlightSelectsTheDraggedWordsAcrossLines()
    {
        var path = LinesPdf();
        using var session = PdfSession.Open(path);
        var runs = session.HighlightRuns(0, new PdfPoint(210, 724), new PdfPoint(230, 684));
        Assert.Equal(2, runs.Count);
        var upper = runs.OrderByDescending(run => run.Top).First();
        var lower = runs.OrderBy(run => run.Top).First();
        Assert.True(upper.X > 150, $"first line starts at {upper.X}, so the word before the drag was included");
        Assert.True(upper.Right > 320, $"first line ends at {upper.Right}, so the drag stopped short of the last word");
        Assert.True(lower.X < 100, $"second line starts at {lower.X}, so the full line start was dropped");
        Assert.True(lower.Right < 300, $"second line ends at {lower.Right}, so the word after the drag was included");
        Assert.Empty(session.HighlightRuns(0, new PdfPoint(20, 400), new PdfPoint(40, 380)));
    }

    [Fact]
    public void TextFieldCanBeMovedAndResized()
    {
        var path = BlankPdf();
        using var session = PdfSession.Open(path);
        var name = session.AddTextField(0, new PdfRect(72, 700, 180, 22), MarkupPalette.Black, 12);
        session.SetFieldBounds(name, new PdfRect(120, 500, 200, 36));
        var field = Assert.Single(session.Fields(0), item => item.Name == name);
        Assert.Equal(120, field.Bounds.X, 1);
        Assert.Equal(500, field.Bounds.Y, 1);
        Assert.Equal(200, field.Bounds.Width, 1);
        Assert.Equal(36, field.Bounds.Height, 1);

        var png = session.RenderPage(0, 72);
        var (width, height, pixels) = PngCodec.Decode(png);
        var moved = CountBox(pixels, width, height, 120, 500, 200, 36);
        var old = CountBox(pixels, width, height, 72, 700, 180, 22);
        Assert.True(moved > 20, $"moved border pixels {moved}");
        Assert.True(old < 8, $"old border pixels {old}");
    }

    [Fact]
    public void NoteCanBeReadEditedAndDeleted()
    {
        var path = NewPdf("Notes");
        using var session = PdfSession.Open(path);
        var id = session.AddNote(0, new PdfRect(72, 640, 24, 24), "First");
        var notes = session.Notes(0);
        var note = Assert.Single(notes);
        Assert.Equal(id, note.Id);
        Assert.Equal("First", note.Text);

        session.UpdateNote(0, id, "Revised");
        Assert.Equal("Revised", Assert.Single(session.Notes(0)).Text);
        session.Save();

        using var reopened = PdfSession.Open(path);
        Assert.Equal("Revised", Assert.Single(reopened.Notes(0)).Text);
        reopened.DeleteNote(0, id);
        Assert.Empty(reopened.Notes(0));
    }

    [Fact]
    public void InkStaysInPageSpaceWhenEarlierContentScaledTheMatrix()
    {
        var path = ScaledContentPdf();
        using var session = PdfSession.Open(path);
        session.AddInk(
            0,
            [[new PdfPoint(120, 400), new PdfPoint(360, 400)]],
            MarkupPalette.Red,
            4);
        session.AddInk(
            0,
            [[new PdfPoint(120, 460), new PdfPoint(280, 460)]],
            MarkupPalette.Red,
            4);

        var png = session.RenderPage(0, 72);
        var (width, height, pixels) = PngCodec.Decode(png);
        var onLine = RedIn(pixels, width, height, 110, 390, 260, 24);
        var onSecond = RedIn(pixels, width, height, 110, 448, 180, 24);
        var scaledAway = RedIn(pixels, width, height, 20, 680, 80, 30);
        Assert.True(onLine > 20, $"red pixels on the first stroke {onLine}; scaled-away {scaledAway}; page {width}x{height}");
        Assert.True(onSecond > 12, $"second stroke was transformed again: {onSecond}");
        Assert.True(scaledAway < 8, $"ink followed the scaled matrix: {scaledAway}");
    }

    [Fact]
    public void InkStrokeRendersInTheChosenColor()
    {
        var path = BlankPdf();
        using var session = PdfSession.Open(path);
        session.AddInk(
            0,
            [[new PdfPoint(80, 400), new PdfPoint(240, 430), new PdfPoint(300, 390)]],
            MarkupPalette.Red,
            4);
        var png = session.RenderPage(0, 72);
        var (width, height, pixels) = PngCodec.Decode(png);
        var red = CountColor(pixels, width, height, static (r, g, b) => r > 150 && r > g + 40 && r > b + 40);
        Assert.True(red > 40, $"red ink pixels {red} in {width}x{height}");

        session.AddInk(
            0,
            [[new PdfPoint(80, 300), new PdfPoint(220, 320)]],
            MarkupPalette.Blue,
            4);
        png = session.RenderPage(0, 72);
        (width, height, pixels) = PngCodec.Decode(png);
        var blue = CountColor(pixels, width, height, static (r, g, b) => b > 140 && b > r + 40 && b > g + 20);
        Assert.True(blue > 20, $"blue ink pixels {blue}");
    }

    [Fact]
    public void CheckboxSurvivesSave()
    {
        var path = NewPdf("Boxes");
        using (var session = PdfSession.Open(path))
        {
            session.AddCheckbox(0, new PdfRect(72, 700, 18, 18));
            session.Save();
        }

        using var reopened = new Document(path);
        var box = Assert.Single(reopened.Form.Fields.OfType<CheckboxField>());
        Assert.False(box.Checked);
    }

    [Fact]
    public void NewFieldsLeaveVisibleMarks()
    {
        var path = BlankPdf();
        using (var session = PdfSession.Open(path))
        {
            session.AddTextField(0, new PdfRect(72, 700, 180, 22), MarkupPalette.Black, 12);
            session.AddCheckbox(0, new PdfRect(72, 660, 18, 18));
            session.AddSignatureField(0, new PdfRect(72, 560, 160, 48));
            var png = session.RenderPage(0, 72);
            var (width, height, pixels) = PngCodec.Decode(png);
            var text = CountBox(pixels, width, height, 72, 700, 180, 22);
            var check = CountBox(pixels, width, height, 72, 660, 18, 18);
            var sign = CountBox(pixels, width, height, 72, 560, 160, 48);
            var pageInk = InkBounds(pixels, width, height);
            var outside = Outside(pixels, width, 72, height - 608, 160, 48);
            Assert.True(text > 20, $"text={text} check={check} sign={sign} page={pageInk.Count} outside={outside} png={width}x{height}");
            Assert.True(check > 8, $"checkbox pixels {check}");
            Assert.True(sign > 30, $"signature field pixels {sign}");
        }
    }

    [Fact]
    public void FilledTextAndCheckboxSurviveSave()
    {
        var path = NewPdf("Fill");
        using (var session = PdfSession.Open(path))
        {
            var text = session.AddTextField(0, new PdfRect(72, 680, 180, 22), MarkupPalette.Black, 12);
            var box = session.AddCheckbox(0, new PdfRect(72, 640, 18, 18));
            session.SetTextValue(text, "Ada");
            session.ToggleCheckbox(box);
            session.Save();
        }

        using var sessionAgain = PdfSession.Open(path);
        var fields = sessionAgain.Fields(0);
        Assert.Contains(fields, field => field.Kind == PdfFieldKind.Text && field.Value == "Ada");
        Assert.Contains(fields, field => field.Kind == PdfFieldKind.Checkbox && field.Checked);
    }

    private string LinesPdf()
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pdf");
        using var document = new Document();
        var page = document.Pages.Add();
        page.SetPageSize(612, 792);
        page.Paragraphs.Add(new TextFragment("AAAA") { Position = new Position(72, 720) });
        page.Paragraphs.Add(new TextFragment("BBBB") { Position = new Position(200, 720) });
        page.Paragraphs.Add(new TextFragment("CCCC") { Position = new Position(330, 720) });
        page.Paragraphs.Add(new TextFragment("DDDD") { Position = new Position(72, 680) });
        page.Paragraphs.Add(new TextFragment("EEEE") { Position = new Position(200, 680) });
        page.Paragraphs.Add(new TextFragment("FFFF") { Position = new Position(330, 680) });
        document.Save(path);
        return path;
    }

    private string NewPdf(params string[] pageTexts)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pdf");
        using var document = new Document();
        foreach (var text in pageTexts)
        {
            var page = document.Pages.Add();
            page.SetPageSize(612, 792);
            var fragment = new TextFragment(text) { Position = new Position(72, 720) };
            page.Paragraphs.Add(fragment);
        }

        document.Save(path);
        return path;
    }

    private string ScaledContentPdf()
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pdf");
        using var document = new Document();
        var page = document.Pages.Add();
        page.SetPageSize(612, 792);
        var fragment = new TextFragment("Stay") { Position = new Position(72, 720) };
        page.Paragraphs.Add(fragment);
        document.Save(path);
        document.Dispose();

        using var reopened = new Document(path);
        var contents = reopened.Pages[1].Contents;
        contents.Insert(1, new ConcatenateMatrix(new Matrix(0.24, 0, 0, -0.24, 0, 792)));
        reopened.Save(path);
        return path;
    }

    private string BlankPdf()
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".pdf");
        using var document = new Document();
        var page = document.Pages.Add();
        page.SetPageSize(612, 792);
        document.Save(path);
        return path;
    }

    private static byte[] LShape()
    {
        const int size = 80;
        var pixels = new byte[size * size * 4];
        void Ink(int x, int y)
        {
            var index = (y * size + x) * 4;
            pixels[index] = 10;
            pixels[index + 1] = 10;
            pixels[index + 2] = 12;
            pixels[index + 3] = 255;
        }

        for (var y = 4; y <= 48; y++)
            for (var x = 6; x <= 16; x++)
                Ink(x, y);
        for (var y = 60; y <= 74; y++)
            for (var x = 6; x <= 72; x++)
                Ink(x, y);
        return PngCodec.Encode(size, size, pixels);
    }

    private static void AssertNear(System.Drawing.Color actual, Rgb expected)
    {
        Assert.InRange(actual.R / 255d, expected.R - 0.06, expected.R + 0.06);
        Assert.InRange(actual.G / 255d, expected.G - 0.06, expected.G + 0.06);
        Assert.InRange(actual.B / 255d, expected.B - 0.06, expected.B + 0.06);
    }

    private static string Describe(System.Drawing.Color color) => $"{color.R},{color.G},{color.B}";

    private static string DescribeAnnotations(byte[] pdf)
    {
        using var document = new Document(new MemoryStream(pdf));
        return string.Join(
            ",",
            document.Pages[1].Annotations.Cast<Aspose.Pdf.Annotations.Annotation>().Select(annotation => annotation.AnnotationType.ToString()));
    }

    private readonly record struct Bounds(int MinX, int MinY, int MaxX, int MaxY, int Count);

    private static Bounds InkBounds(byte[] rgba, int width, int height)
    {
        var minX = width;
        var minY = height;
        var maxX = 0;
        var maxY = 0;
        var count = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!IsInk(rgba, width, x, y))
                    continue;
                count++;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return new Bounds(minX, minY, maxX, maxY, count);
    }

    private static int RedIn(byte[] rgba, int width, int height, int x, int pdfY, int boxWidth, int boxHeight)
    {
        var top = height - (pdfY + boxHeight);
        var total = 0;
        for (var row = top; row < top + boxHeight; row++)
        {
            for (var column = x; column < x + boxWidth; column++)
            {
                if (column < 0 || row < 0 || column >= width || row >= height)
                    continue;
                var index = (row * width + column) * 4;
                var red = rgba[index];
                var green = rgba[index + 1];
                var blue = rgba[index + 2];
                if (rgba[index + 3] > 200 && red > 150 && red > green + 40 && red > blue + 40)
                    total++;
            }
        }

        return total;
    }

    private static int CountColor(byte[] rgba, int width, int height, Func<byte, byte, byte, bool> match)
    {
        var total = 0;
        for (var i = 0; i < width * height; i++)
        {
            if (rgba[i * 4 + 3] > 200 && match(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]))
                total++;
        }

        return total;
    }

    private static int Count(byte[] rgba, int width, int x, int y, int boxWidth, int boxHeight)
    {
        var total = 0;
        for (var row = y; row < y + boxHeight; row++)
            for (var column = x; column < x + boxWidth; column++)
                if (IsInk(rgba, width, column, row))
                    total++;
        return total;
    }

    private static string Outside(byte[] rgba, int width, int skipX, int skipY, int skipW, int skipH)
    {
        var height = rgba.Length / 4 / width;
        var minX = width;
        var minY = height;
        var maxX = 0;
        var maxY = 0;
        var count = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (x >= skipX && x < skipX + skipW && y >= skipY && y < skipY + skipH)
                    continue;
                if (!IsInk(rgba, width, x, y))
                    continue;
                count++;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }

        return count + " @" + minX + "," + minY + "-" + maxX + "," + maxY;
    }

    private static int CountBox(byte[] rgba, int width, int height, double x, double y, double boxWidth, double boxHeight)
    {
        var top = (int)Math.Round(height - (y + boxHeight));
        return Count(rgba, width, (int)Math.Round(x), top, (int)Math.Round(boxWidth), (int)Math.Round(boxHeight));
    }

    private static bool IsInk(byte[] rgba, int width, int x, int y)
    {
        if (x < 0 || y < 0)
            return false;
        var height = rgba.Length / 4 / width;
        if (x >= width || y >= height)
            return false;
        var index = (y * width + x) * 4;
        var red = rgba[index];
        var green = rgba[index + 1];
        var blue = rgba[index + 2];
        var alpha = rgba[index + 3];
        return alpha > 200 && red + green + blue < 680;
    }
}
