using Aspose.Pdf;
using Aspose.Pdf.Annotations;
using Aspose.Pdf.Devices;
using Aspose.Pdf.Forms;
using Aspose.Pdf.Text;
using Aspose.Pdf.Operators;

namespace Swash;

/// <summary>
/// One open PDF. Page indexes are 0-based. Edits are undone by restoring a byte snapshot,
/// because page objects are not safe undo targets.
/// </summary>
public sealed class PdfSession : IDisposable
{
    /// <summary>Name and subject stamped on the dashed "Sign" box and its label.</summary>
    public const string SignatureMark = "SwashSignature";

    private const int MaxUndo = 30;

    private Document _document;
    private MemoryStream? _hold;
    private readonly List<byte[]> _undo = [];
    private readonly List<byte[]> _redo = [];
    private List<PdfRect>? _glyphs;
    private int _glyphPage = -1;

    private PdfSession(Document document, string? path, MemoryStream? hold)
    {
        _document = document;
        _hold = hold;
        Path = path;
    }

    /// <summary>Full path of the open file, or null for a document that has never been saved.</summary>
    public string? Path { get; private set; }

    /// <summary>File name shown in the window. Untitled.pdf when <see cref="Path"/> is empty.</summary>
    public string FileName =>
        string.IsNullOrEmpty(Path) ? "Untitled.pdf" : System.IO.Path.GetFileName(Path);

    /// <summary>True after an edit or an undo until the file is saved.</summary>
    public bool IsDirty { get; private set; }

    /// <summary>Number of pages in the open document.</summary>
    public int PageCount => _document.Pages.Count;

    /// <summary>True when an edit can be undone.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>True when an undone edit can be redone.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Opens a PDF from disk and remembers its full path.</summary>
    public static PdfSession Open(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        return new PdfSession(new Document(full), full, null);
    }

    /// <summary>Closes the document and releases the bytes held for reload.</summary>
    public void Dispose()
    {
        _document.Dispose();
        _hold?.Dispose();
    }

    /// <summary>Renders one page to PNG bytes. <paramref name="dpi"/> is clamped to 36–288.</summary>
    public byte[] RenderPage(int pageIndex, int dpi)
    {
        dpi = Math.Clamp(dpi, 36, 288);
        var device = new PngDevice(new Resolution(dpi));
        using var stream = new MemoryStream();
        device.Process(PageAt(pageIndex), stream);
        return stream.ToArray();
    }

    /// <summary>Page box in PDF user space, before the viewer applies rotation.</summary>
    public PdfRect MediaBox(int pageIndex)
    {
        var page = PageAt(pageIndex);
        var rect = page.MediaBox ?? page.Rect;
        return PdfRect.From(rect);
    }

    /// <summary>Clockwise page rotation: 0, 90, 180, or 270.</summary>
    public int RotationDegrees(int pageIndex) =>
        PageAt(pageIndex).Rotate switch
        {
            Rotation.on90 => 90,
            Rotation.on180 => 180,
            Rotation.on270 => 270,
            _ => 0,
        };

    /// <summary>Extracted text of one page, in the order the PDF stores it.</summary>
    public string PageText(int pageIndex) => PageAt(pageIndex).GetText() ?? "";

    /// <summary>
    /// Highlights the text from <paramref name="start"/> to <paramref name="end"/> in reading
    /// order. Returns how many highlight marks were added. A drag that misses the text does
    /// not create a mark or an undo step.
    /// </summary>
    public int Highlight(int pageIndex, PdfPoint start, PdfPoint end, Rgb color)
    {
        var runs = HighlightRuns(pageIndex, start, end);
        if (runs.Count == 0)
            return 0;

        Mutate(() =>
        {
            var page = PageAt(pageIndex);
            foreach (var run in runs)
            {
                var annotation = page.Annotations.AddHighlightAnnotation(
                    run.ToAspose(),
                    run.Quads(),
                    color.Components);
                annotation.Color = color.ToPdfColor();
                annotation.Opacity = MarkupPalette.HighlightOpacity;
            }
        });
        return runs.Count;
    }

    /// <summary>Highlights the text inside a rectangle by treating its corners as a drag.</summary>
    public int Highlight(int pageIndex, PdfRect rect, Rgb color) =>
        Highlight(pageIndex, new PdfPoint(rect.X, rect.Y), new PdfPoint(rect.Right, rect.Top), color);

    /// <summary>The highlight marks a drag from <paramref name="start"/> to <paramref name="end"/> would paint.</summary>
    public IReadOnlyList<PdfRect> HighlightRuns(int pageIndex, PdfPoint start, PdfPoint end)
    {
        var glyphs = Glyphs(pageIndex);
        if (glyphs.Count == 0)
            return [];

        var lines = GroupLines(glyphs);
        var from = Caret(glyphs, lines, start);
        var to = Caret(glyphs, lines, end);
        if (from == null || to == null)
            return [];

        var first = Math.Min(from.Value, to.Value);
        var last = Math.Max(from.Value, to.Value);
        return Runs(glyphs, first, last);
    }

    /// <summary>Adds a sticky note and returns its id. Blank text adds nothing.</summary>
    public string AddNote(int pageIndex, PdfRect rect, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var id = NextName("Note");
        Mutate(() =>
        {
            var annotation = PageAt(pageIndex).Annotations.AddTextAnnotation(
                rect.ToAspose(),
                text.Trim(),
                "Note",
                false);
            annotation.Color = MarkupPalette.Yellow.ToPdfColor();
            annotation.Name = id;
        });
        return id;
    }

    /// <summary>Sticky notes on the page. A note with no name gets a stable legacy id.</summary>
    public IReadOnlyList<PdfNote> Notes(int pageIndex)
    {
        var notes = new List<PdfNote>();
        var index = 0;
        foreach (Annotation annotation in PageAt(pageIndex).Annotations)
        {
            if (annotation is not TextAnnotation note)
                continue;

            var id = string.IsNullOrEmpty(note.Name) ? $"legacy-note-{pageIndex}-{index}" : note.Name;
            var bounds = note.Rect == null ? new PdfRect(0, 0, 24, 24) : PdfRect.From(note.Rect);
            notes.Add(new PdfNote(id, bounds, note.Contents ?? ""));
            index++;
        }

        return notes;
    }

    /// <summary>Replaces the note text. Blank text deletes the note.</summary>
    public void UpdateNote(int pageIndex, string id, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            DeleteNote(pageIndex, id);
            return;
        }

        Mutate(() =>
        {
            var note = FindNote(pageIndex, id)
                ?? throw new InvalidOperationException("That note is no longer on the page.");
            note.Contents = text.Trim();
            if (string.IsNullOrEmpty(note.Name))
                note.Name = id;
        });
    }

    /// <summary>Removes the note. Throws if that id is no longer on the page.</summary>
    public void DeleteNote(int pageIndex, string id)
    {
        Mutate(() =>
        {
            var note = FindNote(pageIndex, id)
                ?? throw new InvalidOperationException("That note is no longer on the page.");
            PageAt(pageIndex).Annotations.Delete(note);
        });
    }

    /// <summary>
    /// Draws ink into the page content. Strokes are PDF points with at least two
    /// samples. A stroke shorter than that is ignored.
    /// </summary>
    public void AddInk(
        int pageIndex,
        IReadOnlyList<IReadOnlyList<PdfPoint>> strokes,
        Rgb color,
        double width)
    {
        var usable = strokes.Where(stroke => stroke.Count >= 2).ToList();
        if (usable.Count == 0)
            return;

        width = WidthsOr(width);
        Mutate(() =>
        {
            // PngDevice does not paint ink annotations, even after UpdateAppearances.
            // A stroked path in the page content is what the reader, print, and share all show.
            // Append it only after the page transform is back to normal. Some PDFs leave a
            // scale-and-flip in effect, which otherwise shrinks the stroke and moves it.
            var page = PageAt(pageIndex);
            EnsurePageSpace(page.Contents);
            page.Contents.Add(new GSave());
            page.Contents.Add(new SetRGBColorStroke(color.R, color.G, color.B));
            page.Contents.Add(new SetLineWidth(width));
            page.Contents.Add(new SetLineCap(1));
            page.Contents.Add(new SetLineJoin(1));
            foreach (var stroke in usable)
            {
                page.Contents.Add(new MoveTo(stroke[0].X, stroke[0].Y));
                for (var point = 1; point < stroke.Count; point++)
                    page.Contents.Add(new LineTo(stroke[point].X, stroke[point].Y));
                page.Contents.Add(new Stroke());
            }

            page.Contents.Add(new GRestore());
        });
    }

    /// <summary>
    /// Adds a single-line text field and the visible border the page renderer can paint.
    /// Returns the field name.
    /// </summary>
    public string AddTextField(int pageIndex, PdfRect rect, Rgb color, double fontSize)
    {
        var name = NextName("Text");
        fontSize = SanitizeFontSize(fontSize);
        Mutate(() =>
        {
            var page = PageAt(pageIndex);
            var border = page.Annotations.AddSquareAnnotation(
                rect.ToAspose(),
                [0.25, 0.25, 0.27],
                [1, 1, 1],
                1);
            border.Name = "SwashFieldBorder";
            var field = new TextBoxField(page, rect.ToAspose())
            {
                PartialName = name,
                Multiline = false,
                DefaultAppearance = Appearance(color, fontSize),
                Color = color.ToPdfColor(),
            };
            EnsureForm().Add(field);
        });
        return name;
    }

    /// <summary>Sets the field value. The renderer paints these glyphs, unlike an empty widget.</summary>
    public void SetTextValue(string fieldName, string value)
    {
        Mutate(() =>
        {
            if (FindField(fieldName) is not TextBoxField field)
                throw new InvalidOperationException("That text field is no longer on the page.");
            field.Value = value ?? "";
        });
    }

    /// <summary>Flips a checkbox. Throws if the field is gone or is not a checkbox.</summary>
    public void ToggleCheckbox(string fieldName)
    {
        Mutate(() =>
        {
            if (FindField(fieldName) is not CheckboxField field)
                throw new InvalidOperationException("That checkbox is no longer on the page.");
            field.Checked = !field.Checked;
        });
    }

    /// <summary>Changes the text color and size stored in the field's default appearance.</summary>
    public void SetTextFieldStyle(string fieldName, Rgb color, double fontSize)
    {
        fontSize = SanitizeFontSize(fontSize);
        Mutate(() =>
        {
            if (FindField(fieldName) is not TextBoxField field)
                throw new InvalidOperationException("That text field is no longer on the page.");

            field.DefaultAppearance = Appearance(color, fontSize);
            field.Color = color.ToPdfColor();
        });
    }

    /// <summary>Moves or resizes a field and the SwashFieldBorder annotation that shares its old box.</summary>
    public void SetFieldBounds(string fieldName, PdfRect rect)
    {
        Mutate(() =>
        {
            var field = FindField(fieldName)
                ?? throw new InvalidOperationException("That field is no longer on the page.");
            if (field.Rect == null)
                throw new InvalidOperationException("That field has no box to move.");

            var page = PageAt(FieldPage(field));
            var previous = PdfRect.From(field.Rect);
            field.Rect = rect.ToAspose();
            foreach (Annotation annotation in page.Annotations)
            {
                if (annotation.Name != "SwashFieldBorder" || annotation.Rect == null)
                    continue;
                if (!SameRect(PdfRect.From(annotation.Rect), previous))
                    continue;
                annotation.Rect = rect.ToAspose();
                break;
            }
        });
    }

    /// <summary>Adds an unchecked checkbox and its visible border. Returns the field name.</summary>
    public string AddCheckbox(int pageIndex, PdfRect rect)
    {
        var name = NextName("Check");
        Mutate(() =>
        {
            var page = PageAt(pageIndex);
            var border = page.Annotations.AddSquareAnnotation(
                rect.ToAspose(),
                MarkupPalette.Black.Components,
                [1, 1, 1],
                1);
            border.Name = "SwashFieldBorder";
            var field = new CheckboxField(page, rect.ToAspose())
            {
                PartialName = name,
                Style = BoxStyle.Check,
                Color = MarkupPalette.Black.ToPdfColor(),
                Checked = false,
            };
            EnsureForm().Add(field);
        });
        return name;
    }

    /// <summary>Adds a read-only signature field with a dashed Sign box. Returns the field name.</summary>
    public string AddSignatureField(int pageIndex, PdfRect rect)
    {
        var name = NextName("Sign");
        Mutate(() =>
        {
            var page = PageAt(pageIndex);
            var box = page.Annotations.AddSquareAnnotation(
                rect.ToAspose(),
                MarkupPalette.Blue.Components,
                [0.93, 0.95, 0.99],
                1.25);
            box.Name = SignatureMark;
            box.Subject = SignatureMark;
            box.Contents = "Sign";
            Dash(box);

            var label = page.Annotations.AddFreeTextAnnotation(
                rect.ToAspose(),
                "Sign",
                "Helvetica",
                14,
                MarkupPalette.Blue.Components);
            label.Name = SignatureMark;
            label.Subject = SignatureMark;

            var field = new SignatureField(page, rect.ToAspose())
            {
                PartialName = name,
                ReadOnly = true,
            };
            EnsureForm().Add(field);
        });
        return name;
    }

    /// <summary>Text fields, checkboxes, and signature fields whose widget sits on this page.</summary>
    public IReadOnlyList<PdfFieldInfo> Fields(int pageIndex)
    {
        _ = PageAt(pageIndex);
        var form = _document.Form;
        if (form == null)
            return [];

        var fields = new List<PdfFieldInfo>();
        foreach (var field in form.Fields)
        {
            if (FieldPage(field) != pageIndex || field.Rect == null)
                continue;

            var kind = field switch
            {
                TextBoxField => PdfFieldKind.Text,
                CheckboxField => PdfFieldKind.Checkbox,
                SignatureField => PdfFieldKind.Signature,
                _ => (PdfFieldKind?)null,
            };
            if (kind == null)
                continue;

            var appearance = field.DefaultAppearance;
            var rgb = appearance == null
                ? MarkupPalette.Black
                : Rgb.FromBytes(appearance.TextColor.R, appearance.TextColor.G, appearance.TextColor.B);
            var checkbox = field as CheckboxField;
            fields.Add(new PdfFieldInfo(
                field.PartialName ?? "",
                kind.Value,
                PdfRect.From(field.Rect),
                rgb,
                appearance?.FontSize ?? MarkupPalette.DefaultFontSize,
                field.Value ?? "",
                checkbox?.Checked ?? false));
        }

        return fields;
    }

    /// <summary>Stamps a PNG upright in the rectangle, letterboxed so the art is not stretched.</summary>
    public void PlaceSignature(int pageIndex, PdfRect rect, byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        Mutate(() => Stamp(pageIndex, rect, png, removeFields: true));
    }

    /// <summary>Stamps the PNG into a signature field and removes that field. Returns false if the field is gone.</summary>
    public bool SignField(string fieldName, byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        var field = FindField(fieldName);
        if (field?.Rect == null)
            return false;

        var pageIndex = FieldPage(field);
        var rect = PdfRect.From(field.Rect);
        Mutate(() => Stamp(pageIndex, rect, png, removeFields: true));
        return true;
    }

    /// <summary>Rotates the page 90 degrees clockwise.</summary>
    public void RotateClockwise(int pageIndex)
    {
        Mutate(() =>
        {
            var page = PageAt(pageIndex);
            page.Rotate = page.Rotate switch
            {
                Rotation.on90 => Rotation.on180,
                Rotation.on180 => Rotation.on270,
                Rotation.on270 => Rotation.None,
                _ => Rotation.on90,
            };
        });
    }

    /// <summary>Deletes the page. Returns false when it is the only page left.</summary>
    public bool DeletePage(int pageIndex)
    {
        if (PageCount <= 1)
            return false;

        Mutate(() => _document.Pages.Delete(pageIndex + 1));
        return true;
    }

    /// <summary>Reorders pages. Both indexes are 0-based. A no-op when they match.</summary>
    public void MovePage(int fromIndex, int toIndex)
    {
        if (fromIndex == toIndex)
            return;

        var order = Enumerable.Range(0, PageCount).ToList();
        if (fromIndex < 0 || toIndex < 0 || fromIndex >= order.Count || toIndex >= order.Count)
            throw new ArgumentOutOfRangeException(nameof(fromIndex));

        var page = order[fromIndex];
        order.RemoveAt(fromIndex);
        order.Insert(toIndex, page);
        Mutate(() => Rebuild(order));
    }

    /// <summary>Appends every page of another PDF.</summary>
    public void Merge(string path)
    {
        Mutate(() =>
        {
            using var other = new Document(path);
            var count = other.Pages.Count;
            for (var number = 1; number <= count; number++)
                _document.ImportPage(other, number, _document.Pages.Count + 1);
        });
    }

    /// <summary>Case-insensitive search across the document. An empty query returns no hits.</summary>
    public IReadOnlyList<SearchHit> Search(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var options = new TextSearchOptions(false) { CaseSensitive = false };
        var absorber = new TextFragmentAbsorber(query, options);
        absorber.Visit(_document);
        var hits = new List<SearchHit>();
        foreach (TextFragment fragment in absorber.TextFragments)
        {
            if (fragment.Rectangle == null)
                continue;

            hits.Add(new SearchHit(FragmentPage(fragment), fragment.Text ?? "", PdfRect.From(fragment.Rectangle)));
        }

        return hits;
    }

    /// <summary>Restores the previous byte snapshot. Does nothing when the stack is empty.</summary>
    public void Undo()
    {
        if (_undo.Count == 0)
            return;

        var current = ToBytes();
        Reload(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(current);
        IsDirty = true;
    }

    /// <summary>Reapplies the snapshot undone last. Does nothing when the stack is empty.</summary>
    public void Redo()
    {
        if (_redo.Count == 0)
            return;

        var current = ToBytes();
        Reload(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(current);
        IsDirty = true;
    }

    /// <summary>Writes the PDF back to <see cref="Path"/>. Throws if the document has no file yet.</summary>
    public void Save()
    {
        if (string.IsNullOrEmpty(Path))
            throw new InvalidOperationException("This document has no file yet.");

        _document.Save(Path);
        IsDirty = false;
    }

    /// <summary>Writes the PDF to a new path and adopts that path.</summary>
    public void SaveAs(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        _document.Save(full);
        Path = full;
        IsDirty = false;
    }

    /// <summary>Writes a copy and leaves <see cref="Path"/> and <see cref="IsDirty"/> unchanged.</summary>
    public void SaveCopy(string path) => _document.Save(path);

    /// <summary>The whole PDF as bytes. Undo stores these snapshots.</summary>
    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        _document.Save(stream);
        return stream.ToArray();
    }

    private void Stamp(int pageIndex, PdfRect rect, byte[] png, bool removeFields)
    {
        // Place the PNG upright. AspectFit letterboxes it. Do not flip the bitmap:
        // the stem of a signature stays on the left and the foot stays along the bottom.
        var page = PageAt(pageIndex);
        if (removeFields)
        {
            RemoveOverlappingFields(pageIndex, rect);
            RemoveSignatureDecorations(page, rect);
        }

        var (width, height) = PngCodec.Size(png);
        var fitted = PdfRect.AspectFit(rect, width, height);
        var stamp = ImageStamp.FromPngData(png);
        stamp.XIndent = fitted.X;
        stamp.YIndent = fitted.Y;
        stamp.Width = fitted.Width;
        stamp.Height = fitted.Height;
        page.AddStamp(stamp);
    }

    private void RemoveOverlappingFields(int pageIndex, PdfRect rect)
    {
        var form = _document.Form;
        if (form == null)
            return;

        foreach (var field in form.Fields.ToArray())
        {
            if (field is not SignatureField || field.Rect == null)
                continue;
            if (FieldPage(field) != pageIndex)
                continue;
            if (!PdfRect.From(field.Rect).Intersects(rect))
                continue;
            if (!string.IsNullOrEmpty(field.PartialName))
                form.Delete(field.PartialName);
        }
    }

    private static void RemoveSignatureDecorations(Page page, PdfRect rect)
    {
        var doomed = new List<Annotation>();
        foreach (Annotation annotation in page.Annotations)
        {
            if (annotation.Name != SignatureMark && annotation.Subject != SignatureMark)
                continue;
            if (annotation.Rect != null && PdfRect.From(annotation.Rect).Intersects(rect))
                doomed.Add(annotation);
        }

        foreach (var annotation in doomed)
            page.Annotations.Delete(annotation);
    }

    private void Rebuild(IReadOnlyList<int> zeroBasedOrder)
    {
        var hold = new MemoryStream(ToBytes());
        var source = new Document(hold);
        var dest = new Document();
        try
        {
            foreach (var index in zeroBasedOrder)
                dest.ImportPage(source, index + 1, dest.Pages.Count + 1);
        }
        finally
        {
            source.Dispose();
            hold.Dispose();
        }

        ReplaceDocument(dest, null);
    }

    private void Mutate(Action action)
    {
        _glyphs = null;
        _glyphPage = -1;
        var snapshot = ToBytes();
        try
        {
            action();
        }
        catch
        {
            Reload(snapshot);
            throw;
        }

        _redo.Clear();
        _undo.Add(snapshot);
        if (_undo.Count > MaxUndo)
            _undo.RemoveAt(0);
        IsDirty = true;
    }

    private void Reload(byte[] bytes)
    {
        _glyphs = null;
        _glyphPage = -1;
        var hold = new MemoryStream(bytes);
        ReplaceDocument(new Document(hold), hold);
    }

    private void ReplaceDocument(Document next, MemoryStream? hold)
    {
        var previous = _document;
        var previousHold = _hold;
        _document = next;
        _hold = hold;
        previous.Dispose();
        previousHold?.Dispose();
    }

    private Page PageAt(int pageIndex)
    {
        if (pageIndex < 0 || pageIndex >= _document.Pages.Count)
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return _document.Pages[pageIndex + 1];
    }

    private Form EnsureForm()
    {
        if (_document.Form != null)
            return _document.Form;
        var created = new Form(_document);
        return _document.Form ?? created;
    }

    private Field? FindField(string name)
    {
        var form = _document.Form;
        if (form == null || string.IsNullOrEmpty(name))
            return null;
        return form.FindField(name);
    }

    private int FieldPage(Field field)
    {
        if (field.PageIndex >= 1 && field.PageIndex <= PageCount)
            return field.PageIndex - 1;
        return 0;
    }

    private int FragmentPage(TextFragment fragment)
    {
        if (fragment.Page != null)
            return Math.Clamp(fragment.Page.Number - 1, 0, Math.Max(0, PageCount - 1));
        if (fragment.PageIndex >= 1 && fragment.PageIndex <= PageCount)
            return fragment.PageIndex - 1;
        return Math.Clamp(fragment.PageIndex, 0, Math.Max(0, PageCount - 1));
    }

    private List<PdfRect> Glyphs(int pageIndex)
    {
        if (_glyphs != null && _glyphPage == pageIndex)
            return _glyphs;

        var absorber = new TextFragmentAbsorber
        {
            ExtractionOptions = new TextExtractionOptions(TextExtractionOptions.TextFormattingMode.Pure),
        };
        PageAt(pageIndex).Accept(absorber);

        var glyphs = new List<PdfRect>();
        foreach (TextFragment fragment in absorber.TextFragments)
        {
            foreach (TextSegment segment in fragment.Segments)
            {
                if (segment.Characters is { Count: > 0 } characters)
                {
                    foreach (var character in characters)
                    {
                        if (character.Rectangle == null)
                            continue;
                        var bounds = PdfRect.From(character.Rectangle);
                        if (bounds.Width < 0.15 && bounds.Height < 0.15)
                            continue;
                        glyphs.Add(bounds);
                    }

                    continue;
                }

                if (segment.Rectangle == null)
                    continue;
                var segmentBounds = PdfRect.From(segment.Rectangle);
                if (segmentBounds.Width < 0.15 && segmentBounds.Height < 0.15)
                    continue;
                glyphs.Add(segmentBounds);
            }
        }

        _glyphs = glyphs;
        _glyphPage = pageIndex;
        return glyphs;
    }

    private readonly record struct TextLine(int First, int Last, PdfRect Bounds);

    private readonly record struct PageMatrix(double A, double B, double C, double D, double E, double F)
    {
        public static PageMatrix Identity => new(1, 0, 0, 1, 0, 0);

        public PageMatrix Concat(PageMatrix other) => new(
            A * other.A + C * other.B,
            B * other.A + D * other.B,
            A * other.C + C * other.D,
            B * other.C + D * other.D,
            A * other.E + C * other.F + E,
            B * other.E + D * other.F + F);

        public bool IsIdentity =>
            Math.Abs(A - 1) < 0.0001 && Math.Abs(D - 1) < 0.0001
            && Math.Abs(B) < 0.0001 && Math.Abs(C) < 0.0001
            && Math.Abs(E) < 0.0001 && Math.Abs(F) < 0.0001;
    }

    private readonly record struct GraphicsEnd(PageMatrix Ctm, int Depth);

    private static List<TextLine> GroupLines(IReadOnlyList<PdfRect> glyphs)
    {
        var lines = new List<TextLine>();
        var index = 0;
        while (index < glyphs.Count)
        {
            var start = index;
            var origin = VerticalCenter(glyphs[index]);
            var bounds = glyphs[index];
            index++;
            while (index < glyphs.Count)
            {
                var next = glyphs[index];
                var allowance = Math.Max(4, Math.Max(next.Height, bounds.Height) * 0.8);
                if (Math.Abs(VerticalCenter(next) - origin) > allowance)
                    break;
                bounds = Union(bounds, next);
                index++;
            }

            lines.Add(new TextLine(start, index - 1, bounds));
        }

        return lines;
    }

    /// <summary>
    /// The glyph a pointer is aiming at. The point must land near a text line.
    /// A miss returns null so a highlight drag that misses the words adds nothing.
    /// </summary>
    private static int? Caret(IReadOnlyList<PdfRect> glyphs, IReadOnlyList<TextLine> lines, PdfPoint point)
    {
        var chosen = -1;
        var nearest = double.MaxValue;
        for (var index = 0; index < lines.Count; index++)
        {
            var bounds = lines[index].Bounds;
            var distance = point.Y < bounds.Y
                ? bounds.Y - point.Y
                : point.Y > bounds.Top ? point.Y - bounds.Top : 0;
            if (distance < nearest)
            {
                nearest = distance;
                chosen = index;
            }
        }

        if (chosen < 0)
            return null;

        var line = lines[chosen];
        var slack = Math.Max(28, line.Bounds.Height * 1.5);
        if (nearest > slack)
            return null;

        var chosenGlyph = line.Last;
        var closest = double.MaxValue;
        for (var index = line.First; index <= line.Last; index++)
        {
            var glyph = glyphs[index];
            if (point.X >= glyph.X && point.X <= glyph.Right)
                return index;

            var distance = point.X < glyph.X ? glyph.X - point.X : point.X - glyph.Right;
            if (distance < closest)
            {
                closest = distance;
                chosenGlyph = index;
            }
        }

        return chosenGlyph;
    }

    private static List<PdfRect> Runs(IReadOnlyList<PdfRect> glyphs, int first, int last)
    {
        var runs = new List<PdfRect>();
        PdfRect? current = null;
        var origin = 0d;
        for (var index = first; index <= last; index++)
        {
            var glyph = glyphs[index];
            var center = VerticalCenter(glyph);
            if (current != null && Math.Abs(center - origin) > Math.Max(4, glyph.Height * 0.8))
            {
                runs.Add(current.Value);
                current = null;
            }

            if (current == null)
                origin = center;
            current = Union(current, glyph);
        }

        if (current != null)
            runs.Add(current.Value);
        return runs;
    }

    private static double VerticalCenter(PdfRect rect) => rect.Y + (rect.Height / 2);

    private static GraphicsEnd GraphicsStateAtEnd(OperatorCollection contents)
    {
        var ctm = PageMatrix.Identity;
        var stack = new Stack<PageMatrix>();
        foreach (var op in contents)
        {
            switch (op)
            {
                case GSave:
                    stack.Push(ctm);
                    break;
                case GRestore when stack.Count > 0:
                    ctm = stack.Pop();
                    break;
                case ConcatenateMatrix cm when cm.Matrix is { } matrix:
                    ctm = ctm.Concat(new PageMatrix(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F));
                    break;
            }
        }

        return new GraphicsEnd(ctm, stack.Count);
    }

    /// <summary>
    /// Ink is appended in page space. If the content stream is still inside a
    /// non-identity transform, close that save or wrap the stream in q/Q first.
    /// One wrap is enough. Unmatched restores stop after 32.
    /// </summary>
    private static void EnsurePageSpace(OperatorCollection contents)
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            var state = GraphicsStateAtEnd(contents);
            if (state.Ctm.IsIdentity)
                return;
            if (state.Depth > 0)
            {
                contents.Add(new GRestore());
                continue;
            }

            if (contents.Count == 0)
                return;

            contents.Insert(1, new GSave());
            contents.Add(new GRestore());
            return;
        }
    }

    private static bool SameRect(PdfRect left, PdfRect right) =>
        Math.Abs(left.X - right.X) < 0.8
        && Math.Abs(left.Y - right.Y) < 0.8
        && Math.Abs(left.Width - right.Width) < 0.8
        && Math.Abs(left.Height - right.Height) < 0.8;

    private TextAnnotation? FindNote(int pageIndex, string id)
    {
        var index = 0;
        foreach (Annotation annotation in PageAt(pageIndex).Annotations)
        {
            if (annotation is not TextAnnotation note)
                continue;

            var name = string.IsNullOrEmpty(note.Name) ? $"legacy-note-{pageIndex}-{index}" : note.Name;
            if (name == id)
                return note;
            index++;
        }

        return null;
    }

    private static PdfRect Union(PdfRect? current, PdfRect next)
    {
        if (current == null)
            return next;

        var left = Math.Min(current.Value.X, next.X);
        var bottom = Math.Min(current.Value.Y, next.Y);
        var right = Math.Max(current.Value.Right, next.Right);
        var top = Math.Max(current.Value.Top, next.Top);
        return new PdfRect(left, bottom, right - left, top - bottom);
    }

    private static void Dash(Annotation annotation)
    {
        if (annotation.Border == null)
            return;
        annotation.Border.Width = 1;
        annotation.Border.Style = BorderStyle.Dashed;
    }

    private static DefaultAppearance Appearance(Rgb color, double fontSize)
    {
        var red = (int)Math.Round(Math.Clamp(color.R, 0, 1) * 255);
        var green = (int)Math.Round(Math.Clamp(color.G, 0, 1) * 255);
        var blue = (int)Math.Round(Math.Clamp(color.B, 0, 1) * 255);
        return new DefaultAppearance("Helvetica", fontSize, System.Drawing.Color.FromArgb(red, green, blue));
    }

    private static double SanitizeFontSize(double fontSize) =>
        Math.Clamp(double.IsFinite(fontSize) ? fontSize : MarkupPalette.DefaultFontSize, 6, 96);

    private static double WidthsOr(double width) =>
        Math.Clamp(double.IsFinite(width) ? width : MarkupPalette.DefaultWidth, 0.5, 24);

    private static string NextName(string prefix) =>
        prefix + Guid.NewGuid().ToString("N")[..8];
}
