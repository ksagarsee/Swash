using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Swash.App;

/// <summary>A finished signature pad: the PNG, and whether to keep it for next time.</summary>
public readonly record struct SignatureChoice(byte[] Png, bool Remember);

/// <summary>Note editor result. Delete is true when the user removed the note.</summary>
public readonly record struct NoteDraft(string Text, bool Delete);

/// <summary>Small modal prompts owned by the document window.</summary>
public static class Prompts
{
    public static Task Alert(Window owner, string title, string message) =>
        Choose(owner, title, message, "OK");

    public static async Task<string?> Choose(Window owner, string title, string message, params string[] options)
    {
        string? chosen = null;
        var window = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Paper,
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0),
        };
        foreach (var option in options)
        {
            var button = new Button { Content = option, MinWidth = 88, IsDefault = option == options[0] };
            var captured = option;
            button.Click += (_, _) =>
            {
                chosen = captured;
                window.Close();
            };
            buttons.Children.Add(button);
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Ink },
                buttons,
            },
        };
        await window.ShowDialog(owner);
        return chosen;
    }

    public static async Task<NoteDraft?> AskNote(Window owner, string? existing)
    {
        NoteDraft? result = null;
        var editing = existing != null;
        var box = new TextBox
        {
            AcceptsReturn = true,
            Height = 120,
            TextWrapping = TextWrapping.Wrap,
            Text = existing ?? "",
        };
        var window = new Window
        {
            Title = editing ? "Note" : "New note",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = Paper,
        };
        var save = new Button { Content = editing ? "Save" : "Add note", IsDefault = true, MinWidth = 96 };
        var cancel = new Button { Content = "Cancel", MinWidth = 88 };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        if (editing)
        {
            var delete = new Button { Content = "Delete", MinWidth = 88 };
            delete.Click += (_, _) =>
            {
                result = new NoteDraft("", true);
                window.Close();
            };
            buttons.Children.Add(delete);
        }

        save.Click += (_, _) =>
        {
            var text = box.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                if (editing)
                    result = new NoteDraft("", true);
                window.Close();
                return;
            }

            result = new NoteDraft(text, false);
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = editing ? "Note" : "New note", FontWeight = FontWeight.SemiBold },
                box,
                buttons,
            },
        };
        await window.ShowDialog(owner);
        return result;
    }

    public static async Task<SignatureChoice?> AskSignature(Window owner, byte[]? saved)
    {
        var window = new SignatureWindow(saved);
        await window.ShowDialog(owner);
        return window.Choice;
    }

    private static readonly SolidColorBrush Paper = new(Color.Parse("#F6F1E6"));
    private static readonly SolidColorBrush Ink = new(Color.Parse("#141416"));
}

sealed class SignatureWindow : Window
{
    private readonly List<List<Point>> _strokes = [];
    private List<Point>? _current;
    private readonly Canvas _canvas;
    private readonly CheckBox _remember;
    private readonly Image? _savedImage;

    public SignatureChoice? Choice { get; private set; }

    public SignatureWindow(byte[]? saved)
    {
        Title = "Sign";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        Background = new SolidColorBrush(Color.Parse("#F6F1E6"));

        _canvas = new Canvas
        {
            Width = 580,
            Height = 200,
            Background = Brushes.White,
            Cursor = new Cursor(StandardCursorType.Cross),
        };
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerMoved += OnMoved;
        _canvas.PointerReleased += OnReleased;

        _remember = new CheckBox { Content = "Remember this signature", IsChecked = true };
        var place = new Button { Content = "Place signature", IsDefault = true, MinWidth = 120 };
        var clear = new Button { Content = "Clear", MinWidth = 72 };
        var cancel = new Button { Content = "Cancel", MinWidth = 80 };
        place.Click += (_, _) => Place(saved);
        clear.Click += (_, _) => Clear();
        cancel.Click += (_, _) => Close();

        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
        stack.Children.Add(new TextBlock
        {
            Text = "Draw your signature",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
        });
        if (saved is { Length: > 0 })
        {
            _savedImage = new Image
            {
                Height = 64,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                Source = new Bitmap(new MemoryStream(saved)),
            };
            var useSaved = new Button { Content = "Use saved signature" };
            useSaved.Click += (_, _) =>
            {
                Choice = new SignatureChoice(saved, false);
                Close();
            };
            stack.Children.Add(_savedImage);
            stack.Children.Add(useSaved);
        }

        stack.Children.Add(new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#D7CBB6")),
            BorderThickness = new Thickness(1),
            Child = _canvas,
        });
        stack.Children.Add(_remember);
        stack.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { clear, cancel, place },
        });
        Content = stack;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
            return;
        _current = [e.GetPosition(_canvas)];
        _strokes.Add(_current);
        if (_savedImage != null)
            _savedImage.IsVisible = false;
        e.Pointer.Capture(_canvas);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_current == null || !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed)
            return;
        var point = e.GetPosition(_canvas);
        var last = _current[^1];
        if (Math.Sqrt(Math.Pow(point.X - last.X, 2) + Math.Pow(point.Y - last.Y, 2)) < 1.4)
            return;
        _current.Add(point);
        Redraw();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _current = null;
        e.Pointer.Capture(null);
        Redraw();
    }

    private void Redraw()
    {
        _canvas.Children.Clear();
        foreach (var stroke in _strokes)
        {
            var line = new Avalonia.Controls.Shapes.Polyline
            {
                Stroke = Brushes.Black,
                StrokeThickness = 2.4,
                StrokeJoin = PenLineJoin.Round,
                StrokeLineCap = PenLineCap.Round,
                Points = new Points(stroke),
            };
            _canvas.Children.Add(line);
        }
    }

    private void Clear()
    {
        _strokes.Clear();
        _canvas.Children.Clear();
        if (_savedImage != null)
            _savedImage.IsVisible = true;
    }

    private async void Place(byte[]? saved)
    {
        if (_strokes.Count == 0 || _strokes.All(stroke => stroke.Count == 0))
        {
            if (saved is { Length: > 0 })
            {
                Choice = new SignatureChoice(saved, false);
                Close();
                return;
            }

            await Prompts.Alert(this, "Sign", "Draw a signature first.");
            return;
        }

        var png = SignatureRaster.Draw(_strokes, 580, 200, 2.3);
        Choice = new SignatureChoice(png, _remember.IsChecked == true);
        Close();
    }
}
