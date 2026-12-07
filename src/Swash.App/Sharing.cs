using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Swash;

namespace Swash.App;

/// <summary>
/// Hands the current document to Windows Share. The export includes unsaved edits.
/// The shell verb is matched with the ampersand removed, because the menu name is localized.
/// COM objects from the last share stay alive until the next one.
/// </summary>
public static class Sharing
{
    /// <summary>Writes a temp copy under %TEMP%\Swash and returns that path.</summary>
    public static string Export(PdfSession session)
    {
        var root = Path.Combine(Path.GetTempPath(), "Swash");
        Directory.CreateDirectory(root);
        foreach (var previous in Directory.EnumerateDirectories(root))
        {
            try
            {
                Directory.Delete(previous, true);
            }
            catch (IOException)
            {
            }
        }

        var folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var name = string.IsNullOrWhiteSpace(session.FileName) ? "Document.pdf" : session.FileName;
        var file = Path.Combine(folder, name);
        session.SaveCopy(file);
        return file;
    }

    /// <summary>Selects the file in Explorer, or reveals it in Finder on a Mac.</summary>
    public static void Reveal(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "/select,\"" + file + "\"",
                UseShellExecute = true,
            });
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "open",
                ArgumentList = { "-R", file },
            });
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = file,
            UseShellExecute = true,
        });
    }

    private static readonly List<object> HeldShareObjects = [];

    /// <summary>Invokes the Share verb. Returns false when this machine has no such verb.</summary>
    public static bool OfferToShare(string file)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(file))
            return false;
        return OfferToShareOnWindows(file);
    }

    [SupportedOSPlatform("windows")]
    private static bool OfferToShareOnWindows(string file)
    {
        string directory;
        string name;
        try
        {
            var full = Path.GetFullPath(file);
            directory = Path.GetDirectoryName(full) ?? "";
            name = Path.GetFileName(full);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        if (directory.Length == 0 || name.Length == 0)
            return false;

        ReleaseHeld();
        object? shell = null;
        object? folder = null;
        object? item = null;
        object? verbs = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null)
                return false;
            shell = Activator.CreateInstance(shellType);
            if (shell == null)
                return false;

            const BindingFlags call = BindingFlags.InvokeMethod | BindingFlags.Instance | BindingFlags.Public;
            const BindingFlags read = BindingFlags.GetProperty | BindingFlags.Instance | BindingFlags.Public;
            folder = shellType.InvokeMember("NameSpace", call, null, shell, [directory]);
            if (folder == null)
                return false;
            item = folder.GetType().InvokeMember("ParseName", call, null, folder, [name]);
            if (item == null)
                return false;
            verbs = item.GetType().InvokeMember("Verbs", call, null, item, null);
            if (verbs == null)
                return false;

            var count = Convert.ToInt32(verbs.GetType().InvokeMember("Count", read, null, verbs, null), System.Globalization.CultureInfo.InvariantCulture);
            for (var index = 0; index < count; index++)
            {
                object? verb = null;
                try
                {
                    verb = verbs.GetType().InvokeMember("Item", call, null, verbs, [index]);
                    if (verb == null)
                        continue;
                    var raw = verb.GetType().InvokeMember("Name", read, null, verb, null) as string ?? "";
                    var normalized = raw.Replace("&", "", StringComparison.Ordinal);
                    if (!string.Equals(normalized, "Share", StringComparison.OrdinalIgnoreCase))
                        continue;
                    verb.GetType().InvokeMember("DoIt", call, null, verb, null);
                    // The share window is created asynchronously. Releasing these objects
                    // here dismisses it before it can appear.
                    Hold(shell);
                    Hold(folder);
                    Hold(item);
                    Hold(verbs);
                    Hold(verb);
                    shell = null;
                    folder = null;
                    item = null;
                    verbs = null;
                    verb = null;
                    return true;
                }
                finally
                {
                    ReleaseCom(verb);
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or TargetInvocationException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            ReleaseCom(verbs);
            ReleaseCom(item);
            ReleaseCom(folder);
            ReleaseCom(shell);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void Hold(object? com)
    {
        if (com != null && Marshal.IsComObject(com))
            HeldShareObjects.Add(com);
    }

    [SupportedOSPlatform("windows")]
    private static void ReleaseHeld()
    {
        foreach (var com in HeldShareObjects)
        {
            try
            {
                Marshal.ReleaseComObject(com);
            }
            catch (InvalidComObjectException)
            {
            }
        }

        HeldShareObjects.Clear();
    }

    [SupportedOSPlatform("windows")]
    private static void ReleaseCom(object? com)
    {
        if (com != null && Marshal.IsComObject(com))
            Marshal.ReleaseComObject(com);
    }
}
