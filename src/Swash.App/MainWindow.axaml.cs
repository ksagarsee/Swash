using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Swash;
using Point = Avalonia.Point;

namespace Swash.App;

/// <summary>
/// The one document window. Portrait pages keep wide side margins. A landscape
/// sheet starts just to the right of the tool pill. Markup goes through <see cref="PdfSession"/>.
/// </summary>
public partial class MainWindow : Window
{
    private const double PointToDip = 96d / 72d;

    private readonly LibraryStore _library = new();
    private readonly List<OpenDocument> _documents = [];
    private readonly List<Button> _swatches = [];
    private readonly Dictionary<EditorTool, Button> _tools = [];
    private readonly List<SearchHit> _hits = [];

    private OpenDocument? _active;
    private EditorTool _tool = EditorTool.Select;
    private Rgb _ink = MarkupPalette.Black;
    private Rgb _highlight = MarkupPalette.Yellow;
    private Rgb _fieldColor = MarkupPalette.Black;
    private double _inkWidth = MarkupPalette.DefaultWidth;
    private double _fontSize = MarkupPalette.DefaultFontSize;
    private TextBlock? _styleLabel;
    private Button? _zoomLabel;
    private Button? _findButton;
    private readonly List<Button> _widthChips = [];
    private readonly List<Button> _fontChips = [];
    private StackPanel? _widthRow;
    private StackPanel? _fontRow;
    private bool _suppress;
    private bool _closing;
    private bool _dragging;
    private bool _committing;
    private int _clickCount = 1;
    private int _thumbToken;
    private int _hitIndex;
    private string? _editingField;
    private Point _press;
    private readonly List<PdfPoint> _inkPoints = [];
    private Rectangle? _band;
    private Polyline? _inkLine;
    private BoxGesture _boxGesture;
    private int _boxHandle = -1;
    private PdfRect _boxStart;
    private PdfPoint _boxAnchor;
    private PdfRect? _boxPreview;
    private string? _boxField;

    private enum BoxGesture { None, Move, Resize }

    public MainWindow()
    {
        InitializeComponent();
        BuildTools();
        Wire();
        RefreshRecent();
        UpdateChrome();
        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        try
        {
            await using var icon = AssetLoader.Open(new Uri("avares://Swash/Assets/swash.png"));
            Icon = new WindowIcon(icon);
        }
        catch (IOException)
        {
        }

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        foreach (var argument in Environment.GetCommandLineArgs().Skip(1))
        {
            if (argument.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(argument))
                OpenPath(argument);
        }

        SingleInstance.Attach(this);
    }

    private void Wire()
    {
        OpenButton.Click += async (_, _) => await OpenFiles();
        HeaderSave.Click += (_, _) => SaveActive();
        HeaderPrint.Click += async (_, _) => await PrintActive();
        HeaderShare.Click += (_, _) => ShareActive();
        PagePrev.Click += (_, _) => MovePage(-1);
        PageNext.Click += (_, _) => MovePage(1);
        FindClose.Click += (_, _) => ToggleFind(false);
        MenuOpen.Click += async (_, _) => await OpenFiles();
        MenuSave.Click += (_, _) => SaveActive();
        MenuSaveAs.Click += async (_, _) => await SaveActiveAs();
        MenuPrint.Click += async (_, _) => await PrintActive();
        MenuShare.Click += (_, _) => ShareActive();
        MenuClose.Click += async (_, _) =>
        {
            if (_active != null)
                await CloseDocument(_active);
        };
        MenuUndo.Click += (_, _) => Undo();
        MenuRedo.Click += (_, _) => Redo();
        MenuFind.Click += (_, _) => ToggleFind(true);
        MenuZoomIn.Click += (_, _) => ZoomBy(1.2);
        MenuZoomOut.Click += (_, _) => ZoomBy(1 / 1.2);
        MenuFit.Click += (_, _) => FitWidth();
        FindPrev.Click += (_, _) => StepFind(-1);
        FindNext.Click += (_, _) => StepFind(1);
        FindBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                RunFind();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ToggleFind(false);
                e.Handled = true;
            }
        };
        MoveUpButton.Click += (_, _) => MoveCurrent(-1);
        MoveDownButton.Click += (_, _) => MoveCurrent(1);
        Thumbs.SelectionChanged += OnThumbSelected;
        PageScroller.SizeChanged += (_, _) =>
        {
            if (_active?.FitWidth == true)
                LayoutPage();
        };
        PageCanvas.PointerPressed += OnPointerPressed;
        PageCanvas.PointerMoved += OnPointerMoved;
        PageCanvas.PointerReleased += OnPointerReleased;
        FieldEditor.KeyDown += OnFieldKey;
        FieldEditor.LostFocus += (_, _) => CommitField(save: true);
    }

    private void BuildTools()
    {
        AddTool(EditorTool.Select, "Select", ToolGlyphs.Select);
        AddTool(EditorTool.Highlight, "Highlight", ToolGlyphs.Highlight);
        AddTool(EditorTool.Note, "Note", ToolGlyphs.Note);
        AddTool(EditorTool.Draw, "Draw", ToolGlyphs.Draw);
        AddTool(EditorTool.Sign, "Sign", ToolGlyphs.Sign);
        AddTool(EditorTool.TextField, "Text field", ToolGlyphs.Text);
        AddTool(EditorTool.Checkbox, "Checkbox", ToolGlyphs.Checkbox);
        AddTool(EditorTool.SignatureField, "Signature field", ToolGlyphs.SignatureField);

        _styleLabel = new TextBlock
        {
            Text = "Ink",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush("#5E584E"),
        };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(_styleLabel);
        _widthRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        FillChips(_widthRow, _widthChips, MarkupPalette.Widths, width =>
        {
            _inkWidth = width;
            MarkTool();
        });
        Grid.SetColumn(_widthRow, 1);
        head.Children.Add(_widthRow);
        StyleRow.Children.Add(head);

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var swatch in MarkupPalette.Swatches)
        {
            var color = Color.FromRgb(Byte(swatch.Color.R), Byte(swatch.Color.G), Byte(swatch.Color.B));
            var button = new Button
            {
                Theme = ThemeOf("SwatchTheme"),
                Background = new SolidColorBrush(color),
                Tag = swatch.Color,
            };
            ToolTip.SetTip(button, swatch.Name);
            var picked = swatch.Color;
            button.Click += (_, _) => PickColor(picked);
            _swatches.Add(button);
            swatches.Children.Add(button);
        }

        StyleRow.Children.Add(swatches);

        _fontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _fontRow.Children.Add(new TextBlock
        {
            Text = "Size",
            FontSize = 12,
            Width = 32,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brush("#5E584E"),
        });
        FillChips(_fontRow, _fontChips, MarkupPalette.FontSizes, size =>
        {
            _fontSize = size;
            ApplyFieldStyle();
            MarkTool();
        });
        StyleRow.Children.Add(_fontRow);

        ZoomRow.Children.Add(ActionButton(ToolGlyphs.ZoomOut, (_, _) => ZoomBy(1 / 1.2), "Zoom out"));
        _zoomLabel = new Button
        {
            Theme = ThemeOf("ChipTheme"),
            Content = "Fit",
            MinWidth = 44,
        };
        ToolTip.SetTip(_zoomLabel, "Fit width");
        _zoomLabel.Click += (_, _) => FitWidth();
        ZoomRow.Children.Add(_zoomLabel);
        ZoomRow.Children.Add(ActionButton(ToolGlyphs.ZoomIn, (_, _) => ZoomBy(1.2), "Zoom in"));

        UtilityRow.Children.Clear();
        UtilityRow.Children.Add(ActionButton(ToolGlyphs.Undo, (_, _) => Undo(), "Undo"));
        UtilityRow.Children.Add(ActionButton(ToolGlyphs.Redo, (_, _) => Redo(), "Redo"));
        UtilityRow.Children.Add(Rule());
        _findButton = ActionButton(ToolGlyphs.Find, (_, _) => ToggleFind(!_findOpen), "Find");
        UtilityRow.Children.Add(_findButton);
        UtilityRow.Children.Add(ActionButton(ToolGlyphs.Rotate, (_, _) => Rotate(), "Rotate page clockwise"));
        UtilityRow.Children.Add(Rule());
        Dress(MoveUpButton, ToolGlyphs.ChevronUp, "Move this page up");
        Dress(MoveDownButton, ToolGlyphs.ChevronDown, "Move this page down");
        UtilityRow.Children.Add(MoveUpButton);
        UtilityRow.Children.Add(MoveDownButton);
        UtilityRow.Children.Add(ActionButton(ToolGlyphs.Delete, (_, _) => DeletePage(), "Delete page"));
        UtilityRow.Children.Add(ActionButton(ToolGlyphs.Merge, async (_, _) => await Merge(), "Append a PDF"));
        MarkTool();
    }

    private bool _findOpen;

    private void AddTool(EditorTool tool, string tip, string geometry)
    {
        var button = IconButton(geometry, tip);
        button.Click += (_, _) => SetTool(tool);
        _tools[tool] = button;
        ToolRow.Children.Add(button);
    }

    private Button ActionButton(string geometry, EventHandler<RoutedEventArgs> click, string tip)
    {
        var button = IconButton(geometry, tip);
        button.Click += click;
        return button;
    }

    private Button IconButton(string geometry, string tip)
    {
        var button = new Button { Theme = ThemeOf("ToolTheme") };
        Dress(button, geometry, tip);
        return button;
    }

    private void Dress(Button button, string geometry, string tip)
    {
        button.Theme = ThemeOf("ToolTheme");
        button.Padding = new Thickness(0);
        button.Content = new Viewbox
        {
            Width = 20,
            Height = 20,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(geometry),
                Stroke = Brush("#141416"),
                StrokeThickness = 1.7,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 24,
                Height = 24,
                Stretch = Stretch.None,
            },
        };
        ToolTip.SetTip(button, tip);
    }

    private void FillChips(StackPanel row, List<Button> chips, IReadOnlyList<double> values, Action<double> pick)
    {
        foreach (var value in values)
        {
            var captured = value;
            var button = new Button
            {
                Theme = ThemeOf("ChipTheme"),
                Content = ((int)captured).ToString(),
                Tag = captured,
            };
            button.Click += (_, _) => pick(captured);
            chips.Add(button);
            row.Children.Add(button);
        }
    }

    private ControlTheme ThemeOf(string key)
    {
        if (TryGetResource(key, ActualThemeVariant, out var value) && value is ControlTheme theme)
            return theme;
        throw new InvalidOperationException("Missing theme " + key);
    }

    private static Border Rule() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(4, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = Brush("#E3D9C8"),
    };

    private void SetTool(EditorTool tool)
    {
        CommitField(save: true);
        _tool = tool;
        if (tool != EditorTool.Select)
            ClearSelection();
        MarkTool();
        UpdateChrome();
    }

    private void MarkTool()
    {
        foreach (var (tool, button) in _tools)
            button.Classes.Set("on", tool == _tool);
        var fieldStyle = ShowsFieldStyle;
        var inkStyle = _tool is EditorTool.Draw or EditorTool.Highlight;
        StyleBar.IsVisible = fieldStyle || inkStyle;
        if (StyleBar.IsVisible)
        {
            var anchor = _tool == EditorTool.Highlight ? 1 : _tool == EditorTool.Draw ? 3 : 5;
            StyleBar.Margin = new Thickness(74, 24 + anchor * 38, 0, 0);
        }

        if (_styleLabel != null)
            _styleLabel.Text = fieldStyle ? "Text" : _tool == EditorTool.Highlight ? "Highlight" : "Ink";
        if (_widthRow != null)
            _widthRow.IsVisible = _tool == EditorTool.Draw;
        if (_fontRow != null)
            _fontRow.IsVisible = fieldStyle;
        foreach (var button in _widthChips)
            button.Classes.Set("on", button.Tag is double width && Math.Abs(width - _inkWidth) < 0.01);
        foreach (var button in _fontChips)
            button.Classes.Set("on", button.Tag is double size && Math.Abs(size - _fontSize) < 0.01);

        var selected = fieldStyle ? _fieldColor : _tool == EditorTool.Highlight ? _highlight : _ink;
        foreach (var button in _swatches)
            button.Classes.Set("on", button.Tag is Rgb rgb && Same(rgb, selected));

        ToolTip.SetTip(ToolPill, Hint());
        PageCanvas.Cursor = _tool switch
        {
            EditorTool.Select => new Cursor(StandardCursorType.Arrow),
            EditorTool.Highlight => new Cursor(StandardCursorType.Ibeam),
            _ => new Cursor(StandardCursorType.Cross),
        };
    }

    private bool ShowsFieldStyle =>
        _tool == EditorTool.TextField
        || (_tool == EditorTool.Select && SelectedInfo()?.Kind == PdfFieldKind.Text);

    private void PickColor(Rgb color)
    {
        if (ShowsFieldStyle)
        {
            _fieldColor = color;
            ApplyFieldStyle();
        }
        else if (_tool == EditorTool.Highlight)
        {
            _highlight = color;
        }
        else
        {
            _ink = color;
        }

        MarkTool();
    }

    private void ApplyFieldStyle()
    {
        var doc = _active;
        var name = doc?.SelectedField;
        if (doc == null || string.IsNullOrEmpty(name))
            return;
        if (doc.Session.Fields(doc.PageIndex).All(field => field.Name != name || field.Kind != PdfFieldKind.Text))
            return;
        Run(() =>
        {
            doc.Session.SetTextFieldStyle(name, _fieldColor, _fontSize);
            RefreshAfterEdit(structureChanged: false);
        });
    }

    private async Task OpenFiles()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open PDF",
            AllowMultiple = true,
            FileTypeFilter = [PdfType()],
        });
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path != null)
                OpenPath(path);
        }
    }

    public void OpenFromOutside(string path)
    {
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            OpenPath(path);
    }

    private void OpenPath(string path)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            var existing = _documents.FirstOrDefault(document => SamePath(document.Session.Path, full));
            if (existing != null)
            {
                Activate(existing);
                return;
            }

            var session = PdfSession.Open(full);
            var document = new OpenDocument(session);
            _documents.Add(document);
            _library.Remember(full, session.PageCount);
            RefreshRecent();
            Activate(document);
        }
        catch (Exception ex)
        {
            _ = Prompts.Alert(this, "Open", ex.Message);
        }
    }

    private void Activate(OpenDocument document)
    {
        CommitField(save: true);
        _hits.Clear();
        _active = document;
        EmptyState.IsVisible = false;
        Editor.IsVisible = true;
        RebuildThumbs();
        RenderActive(force: true);
        LayoutPage();
        RefreshTabs();
        UpdateChrome();
    }

    private void ShowEmpty()
    {
        _active = null;
        Editor.IsVisible = false;
        EmptyState.IsVisible = true;
        PageImage.Source = null;
        RefreshTabs();
        UpdateChrome();
    }

    private async Task CloseDocument(OpenDocument document)
    {
        if (document.Session.IsDirty)
        {
            var choice = await Prompts.Choose(
                this,
                "Save changes?",
                document.Session.FileName + " has unsaved changes.",
                "Save",
                "Don't save",
                "Cancel");
            if (choice is null or "Cancel")
                return;
            if (choice == "Save")
                document.Session.Save();
        }

        _documents.Remove(document);
        if (_active == document)
        {
            document.ReleaseImages();
            document.Session.Dispose();
            var next = _documents.LastOrDefault();
            if (next == null)
                ShowEmpty();
            else
                Activate(next);
        }
        else
        {
            document.ReleaseImages();
            document.Session.Dispose();
            RefreshTabs();
        }
    }

    private void RefreshTabs()
    {
        TabBar.Children.Clear();
        TabScroller.IsVisible = _documents.Count > 1;
        foreach (var document in _documents)
        {
            var open = document;
            var tab = new Button
            {
                Theme = ThemeOf("QuietTheme"),
                Content = new TextBlock
                {
                    Text = open.TabTitle,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 180,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                FontWeight = open == _active ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = Brush(open == _active ? "#141416" : "#5E584E"),
            };
            tab.Click += (_, _) => Activate(open);
            var close = new Button
            {
                Theme = ThemeOf("QuietTheme"),
                Content = "×",
                Width = 28,
                Padding = new Thickness(0),
            };
            close.Click += async (_, _) => await CloseDocument(open);
            TabBar.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { tab, close },
            });
        }
    }

    private void RefreshRecent()
    {
        RecentList.Children.Clear();
        if (_library.Entries.Count == 0)
        {
            RecentList.Children.Add(new TextBlock
            {
                Text = "PDFs you open will show up here.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("#8A8174"),
                FontSize = 13,
            });
            return;
        }

        foreach (var entry in _library.Entries)
        {
            var captured = entry;
            var pages = captured.PageCount + (captured.PageCount == 1 ? " page" : " pages");
            var open = new Button
            {
                Theme = ThemeOf("QuietTheme"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = captured.Name, FontWeight = FontWeight.SemiBold, Foreground = Brush("#141416") },
                        new TextBlock { Text = pages, FontSize = 12, Foreground = Brush("#8A8174") },
                    },
                },
            };
            open.Click += (_, _) => OpenPath(captured.Path);
            var remove = new Button
            {
                Theme = ThemeOf("QuietTheme"),
                Content = "×",
                Width = 28,
                Padding = new Thickness(0),
            };
            remove.Click += (_, _) =>
            {
                _library.Forget(captured.Path);
                RefreshRecent();
            };
            RecentList.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { open, remove },
            });
            Grid.SetColumn(remove, 1);
        }
    }

    private void RebuildThumbs()
    {
        var document = _active;
        if (document == null)
            return;
        foreach (var page in document.Pages)
            page.Release();
        document.Pages.Clear();
        for (var index = 0; index < document.Session.PageCount; index++)
            document.Pages.Add(new PageThumb(index));
        Thumbs.ItemsSource = document.Pages;
        _suppress = true;
        Thumbs.SelectedIndex = Math.Clamp(document.PageIndex, 0, Math.Max(0, document.Session.PageCount - 1));
        _suppress = false;
        var token = ++_thumbToken;
        Dispatcher.UIThread.Post(() => PumpThumbs(document, token, 0), DispatcherPriority.Background);
    }

    private void PumpThumbs(OpenDocument document, int token, int index)
    {
        if (token != _thumbToken || document != _active || index >= document.Pages.Count)
            return;
        try
        {
            var png = document.Session.RenderPage(index, 28);
            document.Pages[index].Image = new Bitmap(new MemoryStream(png));
        }
        catch (Exception)
        {
        }

        Dispatcher.UIThread.Post(() => PumpThumbs(document, token, index + 1), DispatcherPriority.Background);
    }

    private void OnThumbSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _active == null || Thumbs.SelectedIndex < 0 || Thumbs.SelectedIndex == _active.PageIndex)
            return;
        CommitField(save: true);
        _active.PageIndex = Thumbs.SelectedIndex;
        _active.SelectedField = null;
        RenderActive(force: false);
        LayoutPage();
        UpdateChrome();
    }

    private void RenderActive(bool force)
    {
        var document = _active;
        if (document == null)
            return;
        var dpi = DesiredDpi();
        if (!force
            && document.Rendered != null
            && document.RenderedPage == document.PageIndex
            && document.RenderedRevision == document.Revision
            && Math.Abs(document.RenderedDpi - dpi) < 24)
        {
            PageImage.Source = document.Rendered;
            return;
        }

        var png = document.Session.RenderPage(document.PageIndex, dpi);
        var bitmap = new Bitmap(new MemoryStream(png));
        document.Rendered?.Dispose();
        document.Rendered = bitmap;
        document.RenderedPage = document.PageIndex;
        document.RenderedRevision = document.Revision;
        document.RenderedDpi = dpi;
        PageImage.Source = bitmap;
        if (document.PageIndex < document.Pages.Count)
            document.Pages[document.PageIndex].Image = new Bitmap(new MemoryStream(png));
    }

    private int DesiredDpi() => (int)Math.Clamp(96 * DisplayZoom(), 72, 168);

    private double DisplayZoom()
    {
        if (_active == null)
            return 1;
        if (!_active.FitWidth)
            return _active.Zoom;
        var (width, _) = PageSize();
        var viewport = FrameViewport();
        if (viewport < 80 || width <= 1)
            return 1;
        return Math.Clamp((viewport - 8) / (width * PointToDip), 0.25, 4);
    }

    private double FrameViewport()
    {
        var host = PageScroller.Parent as Control;
        var width = host != null && host.Bounds.Width > 80 ? host.Bounds.Width : ClientSize.Width;
        return Math.Max(80, width - PageScroller.Margin.Left - PageScroller.Margin.Right);
    }

    private void ApplyPageFrame()
    {
        var (pageWidth, pageHeight) = PageSize();
        var landscape = pageWidth > pageHeight;
        // The pill sits on the desk at the left. Portrait letter pages keep the
        // wide pair of margins. Landscape only reserves a strip so the drawing
        // can use the window, and the pill does not cover the sheet.
        var left = landscape ? 76d : 320d;
        var right = landscape ? 16d : 320d;
        if (!landscape && PageScroller.Parent is Control stage && stage.Bounds.Width > 200)
        {
            var room = stage.Bounds.Width - 360;
            if (left + right > room)
            {
                var side = Math.Max(16, room / 2);
                left = side;
                right = side;
            }
        }

        var next = new Thickness(left, 8, right, 64);
        if (PageScroller.Margin != next)
            PageScroller.Margin = next;
    }

    private (double Width, double Height) PageSize()
    {
        var document = _active ?? throw new InvalidOperationException();
        return PdfCoords.VisualSize(document.Session.MediaBox(document.PageIndex), document.Session.RotationDegrees(document.PageIndex));
    }

    private void LayoutPage()
    {
        var document = _active;
        if (document == null)
            return;
        ApplyPageFrame();
        var (width, height) = PageSize();
        var zoom = DisplayZoom();
        var pixelWidth = Math.Max(1, width * PointToDip * zoom);
        var pixelHeight = Math.Max(1, height * PointToDip * zoom);
        PageHost.Width = pixelWidth;
        PageHost.Height = pixelHeight;
        if (_zoomLabel != null)
            _zoomLabel.Content = document.FitWidth ? "Fit" : Math.Round(zoom * 100) + "%";
        DrawOverlays();
        var dpi = DesiredDpi();
        if (document.Rendered == null || Math.Abs(document.RenderedDpi - dpi) >= 24)
            RenderActive(force: false);
    }

    private void DrawOverlays()
    {
        for (var index = PageCanvas.Children.Count - 1; index >= 0; index--)
        {
            if (PageCanvas.Children[index] is not TextBox)
                PageCanvas.Children.RemoveAt(index);
        }

        _band = null;
        _inkLine = null;
        if (_active == null || PageCanvas.Bounds.Width < 2)
            return;

        foreach (var hit in _hits.Where(hit => hit.PageIndex == _active.PageIndex))
            PageCanvas.Children.Add(Mark(ToVisual(hit.Bounds), Color.FromArgb(90, 245, 196, 40), Colors.Transparent));

        foreach (var field in _active.Session.Fields(_active.PageIndex))
        {
            var visual = ToVisual(field.Bounds);
            if (field.Kind == PdfFieldKind.Checkbox && field.Checked)
            {
                var mark = new TextBlock
                {
                    Text = "✓",
                    FontSize = Math.Max(12, visual.Height * 0.9),
                    Foreground = Brushes.Black,
                    Width = visual.Width,
                    TextAlignment = TextAlignment.Center,
                };
                Canvas.SetLeft(mark, visual.X);
                Canvas.SetTop(mark, visual.Y - 2);
                PageCanvas.Children.Add(mark);
            }
        }

        var selected = SelectedInfo();
        if (selected != null)
        {
            var visual = ToVisual(_boxPreview ?? selected.Value.Bounds);
            PageCanvas.Children.Add(Mark(visual, Colors.Transparent, Color.Parse("#2F6FED")));
            if (selected.Value.Kind == PdfFieldKind.Text)
                DrawHandles(visual);
        }
    }

    private void DrawHandles(Rect visual)
    {
        foreach (var point in HandlePoints(visual))
        {
            PageCanvas.Children.Add(new Rectangle
            {
                Width = 8,
                Height = 8,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.Parse("#2F6FED")),
                StrokeThickness = 1.5,
                [Canvas.LeftProperty] = point.X - 4,
                [Canvas.TopProperty] = point.Y - 4,
            });
        }
    }

    private static Point[] HandlePoints(Rect visual) =>
    [
        visual.TopLeft,
        new Point(visual.Center.X, visual.Y),
        visual.TopRight,
        new Point(visual.Right, visual.Center.Y),
        visual.BottomRight,
        new Point(visual.Center.X, visual.Bottom),
        visual.BottomLeft,
        new Point(visual.X, visual.Center.Y),
    ];

    private static Rectangle Mark(Rect rect, Color fill, Color stroke) => new()
    {
        Width = Math.Max(1, rect.Width),
        Height = Math.Max(1, rect.Height),
        Fill = new SolidColorBrush(fill),
        Stroke = new SolidColorBrush(stroke),
        StrokeThickness = 1.5,
        [Canvas.LeftProperty] = rect.X,
        [Canvas.TopProperty] = rect.Y,
    };

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_active == null || e.Source == FieldEditor)
            return;
        var point = e.GetCurrentPoint(PageCanvas);
        if (!point.Properties.IsLeftButtonPressed)
            return;
        CommitField(save: true);
        _dragging = true;
        _clickCount = e.ClickCount;
        _press = point.Position;
        _inkPoints.Clear();
        _boxGesture = BoxGesture.None;
        _boxPreview = null;
        if (_tool == EditorTool.Select && TryBeginBoxGesture())
        {
            e.Pointer.Capture(PageCanvas);
            return;
        }

        if (_tool == EditorTool.Draw)
            _inkPoints.Add(ToPdf(_press));
        e.Pointer.Capture(PageCanvas);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || _active == null)
            return;
        var position = e.GetPosition(PageCanvas);
        if (_boxGesture != BoxGesture.None)
        {
            UpdateBoxPreview(position);
            return;
        }

        if (_tool == EditorTool.Highlight)
        {
            var runs = _active.Session.HighlightRuns(_active.PageIndex, ToPdf(_press), ToPdf(position));
            DrawOverlays();
            var wash = Color.FromArgb(115, 240, 200, 60);
            foreach (var run in runs)
                PageCanvas.Children.Add(Mark(ToVisual(run), wash, Colors.Transparent));
            return;
        }

        if (_tool == EditorTool.Draw)
        {
            _inkPoints.Add(ToPdf(position));
            _inkLine ??= new Polyline
            {
                Stroke = new SolidColorBrush(Color.FromRgb(Byte(_ink.R), Byte(_ink.G), Byte(_ink.B))),
                StrokeThickness = Math.Max(1, _inkWidth * DisplayZoom()),
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
            };
            if (!PageCanvas.Children.Contains(_inkLine))
            {
                _inkLine.Points = new Points { _press };
                PageCanvas.Children.Add(_inkLine);
            }

            _inkLine.Points?.Add(position);
            return;
        }

        if (_tool is EditorTool.Select or EditorTool.Note or EditorTool.Sign && Distance(_press, position) < 6)
            return;
        var x = Math.Min(_press.X, position.X);
        var y = Math.Min(_press.Y, position.Y);
        _band ??= new Rectangle
        {
            Stroke = Brush("#2F6FED"),
            StrokeThickness = 1,
            Fill = new SolidColorBrush(Color.FromArgb(40, 47, 111, 237)),
        };
        if (!PageCanvas.Children.Contains(_band))
            PageCanvas.Children.Add(_band);
        Canvas.SetLeft(_band, x);
        Canvas.SetTop(_band, y);
        _band.Width = Math.Abs(position.X - _press.X);
        _band.Height = Math.Abs(position.Y - _press.Y);
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging)
            return;
        _dragging = false;
        e.Pointer.Capture(null);
        var release = e.GetPosition(PageCanvas);
        var small = Distance(_press, release) < 6;
        try
        {
            if (_boxGesture != BoxGesture.None)
                FinishBoxGesture(small);
            else
                await ApplyTool(release, small);
        }
        catch (Exception ex)
        {
            await Prompts.Alert(this, "Swash", ex.Message);
        }
        finally
        {
            DrawOverlays();
        }
    }

    private async Task ApplyTool(Point release, bool small)
    {
        var document = _active;
        if (document == null)
            return;
        var start = ToPdf(_press);
        var end = ToPdf(release);
        var page = document.PageIndex;
        var media = document.Session.MediaBox(page);

        switch (_tool)
        {
            case EditorTool.Select:
                if (small && await EditNoteAt(document, start))
                    return;
                SelectAt(document, start, small);
                UpdateChrome();
                return;
            case EditorTool.Highlight:
                if (small)
                    return;
                if (document.Session.Highlight(page, start, end, _highlight) == 0)
                {
                    Note("No text in that area.");
                    return;
                }

                break;
            case EditorTool.Note:
            {
                if (small && await EditNoteAt(document, start))
                    return;
                var draft = await Prompts.AskNote(this, null);
                if (draft == null)
                    return;
                var rect = small
                    ? Clamp(DefaultRect(start, 24, 24, media), media)
                    : Clamp(RectFrom(start, end), media);
                document.Session.AddNote(page, rect, draft.Value.Text);
                break;
            }
            case EditorTool.Draw:
                document.Session.AddInk(page, [_inkPoints.ToList()], _ink, _inkWidth);
                break;
            case EditorTool.Sign:
                await Sign(document, start, end, small, media);
                return;
            case EditorTool.TextField:
            {
                var rect = small ? DefaultRect(start, 180, 22, media) : Clamp(RectFrom(start, end), media);
                if (rect.Width < 24 || rect.Height < 16)
                    rect = DefaultRect(start, 180, 22, media);
                var name = document.Session.AddTextField(page, rect, _fieldColor, _fontSize);
                document.SelectedField = name;
                _tool = EditorTool.Select;
                RefreshAfterEdit(structureChanged: false);
                var created = SelectedInfo();
                if (created != null)
                    BeginEdit(created.Value);
                return;
            }
            case EditorTool.Checkbox:
            {
                var rect = small ? DefaultRect(start, 18, 18, media) : Clamp(RectFrom(start, end), media);
                if (rect.Width < 14 || rect.Height < 14)
                    rect = DefaultRect(start, 18, 18, media);
                document.Session.AddCheckbox(page, rect);
                break;
            }
            case EditorTool.SignatureField:
            {
                var rect = small ? DefaultRect(start, 180, 56, media) : Clamp(RectFrom(start, end), media);
                if (rect.Width < 48 || rect.Height < 28)
                    rect = DefaultRect(start, 180, 56, media);
                document.Session.AddSignatureField(page, rect);
                break;
            }
        }

        RefreshAfterEdit(structureChanged: false);
    }

    private async Task Sign(OpenDocument document, PdfPoint start, PdfPoint end, bool small, PdfRect media)
    {
        var choice = await Prompts.AskSignature(this, _library.ReadSignature());
        if (choice == null || _active != document)
            return;
        if (choice.Value.Remember)
            _library.WriteSignature(choice.Value.Png);

        var page = document.PageIndex;
        var hit = document.Session.Fields(page).LastOrDefault(field =>
            field.Kind == PdfFieldKind.Signature && field.Bounds.Contains(start));
        if (hit.Kind == PdfFieldKind.Signature && !string.IsNullOrEmpty(hit.Name))
            document.Session.SignField(hit.Name, choice.Value.Png);
        else
        {
            var rect = small ? DefaultRect(start, 200, 70, media) : Clamp(RectFrom(start, end), media);
            document.Session.PlaceSignature(page, rect, choice.Value.Png);
        }

        RefreshAfterEdit(structureChanged: false);
    }

    private async Task<bool> EditNoteAt(OpenDocument document, PdfPoint point)
    {
        var note = document.Session.Notes(document.PageIndex)
            .LastOrDefault(candidate => candidate.Bounds.Inflated(6).Contains(point));
        if (string.IsNullOrEmpty(note.Id))
            return false;

        var draft = await Prompts.AskNote(this, note.Text);
        if (draft == null || _active != document)
            return true;
        if (draft.Value.Delete)
            document.Session.DeleteNote(document.PageIndex, note.Id);
        else
            document.Session.UpdateNote(document.PageIndex, note.Id, draft.Value.Text);
        RefreshAfterEdit(structureChanged: false);
        return true;
    }

    private void SelectAt(OpenDocument document, PdfPoint point, bool small)
    {
        var hit = document.Session.Fields(document.PageIndex).LastOrDefault(field => field.Bounds.Contains(point));
        if (string.IsNullOrEmpty(hit.Name))
        {
            ClearSelection();
            return;
        }

        if (hit.Kind == PdfFieldKind.Checkbox && small)
        {
            document.Session.ToggleCheckbox(hit.Name);
            RefreshAfterEdit(structureChanged: false);
            return;
        }

        if (hit.Kind == PdfFieldKind.Text)
        {
            document.SelectedField = hit.Name;
            AdoptFieldStyle(hit);
            if (_clickCount >= 2)
                BeginEdit(hit);
            return;
        }

        document.SelectedField = null;
    }

    private void AdoptFieldStyle(PdfFieldInfo field)
    {
        _suppress = true;
        _fieldColor = field.TextColor;
        _fontSize = MarkupPalette.FontSizes.OrderBy(size => Math.Abs(size - field.FontSize)).First();
        _suppress = false;
        MarkTool();
    }

    private void BeginEdit(PdfFieldInfo field)
    {
        var visual = ToVisual(field.Bounds);
        _editingField = field.Name;
        FieldEditor.Text = field.Value;
        Canvas.SetLeft(FieldEditor, visual.X);
        Canvas.SetTop(FieldEditor, visual.Y);
        FieldEditor.Width = Math.Max(48, visual.Width);
        FieldEditor.Height = Math.Max(22, visual.Height);
        FieldEditor.FontSize = Math.Clamp(field.FontSize * DisplayZoom() * PointToDip, 8, 64);
        FieldEditor.IsVisible = true;
        FieldEditor.Focus();
        FieldEditor.SelectAll();
    }

    private void OnFieldKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitField(save: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CommitField(save: false);
            e.Handled = true;
        }
    }

    private void CommitField(bool save)
    {
        if (_committing || _editingField == null || !FieldEditor.IsVisible || _active == null)
            return;
        _committing = true;
        try
        {
            var name = _editingField;
            var text = FieldEditor.Text ?? "";
            FieldEditor.IsVisible = false;
            _editingField = null;
            if (!save)
                return;
            var current = _active.Session.Fields(_active.PageIndex).FirstOrDefault(field => field.Name == name);
            if (current.Name == name && current.Value != text)
            {
                _active.Session.SetTextValue(name, text);
                RefreshAfterEdit(structureChanged: false);
            }
        }
        finally
        {
            _committing = false;
        }
    }

    private void RefreshAfterEdit(bool structureChanged)
    {
        var document = _active;
        if (document == null)
            return;
        document.Revision++;
        document.PageIndex = Math.Clamp(document.PageIndex, 0, document.Session.PageCount - 1);
        _hits.Clear();
        FindCount.Text = "";
        if (structureChanged)
            RebuildThumbs();
        RenderActive(force: true);
        LayoutPage();
        RefreshTabs();
        UpdateChrome();
    }

    private void SaveActive()
    {
        if (_active == null)
            return;
        Run(() =>
        {
            _active.Session.Save();
            _library.Remember(_active.Session.Path!, _active.Session.PageCount);
            RefreshTabs();
            RefreshRecent();
            NoteSaved();
        });
    }

    private async Task SaveActiveAs()
    {
        if (_active == null)
            return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save PDF",
            SuggestedFileName = _active.Session.FileName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfType()],
        });
        var path = file?.TryGetLocalPath();
        if (path == null)
            return;
        Run(() =>
        {
            _active.Session.SaveAs(path);
            _library.Remember(path, _active.Session.PageCount);
            RefreshTabs();
            RefreshRecent();
            NoteSaved();
        });
    }

    private async Task PrintActive()
    {
        if (_active == null)
            return;
        if (!OperatingSystem.IsWindows())
        {
            await Prompts.Alert(this, "Print", "Printing runs in Swash on Windows. Copy this app to a PC and print from there.");
            return;
        }

        try
        {
            var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                await Prompts.Alert(this, "Print", "Swash could not find its window, so the Windows print dialog did not open.");
                return;
            }

            var printed = WindowsPrint.Print(_active.Session, hwnd);
            if (printed && _active != null)
                Note("Sent " + _active.Session.FileName + " to the printer.");
        }
        catch (Exception ex)
        {
            await Prompts.Alert(this, "Print", ex.Message);
        }
    }

    private async void ShareActive()
    {
        if (_active == null)
            return;
        try
        {
            var file = Sharing.Export(_active.Session);
            if (OperatingSystem.IsWindows() && Sharing.OfferToShare(file))
            {
                Note("Opening the Windows share window for a copy of this PDF, including unsaved edits.");
                return;
            }

            Sharing.Reveal(file);
            Note(OperatingSystem.IsWindows()
                ? "Windows share was not available. The copy is selected in Explorer."
                : "A copy, including unsaved edits, is ready.");
            if (OperatingSystem.IsWindows())
            {
                await Prompts.Alert(
                    this,
                    "Share",
                    "Share sends a copy of this PDF, including edits you have not saved. Windows could not open the share window, so that copy is selected in File Explorer.");
            }
        }
        catch (Exception ex)
        {
            await Prompts.Alert(this, "Share", ex.Message);
        }
    }

    private async Task Merge()
    {
        if (_active == null)
            return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Append PDF",
            AllowMultiple = false,
            FileTypeFilter = [PdfType()],
        });
        var path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (path == null)
            return;
        Run(() =>
        {
            var before = _active.Session.PageCount;
            _active.Session.Merge(path);
            RefreshAfterEdit(structureChanged: true);
            Note("Added " + (_active.Session.PageCount - before) + " pages.");
        });
    }

    private void Rotate()
    {
        if (_active == null)
            return;
        Run(() =>
        {
            _active.Session.RotateClockwise(_active.PageIndex);
            RefreshAfterEdit(structureChanged: false);
        });
    }

    private void DeletePage()
    {
        if (_active == null)
            return;
        if (!_active.Session.DeletePage(_active.PageIndex))
        {
            Note("A PDF needs at least one page.");
            return;
        }

        _active.PageIndex = Math.Min(_active.PageIndex, _active.Session.PageCount - 1);
        RefreshAfterEdit(structureChanged: true);
    }

    private void MoveCurrent(int direction)
    {
        if (_active == null)
            return;
        var target = _active.PageIndex + direction;
        if (target < 0 || target >= _active.Session.PageCount)
            return;
        Run(() =>
        {
            _active.Session.MovePage(_active.PageIndex, target);
            _active.PageIndex = target;
            RefreshAfterEdit(structureChanged: true);
        });
    }

    private void Undo()
    {
        if (_active?.Session.CanUndo != true)
            return;
        _active.Session.Undo();
        _active.SelectedField = null;
        RefreshAfterEdit(structureChanged: true);
    }

    private void Redo()
    {
        if (_active?.Session.CanRedo != true)
            return;
        _active.Session.Redo();
        _active.SelectedField = null;
        RefreshAfterEdit(structureChanged: true);
    }

    private void ZoomBy(double factor)
    {
        if (_active == null)
            return;
        var zoom = DisplayZoom();
        _active.FitWidth = false;
        _active.Zoom = Math.Clamp(zoom * factor, 0.25, 4);
        LayoutPage();
    }

    private void FitWidth()
    {
        if (_active == null)
            return;
        _active.FitWidth = true;
        LayoutPage();
    }

    private void ToggleFind(bool open)
    {
        _findOpen = open;
        FindBar.IsVisible = open;
        _findButton?.Classes.Set("on", open);
        if (open)
        {
            FindBox.Focus();
            FindBox.SelectAll();
        }
    }

    private void RunFind()
    {
        if (_active == null)
            return;
        _hits.Clear();
        _hits.AddRange(_active.Session.Search(FindBox.Text ?? ""));
        _hitIndex = 0;
        ShowHit();
    }

    private void StepFind(int direction)
    {
        if (_hits.Count == 0)
        {
            RunFind();
            return;
        }

        _hitIndex = (_hitIndex + direction + _hits.Count) % _hits.Count;
        ShowHit();
    }

    private void ShowHit()
    {
        if (_active == null)
            return;
        if (_hits.Count == 0)
        {
            FindCount.Text = "No matches";
            DrawOverlays();
            return;
        }

        var hit = _hits[_hitIndex];
        FindCount.Text = (_hitIndex + 1) + " of " + _hits.Count;
        if (hit.PageIndex != _active.PageIndex)
        {
            _active.PageIndex = hit.PageIndex;
            _suppress = true;
            Thumbs.SelectedIndex = hit.PageIndex;
            _suppress = false;
            RenderActive(force: false);
            LayoutPage();
        }
        else
        {
            DrawOverlays();
        }
    }

    private void UpdateChrome()
    {
        MarkTool();
        var document = _active;
        if (document == null)
        {
            DocTitle.Text = "";
            PageLabel.Text = "";
            DirtyMark.IsVisible = false;
            Title = "Swash";
            Note("");
            return;
        }

        DocTitle.Text = document.Session.FileName;
        PageLabel.Text = (document.PageIndex + 1) + " / " + document.Session.PageCount;
        DirtyMark.IsVisible = document.Session.IsDirty;
        Title = document.Session.FileName + (document.Session.IsDirty ? " — Unsaved" : "") + " — Swash";
        Note("");
    }

    private void NoteSaved()
    {
        if (_active == null)
            return;
        DocTitle.Text = _active.Session.FileName;
        DirtyMark.IsVisible = false;
        Title = _active.Session.FileName + " — Swash";
        Note("Saved " + _active.Session.FileName);
    }

    private void Note(string text)
    {
        StatusText.Text = text;
        ToolTip.SetTip(StatusText, string.IsNullOrEmpty(text) ? null : text);
    }

    private string Hint() => _tool switch
    {
        EditorTool.Select => "Drag a text box to move it, or a handle to resize it. Click it to type. Click a note to read it. Click a checkbox to toggle it.",
        EditorTool.Highlight => "Drag across the words, the way you would select text.",
        EditorTool.Note => "Click where the note should sit. Click an existing note to edit it.",
        EditorTool.Draw => "Draw. Width is " + (int)_inkWidth + " pt.",
        EditorTool.Sign => "Click a signature field, or drag a box, then sign.",
        EditorTool.TextField => "Drag a text box. It opens so you can type, and the arrow tool comes back.",
        EditorTool.Checkbox => "Click or drag to add a checkbox.",
        EditorTool.SignatureField => "Drag a signature box.",
        _ => "",
    };

    private PdfFieldInfo? SelectedInfo()
    {
        var document = _active;
        if (document?.SelectedField == null)
            return null;
        var match = document.Session.Fields(document.PageIndex)
            .FirstOrDefault(field => field.Name == document.SelectedField);
        return string.IsNullOrEmpty(match.Name) ? null : match;
    }

    private void ClearSelection()
    {
        if (_active != null)
            _active.SelectedField = null;
    }

    private bool TryBeginBoxGesture()
    {
        var document = _active;
        if (document == null)
            return false;

        var selected = SelectedInfo();
        if (selected?.Kind == PdfFieldKind.Text)
        {
            var handle = HitHandle(ToVisual(selected.Value.Bounds), _press);
            if (handle >= 0)
            {
                _boxGesture = BoxGesture.Resize;
                _boxHandle = handle;
                _boxStart = selected.Value.Bounds;
                _boxField = selected.Value.Name;
                _boxPreview = selected.Value.Bounds;
                return true;
            }
        }

        var pdf = ToPdf(_press);
        var hit = document.Session.Fields(document.PageIndex).LastOrDefault(field =>
            field.Kind == PdfFieldKind.Text && field.Bounds.Contains(pdf));
        if (string.IsNullOrEmpty(hit.Name))
            return false;

        document.SelectedField = hit.Name;
        AdoptFieldStyle(hit);
        _boxGesture = BoxGesture.Move;
        _boxHandle = -1;
        _boxStart = hit.Bounds;
        _boxAnchor = pdf;
        _boxField = hit.Name;
        _boxPreview = hit.Bounds;
        MarkTool();
        DrawOverlays();
        return true;
    }

    private static int HitHandle(Rect visual, Point point)
    {
        var handles = HandlePoints(visual);
        for (var index = 0; index < handles.Length; index++)
        {
            var handle = handles[index];
            if (Math.Abs(point.X - handle.X) <= 7 && Math.Abs(point.Y - handle.Y) <= 7)
                return index;
        }

        return -1;
    }

    private void UpdateBoxPreview(Point position)
    {
        var document = _active;
        if (document == null)
            return;

        var media = document.Session.MediaBox(document.PageIndex);
        if (_boxGesture == BoxGesture.Move)
        {
            var now = ToPdf(position);
            var next = new PdfRect(
                _boxStart.X + (now.X - _boxAnchor.X),
                _boxStart.Y + (now.Y - _boxAnchor.Y),
                _boxStart.Width,
                _boxStart.Height);
            _boxPreview = Clamp(next, media);
        }
        else
        {
            var visual = ToVisual(_boxStart);
            var left = visual.X;
            var top = visual.Y;
            var right = visual.Right;
            var bottom = visual.Bottom;
            switch (_boxHandle)
            {
                case 0:
                    left = position.X;
                    top = position.Y;
                    break;
                case 1:
                    top = position.Y;
                    break;
                case 2:
                    right = position.X;
                    top = position.Y;
                    break;
                case 3:
                    right = position.X;
                    break;
                case 4:
                    right = position.X;
                    bottom = position.Y;
                    break;
                case 5:
                    bottom = position.Y;
                    break;
                case 6:
                    left = position.X;
                    bottom = position.Y;
                    break;
                default:
                    left = position.X;
                    break;
            }

            if (right < left)
                (left, right) = (right, left);
            if (bottom < top)
                (top, bottom) = (bottom, top);
            if (right - left < 16)
                right = left + 16;
            if (bottom - top < 12)
                bottom = top + 12;

            var pdf = PdfCoords.VisualRectToPdf(
                media,
                document.Session.RotationDegrees(document.PageIndex),
                left,
                top,
                right - left,
                bottom - top,
                Math.Max(1, PageCanvas.Bounds.Width),
                Math.Max(1, PageCanvas.Bounds.Height));
            _boxPreview = Clamp(pdf, media);
        }

        DrawOverlays();
    }

    private void FinishBoxGesture(bool small)
    {
        var gesture = _boxGesture;
        var preview = _boxPreview;
        var name = _boxField;
        _boxGesture = BoxGesture.None;
        _boxPreview = null;
        _boxField = null;
        var document = _active;
        if (document == null || string.IsNullOrEmpty(name))
            return;

        if (gesture == BoxGesture.Move && small)
        {
            var info = document.Session.Fields(document.PageIndex).FirstOrDefault(field => field.Name == name);
            if (!string.IsNullOrEmpty(info.Name))
                BeginEdit(info);
            UpdateChrome();
            return;
        }

        if (preview == null)
            return;

        document.Session.SetFieldBounds(name, preview.Value);
        RefreshAfterEdit(structureChanged: false);
    }

    private PdfPoint ToPdf(Point visual)
    {
        var document = _active ?? throw new InvalidOperationException();
        return PdfCoords.VisualToPdf(
            document.Session.MediaBox(document.PageIndex),
            document.Session.RotationDegrees(document.PageIndex),
            visual.X,
            visual.Y,
            Math.Max(1, PageCanvas.Bounds.Width),
            Math.Max(1, PageCanvas.Bounds.Height));
    }

    private Rect ToVisual(PdfRect rect)
    {
        var document = _active ?? throw new InvalidOperationException();
        var width = Math.Max(1, PageCanvas.Bounds.Width);
        var height = Math.Max(1, PageCanvas.Bounds.Height);
        var media = document.Session.MediaBox(document.PageIndex);
        var rotation = document.Session.RotationDegrees(document.PageIndex);
        var a = PdfCoords.PdfToVisual(media, rotation, new PdfPoint(rect.X, rect.Y), width, height);
        var b = PdfCoords.PdfToVisual(media, rotation, new PdfPoint(rect.Right, rect.Top), width, height);
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new Rect(x, y, Math.Max(1, Math.Abs(b.X - a.X)), Math.Max(1, Math.Abs(b.Y - a.Y)));
    }

    private static PdfRect RectFrom(PdfPoint a, PdfPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static PdfRect DefaultRect(PdfPoint anchor, double width, double height, PdfRect media)
    {
        var x = Math.Clamp(anchor.X - width / 2, media.X, Math.Max(media.X, media.Right - width));
        var y = Math.Clamp(anchor.Y - height / 2, media.Y, Math.Max(media.Y, media.Top - height));
        return new PdfRect(x, y, Math.Min(width, media.Width), Math.Min(height, media.Height));
    }

    private static PdfRect Clamp(PdfRect rect, PdfRect media)
    {
        var width = Math.Clamp(rect.Width, 1, media.Width);
        var height = Math.Clamp(rect.Height, 1, media.Height);
        var x = Math.Clamp(rect.X, media.X, media.Right - width);
        var y = Math.Clamp(rect.Y, media.Y, media.Top - height);
        return new PdfRect(x, y, width, height);
    }

    private static double Distance(Point a, Point b)
    {
        var x = a.X - b.X;
        var y = a.Y - b.Y;
        return Math.Sqrt(x * x + y * y);
    }

    private static bool Same(Rgb a, Rgb b) =>
        Math.Abs(a.R - b.R) < 0.02 && Math.Abs(a.G - b.G) < 0.02 && Math.Abs(a.B - b.B) < 0.02;

    private static bool SamePath(string? left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static FilePickerFileType PdfType() => new("PDF") { Patterns = ["*.pdf"] };

    private static byte Byte(double channel) => (byte)Math.Clamp(Math.Round(channel * 255), 0, 255);

    private static SolidColorBrush Brush(string hex) => new(Color.Parse(hex));

    private void Run(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _ = Prompts.Alert(this, "Swash", ex.Message);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null)
            return;
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (path != null && path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                OpenPath(path);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var typing = e.Source is TextBox;
        if (control && e.Key == Key.O)
        {
            _ = OpenFiles();
            e.Handled = true;
            return;
        }

        if (control && e.Key == Key.S)
        {
            SaveActive();
            e.Handled = true;
            return;
        }

        if (control && e.Key == Key.P)
        {
            _ = PrintActive();
            e.Handled = true;
            return;
        }

        if (control && e.Key == Key.F)
        {
            ToggleFind(true);
            e.Handled = true;
            return;
        }

        if (!typing && control && e.Key == Key.Z && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            Undo();
            e.Handled = true;
            return;
        }

        if (!typing && control && (e.Key == Key.Y || (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Shift))))
        {
            Redo();
            e.Handled = true;
            return;
        }

        if (!typing && (e.Key == Key.OemPlus || e.Key == Key.Add))
        {
            ZoomBy(1.2);
            e.Handled = true;
            return;
        }

        if (!typing && (e.Key == Key.OemMinus || e.Key == Key.Subtract))
        {
            ZoomBy(1 / 1.2);
            e.Handled = true;
            return;
        }

        if (!typing && (e.Key == Key.PageDown || e.Key == Key.Right))
        {
            MovePage(1);
            e.Handled = true;
            return;
        }

        if (!typing && (e.Key == Key.PageUp || e.Key == Key.Left))
        {
            MovePage(-1);
            e.Handled = true;
        }
    }

    private void MovePage(int direction)
    {
        if (_active == null)
            return;
        var next = Math.Clamp(_active.PageIndex + direction, 0, _active.Session.PageCount - 1);
        if (next == _active.PageIndex)
            return;
        _active.PageIndex = next;
        _suppress = true;
        Thumbs.SelectedIndex = next;
        _suppress = false;
        RenderActive(force: false);
        LayoutPage();
        UpdateChrome();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (_closing)
        {
            foreach (var document in _documents)
            {
                document.ReleaseImages();
                document.Session.Dispose();
            }

            return;
        }

        if (_documents.All(document => !document.Session.IsDirty))
        {
            foreach (var document in _documents)
            {
                document.ReleaseImages();
                document.Session.Dispose();
            }

            return;
        }

        e.Cancel = true;
        var choice = await Prompts.Choose(this, "Save changes?", "Save open documents before quitting?", "Save", "Don't save", "Cancel");
        if (choice is null or "Cancel")
            return;
        if (choice == "Save")
        {
            foreach (var document in _documents.Where(document => document.Session.IsDirty))
                document.Session.Save();
        }

        _closing = true;
        Close();
    }
}
