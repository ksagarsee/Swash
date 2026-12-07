# How Swash is put together

Swash is a .NET 8 app. `Swash.Core` edits and renders PDFs and has no UI. `Swash.App` is the Avalonia window. Tests cover the core, not the window.

The PDF library is Aspose.PDF.FOSS. Leave it on that package. The commercial Aspose.PDF package is a different license, and `Avalonia.Controls.PdfViewer` needs an Avalonia Pro license.

## Page numbers and coordinates

`PdfSession` page indexes are 0-based. Aspose page numbers are 1-based. `PageAt` is the only place that converts.

PDF user space starts at the bottom-left of the page. The rendered image starts at the top-left. `PdfCoords` converts between them. Rotation is clockwise and only 0, 90, 180, or 270. Pointer tools go through `PdfCoords` instead of assuming the page is upright.

`VisualSize` swaps width and height at 90 and 270, because that is the page the reader sees.

## Rendering

`RenderPage` uses `PngDevice` and clamps the DPI to 36–288. The window asks for a sharper image when the zoom changes by a meaningful step, and it keeps the last bitmap until then.

Fit width is the default. The zoom is the viewport, minus a small inset, divided by the visual page width. It stays between 25% and 400%.

## Undo

Every edit goes through `Mutate`. That method writes the whole PDF to a byte snapshot first, runs the change, and reloads the snapshot if the change throws. Undo and redo swap those snapshots. The stack holds 30. Page objects are not safe to keep and roll back, so do not add a second undo path that stores them.

## Highlight

A highlight follows the words, in reading order. Glyphs are grouped into lines. Each end of the drag has to land near a line, or the drag adds nothing and does not take an undo step. The mark is a highlight annotation at opacity 0.45. It is not a rectangle painted over whatever happens to sit inside a box.

## Ink

Ink is appended to the page content as a stroked path. It is not an ink annotation. `PngDevice` does not paint those, so an annotation would vanish in the window, in print, and in a shared copy.

Some PDFs leave a scale or a flip in effect at the end of the content stream. `EnsurePageSpace` walks the operators, closes an open `q` if it can, or wraps the stream in `q`/`Q` once, so the new stroke is in page space. It will not keep wrapping. Unmatched restores stop after 32.

Round caps and joins are on. Widths are 1, 2, 4, and 8. The default is black at 2 pt.

## Notes and fields

Notes are text annotations. They can be opened, edited, and deleted. A note that arrived without a name gets a legacy id so it can still be found.

Text fields and checkboxes also get a square annotation named `SwashFieldBorder`. The page renderer does not paint AcroForm widgets, so without that border the field is invisible. After `SetTextValue`, the renderer does paint the glyphs. Moving a field moves the border whose rectangle still matches the field's old box.

The default field color is the palette black `(0.07, 0.07, 0.08)` at 12 pt.

A signature field is a read-only field plus a dashed box labeled Sign. Placing a signature stamps a PNG with `ImageStamp`, letterboxed in the rectangle so the art stays upright. The stem of a test mark stays on the left and the foot stays along the bottom. Signing removes the field and the dashed box. This is an image on the page, not a cryptographic signature.

`PngCodec` encodes and decodes PNG bytes itself. Signature art stays off `System.Drawing`, which is not usable on macOS under this target.

## Print and share

Print calls the Windows system dialog (`PrintDlgExW`) and draws each chosen page scaled to the paper. The process is per-monitor DPI aware. The dialog itself is shown with GDI-scaled unaware DPI, because otherwise the common-control labels lose the letters after their accelerators. Print is compiled everywhere and runs only when `OperatingSystem.IsWindows()` is true.

Share writes a temp PDF of the current document, including unsaved edits, and invokes the shell verb whose name is Share once the ampersand is removed. The COM objects from that call stay referenced until the next share, or Windows drops the sheet early. If the shell has no Share verb, the file is shown in Explorer instead.

## One window

The first process owns a named mutex and listens on a same-user pipe. A later launch sends its PDF paths down the pipe and exits before Avalonia starts, so a second window never appears. The listener posts the open onto the UI thread. It does not wait on that thread, or a slow open can deadlock the pipe. An empty message just brings the existing window forward.

On Windows the mutex is `Local\Swash.SingleInstance` and the pipe is `Swash.Open`.

## The page on the desk

Portrait pages keep a wide margin on both sides. The margins shrink together when the window is too narrow, and they do not go below 16 DIP.

Landscape pages leave 76 DIP on the left and 16 on the right. The tool pill sits in that left strip, on the desk, and the sheet uses the rest of the window. The top inset is 8 DIP and the bottom inset is 64, which clears the footer.

## Saved data

Recent files and the remembered signature live in `%APPDATA%\Swash` on Windows. On macOS this project uses `~/Library/Application Support/Swash-Windows` so it does not write into the native Mac app's folder.
