using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media.Imaging;
using Swash;

namespace Swash.App;

/// <summary>The pointer tool selected in the pill.</summary>
public enum EditorTool
{
    Select,
    Highlight,
    Note,
    Draw,
    Sign,
    TextField,
    Checkbox,
    SignatureField,
}

/// <summary>One thumbnail. The bitmap is owned here and released with the document.</summary>
public sealed class PageThumb : INotifyPropertyChanged
{
    private Bitmap? _image;

    public PageThumb(int index) => Index = index;

    public int Index { get; }

    public string Label => (Index + 1).ToString();

    public Bitmap? Image
    {
        get => _image;
        set
        {
            var previous = _image;
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
            previous?.Dispose();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Release()
    {
        _image?.Dispose();
        _image = null;
    }
}

/// <summary>
/// One open PDF in the window, plus the view state that is not part of the file:
/// which page, the zoom, and whether fit-width is on.
/// </summary>
public sealed class OpenDocument
{
    public OpenDocument(PdfSession session) => Session = session;

    public PdfSession Session { get; }

    public int PageIndex { get; set; }

    public double Zoom { get; set; } = 1;

    public bool FitWidth { get; set; } = true;

    public string? SelectedField { get; set; }

    public int Revision { get; set; }

    public ObservableCollection<PageThumb> Pages { get; } = [];

    public Bitmap? Rendered { get; set; }

    public int RenderedPage { get; set; } = -1;

    public int RenderedRevision { get; set; } = -1;

    public int RenderedDpi { get; set; }

    public string TabTitle => Session.FileName + (Session.IsDirty ? " •" : "");

    public void ReleaseImages()
    {
        foreach (var page in Pages)
            page.Release();
        Pages.Clear();
        Rendered?.Dispose();
        Rendered = null;
    }
}
