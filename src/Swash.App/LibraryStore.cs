using System.Text.Json;

namespace Swash.App;

/// <summary>One recent file. Paths are stored as the user opened them.</summary>
public sealed class LibraryEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public int PageCount { get; set; }
    public DateTimeOffset LastOpened { get; set; }
}

/// <summary>
/// Recent files and the saved signature. On macOS this stays out of the native Swash folder.
/// </summary>
public sealed class LibraryStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly List<LibraryEntry> _entries = [];

    public LibraryStore()
    {
        Directory.CreateDirectory(Root);
        try
        {
            if (!File.Exists(LibraryPath))
                return;
            var loaded = JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(LibraryPath), Json);
            if (loaded != null)
                _entries.AddRange(loaded.Where(entry => !string.IsNullOrWhiteSpace(entry.Path)));
        }
        catch (JsonException)
        {
            _entries.Clear();
        }
        catch (IOException)
        {
            _entries.Clear();
        }
    }

    public IReadOnlyList<LibraryEntry> Entries => _entries;

    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        OperatingSystem.IsWindows() ? "Swash" : "Swash-Windows");

    private static string LibraryPath => Path.Combine(Root, "library.json");

    private static string SignaturePath => Path.Combine(Root, "signature.png");

    public void Remember(string path, int pageCount)
    {
        var full = Path.GetFullPath(path);
        _entries.RemoveAll(entry => Same(entry.Path, full));
        _entries.Insert(0, new LibraryEntry
        {
            Path = full,
            Name = Path.GetFileNameWithoutExtension(full),
            PageCount = pageCount,
            LastOpened = DateTimeOffset.Now,
        });
        if (_entries.Count > 40)
            _entries.RemoveRange(40, _entries.Count - 40);
        Save();
    }

    public void Forget(string path)
    {
        _entries.RemoveAll(entry => Same(entry.Path, path));
        Save();
    }

    public byte[]? ReadSignature()
    {
        try
        {
            return File.Exists(SignaturePath) ? File.ReadAllBytes(SignaturePath) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void WriteSignature(byte[] png)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllBytes(SignaturePath, png);
    }

    private void Save()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(LibraryPath, JsonSerializer.Serialize(_entries, Json));
    }

    private static bool Same(string left, string right) =>
        string.Equals(
            left,
            right,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
