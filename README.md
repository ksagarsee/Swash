This was made with Grok Build.

# Swash

Swash is a small PDF reader for Windows. Open a document, mark it up, print it, and share a copy. Opening another PDF adds a tab in the window you already have.

Portrait pages sit in the middle of the desk with wide margins. Landscape drawings use the width of the window. The tools stay in a pill at the left.

![A letter, with the tools beside the page](docs/screenshots/letter.png)

![A landscape sheet using the window](docs/screenshots/sheet.png)

## Install

Download [Swash-Windows.zip](https://github.com/ksagarsee/Swash/releases/latest) from the latest release. Unzip it and run `win-x64\Swash.exe`.

The zip is the whole app, including the .NET runtime. Keep those files next to `Swash.exe`. You do not need a separate .NET install.

The app is unsigned. Windows SmartScreen may say it protected your PC. Choose **More info**, then **Run anyway**.

To make Swash the app that opens when you double-click a PDF, right-click a PDF, choose **Open with**, and pick `Swash.exe`.

## What you can do

- Read, search, rotate, reorder, delete, and merge pages.
- Highlight by dragging across the words. The mark follows the text.
- Add a note, then open it later to edit or delete it.
- Draw ink in the color and width you pick. The stroke stays where you put it.
- Add a text field, a checkbox, or a signature field. Move and resize them with the arrow.
- Sign on the pad. The signature is stamped upright on the page.
- Print with the Windows print dialog.
- Share a copy, including edits you have not saved yet.

Select uses the arrow. Highlight uses the I-beam. The other tools use the crosshair. Double-click a text field to type. Click a checkbox to toggle it.

| Key | Action |
| --- | --- |
| Ctrl+O | Open |
| Ctrl+S | Save |
| Ctrl+F | Find |
| Ctrl+P | Print |
| Ctrl+Z | Undo |
| Ctrl+Y or Ctrl+Shift+Z | Redo |
| + or - | Zoom |
| Left or Right | Previous or next page |

You can also drop a PDF onto the window.

## Build

Install the .NET 8 SDK, then from this folder:

```
dotnet test
dotnet run --project src/Swash.App
```

`dotnet test` runs on Windows and on macOS. It covers highlights, notes, ink, text fields, checkboxes, signature orientation, page edits, search, and undo.

Publish a self-contained 64-bit Windows app:

```
dotnet publish src/Swash.App/Swash.App.csproj -c Release -r win-x64 --self-contained true -o dist/win-x64 -p:PublishTrimmed=false -p:PublishSingleFile=false
```

Zip the `dist/win-x64` folder to hand someone the app. Do not turn on trimming or single-file publish. Avalonia and the PDF library both break under those.

The project targets `net8.0`, not `net8.0-windows`, so the same sources build on a Mac. Printing is compiled in and runs only on Windows.

## Project layout

| Path | What it owns |
| --- | --- |
| `src/Swash.Core` | Open, save, render, annotations, fields, signatures, page edits, search, and undo. No UI. |
| `src/Swash.App` | The Avalonia window, print, and share. |
| `tests/Swash.Core.Tests` | xUnit tests for `Swash.Core`. |
| `docs/architecture.md` | How edits, coordinates, print, share, and the single window work. |

`Swash.Core` references Aspose.PDF.FOSS 26.11.0, which is MIT. Do not switch it to the commercial Aspose.PDF package.

Recent files and the remembered signature are stored per machine, in `%APPDATA%\Swash` on Windows.

## License

[MIT](LICENSE).
