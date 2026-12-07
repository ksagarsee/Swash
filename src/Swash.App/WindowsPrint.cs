using System.Drawing;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Swash;

namespace Swash.App;

/// <summary>
/// Prints through the Windows print dialog. The app is per-monitor DPI aware, but the
/// dialog is shown with GDI-scaled unaware DPI so the common-control labels keep their
/// accelerator letters. Compiled on every OS, and it runs only on Windows.
/// </summary>
public static class WindowsPrint
{
    private const uint PdAllPages = 0x00000000;
    private const uint PdPageNums = 0x00000002;
    private const uint PdNoSelection = 0x00000004;
    private const uint PdCollate = 0x00000010;
    private const uint PdReturnDc = 0x00000100;
    private const uint PdUseDevModeCopiesAndCollate = 0x00040000;
    private const uint PdDisablePrintToFile = 0x00080000;
    private const uint PdNoCurrentPage = 0x00800000;
    private const uint PdResultPrint = 1;
    private const uint StartPageGeneral = 0xFFFFFFFF;
    private const uint Gptr = 0x0040;
    private const int MaxPageRanges = 32;

    /// <summary>Shows the system print dialog and prints the chosen pages. Returns false if the user cancels or this is not Windows.</summary>
    public static bool Print(PdfSession session, IntPtr ownerHwnd)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        return PrintWithSystemDialog(session, ownerHwnd);
    }

    [SupportedOSPlatform("windows")]
    private static bool PrintWithSystemDialog(PdfSession session, IntPtr ownerHwnd)
    {
        if (session.PageCount < 1)
            return false;

        EnsurePrintDialogLayout();
        using var document = new PrintDocument();
        document.DocumentName = session.FileName;

        var pages = ShowPrintDialog(document, ownerHwnd, session.PageCount);
        if (pages == null || pages.Count == 0)
            return false;

        var cursor = 0;
        document.QueryPageSettings += (_, args) =>
        {
            if (cursor >= pages.Count)
                return;
            var pageIndex = pages[cursor];
            var media = session.MediaBox(pageIndex);
            var (width, height) = PdfCoords.VisualSize(media, session.RotationDegrees(pageIndex));
            args.PageSettings.Landscape = width > height;
        };
        document.PrintPage += (_, args) =>
        {
            DrawPage(session, pages[cursor], args);
            cursor++;
            args.HasMorePages = cursor < pages.Count;
        };
        document.Print();
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static void DrawPage(PdfSession session, int pageIndex, PrintPageEventArgs args)
    {
        var png = session.RenderPage(pageIndex, 144);
        using var stream = new MemoryStream(png);
        using var image = new Bitmap(stream);
        var bounds = args.MarginBounds;
        var scale = Math.Min(bounds.Width / (float)image.Width, bounds.Height / (float)image.Height);
        var drawWidth = image.Width * scale;
        var drawHeight = image.Height * scale;
        var x = bounds.Left + (bounds.Width - drawWidth) / 2f;
        var y = bounds.Top + (bounds.Height - drawHeight) / 2f;
        args.Graphics?.DrawImage(image, x, y, drawWidth, drawHeight);
    }

    [SupportedOSPlatform("windows")]
    private static List<int>? ShowPrintDialog(PrintDocument document, IntPtr ownerHwnd, int pageCount)
    {
        var rangeBytes = (nuint)(MaxPageRanges * Marshal.SizeOf<PRINTPAGERANGE>());
        var pageRanges = GlobalAlloc(Gptr, rangeBytes);
        if (pageRanges == IntPtr.Zero)
            throw new InvalidOperationException("GlobalAlloc failed for the print page-range buffer.");

        var dialog = new PRINTDLGEXW
        {
            lStructSize = (uint)Marshal.SizeOf<PRINTDLGEXW>(),
            hwndOwner = ownerHwnd,
            Flags = PdAllPages
                | PdNoSelection
                | PdNoCurrentPage
                | PdUseDevModeCopiesAndCollate
                | PdCollate
                | PdDisablePrintToFile
                | PdReturnDc,
            nMaxPageRanges = MaxPageRanges,
            lpPageRanges = pageRanges,
            nMinPage = 1,
            nMaxPage = (uint)pageCount,
            nStartPage = StartPageGeneral,
        };

        var ownsDc = false;
        try
        {
            try
            {
                dialog.hDevMode = document.PrinterSettings.GetHdevmode();
            }
            catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception)
            {
                dialog.hDevMode = IntPtr.Zero;
            }

            try
            {
                dialog.hDevNames = document.PrinterSettings.GetHdevnames();
            }
            catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception)
            {
                dialog.hDevNames = IntPtr.Zero;
            }

            EnsureCommonControls();
            var hr = ShowPrintDialogEx(ref dialog);
            ownsDc = hr == 0;
            if (hr != 0)
                throw new InvalidOperationException($"PrintDlgExW failed with HRESULT 0x{(uint)hr:X8}.");
            if (dialog.dwResultAction != PdResultPrint)
                return null;

            var settings = document.PrinterSettings;
            settings.SetHdevmode(dialog.hDevMode);
            settings.SetHdevnames(dialog.hDevNames);
            // CopyToHdevmode writes paper back over the job DEVMODE, so keep the dialog's paper.
            document.DefaultPageSettings.SetHdevmode(dialog.hDevMode);
            ApplyCopies(settings, dialog);
            return PagesFor(pageCount, dialog);
        }
        finally
        {
            if (ownsDc && dialog.hDC != IntPtr.Zero)
                DeleteDC(dialog.hDC);
            if (dialog.hDevMode != IntPtr.Zero)
                GlobalFree(dialog.hDevMode);
            if (dialog.hDevNames != IntPtr.Zero)
                GlobalFree(dialog.hDevNames);
            GlobalFree(pageRanges);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyCopies(PrinterSettings settings, PRINTDLGEXW dialog)
    {
        // dmCopies is already on PrinterSettings when the driver kept PD_USEDEVMODECOPIESANDCOLLATE.
        // nCopies is the app's count only after the dialog clears that flag. Do not apply both.
        if ((dialog.Flags & PdUseDevModeCopiesAndCollate) != 0)
            return;
        if (settings.Copies == 1 && dialog.nCopies > 1)
            settings.Copies = (short)Math.Min(dialog.nCopies, (uint)short.MaxValue);
        settings.Collate = (dialog.Flags & PdCollate) != 0;
    }

    private static List<int> PagesFor(int pageCount, PRINTDLGEXW dialog)
    {
        var pages = new List<int>();
        if ((dialog.Flags & PdPageNums) == 0 || dialog.nPageRanges == 0 || dialog.lpPageRanges == IntPtr.Zero)
        {
            for (var index = 0; index < pageCount; index++)
                pages.Add(index);
            return pages;
        }

        var count = (int)Math.Min(dialog.nPageRanges, dialog.nMaxPageRanges);
        var rangeSize = Marshal.SizeOf<PRINTPAGERANGE>();
        for (var i = 0; i < count; i++)
        {
            var range = Marshal.PtrToStructure<PRINTPAGERANGE>(dialog.lpPageRanges + (i * rangeSize));
            var from = range.nFromPage;
            var to = range.nToPage;
            if (from > to)
                (from, to) = (to, from);
            if (to < 1 || from > (uint)pageCount)
                continue;
            if (from < 1)
                from = 1;
            if (to > (uint)pageCount)
                to = (uint)pageCount;
            for (var page = from; page <= to; page++)
                pages.Add((int)page - 1);
        }

        return pages;
    }

    private static bool _commonControlsReady;
    private static readonly IntPtr UnawareGdiScaled = new(-5);

    [SupportedOSPlatform("windows")]
    private static void EnsureCommonControls()
    {
        if (_commonControlsReady)
            return;
        var init = new INITCOMMONCONTROLSEX
        {
            dwSize = Marshal.SizeOf<INITCOMMONCONTROLSEX>(),
            dwICC = 0x00004000 | 0x000000FF,
        };
        InitCommonControlsEx(ref init);
        _commonControlsReady = true;
    }

    [SupportedOSPlatform("windows")]
    private static int ShowPrintDialogEx(ref PRINTDLGEXW dialog)
    {
        // Per-monitor v2 leaves the print dialog's accelerators as literal "&" characters.
        var previous = SetThreadDpiAwarenessContext(UnawareGdiScaled);
        try
        {
            return PrintDlgExW(ref dialog);
        }
        finally
        {
            if (previous != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previous);
        }
    }

    private static void EnsurePrintDialogLayout()
    {
        var actual = Marshal.SizeOf<PRINTDLGEXW>();
        var expected = IntPtr.Size == 8 ? 136 : 84;
        if (actual != expected)
        {
            throw new InvalidOperationException(
                $"PRINTDLGEXW size is {actual} bytes; Win32 PrintDlgExW expects {expected}.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INITCOMMONCONTROLSEX
    {
        public int dwSize;
        public int dwICC;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTPAGERANGE
    {
        public uint nFromPage;
        public uint nToPage;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTDLGEXW
    {
        public uint lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hDevMode;
        public IntPtr hDevNames;
        public IntPtr hDC;
        public uint Flags;
        public uint Flags2;
        public uint ExclusionFlags;
        public uint nPageRanges;
        public uint nMaxPageRanges;
        public IntPtr lpPageRanges;
        public uint nMinPage;
        public uint nMaxPage;
        public uint nCopies;
        public IntPtr hInstance;
        public IntPtr lpPrintTemplateName;
        public IntPtr lpCallback;
        public uint nPropertyPages;
        public IntPtr lphPropertyPages;
        public uint nStartPage;
        public uint dwResultAction;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PrintDlgExW(ref PRINTDLGEXW dialog);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern bool InitCommonControlsEx(ref INITCOMMONCONTROLSEX init);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GlobalFree(IntPtr handle);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern bool DeleteDC(IntPtr hdc);
}
