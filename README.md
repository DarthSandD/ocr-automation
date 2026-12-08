# OCR Automation v2.4.0

> Offline Windows OCR: capture a window or a region, read the text, and turn it into rows, images, or CAD-ready vectors. It does not watch in the background and it installs no global hooks.
> **[Download v2.4.0 for Windows](https://github.com/DarthSandD/ocr-automation/releases/latest)** (portable ZIP, no install, no admin)

![OCR Automation hero](screenshots/ocr-automation-hero.webp)

![OCR Automation v2.4 dark UI with snip-to-text and SVG/DXF export](screenshots/v2.4-ui-smoke.png)

## Quick start

No SDK needed. Launch `publish-loose/OcrAutomation.exe` (self-contained, official build), then:

1. Click **Snip & Extract Text** and drag a region, like Snipping Tool. OCR runs at once, the text goes to the clipboard and shows in the TEXT pane.
2. Or **Paste Image** to read an image already on the clipboard (Win+Shift+S, then paste here).
3. Or **Import File** for a PDF or image, or **Capture Window** for a whole window. PDFs render at 150, 300, or 600 DPI with page navigation.
4. Click **To Rows** to clean the text into notepad rows, **Save PNG** to save the capture, or **Copy Text**.
5. Click **Export TIFF** for a CAD-ready raster, or **Export SVG / Export DXF** to trace the raster into editable vector paths (see *Vector export* below).
6. Click **Automate** to run the matching rules from `sample_mappings.json`.

**Auto OCR** is on by default: it runs after any capture or import and copies the result to the clipboard.

Tesseract English data is bundled and extracted beside the executable on first start. Only Tesseract is used. The Windows Media OCR entry is a non-functional stub and is never selected.

## What you need

- Windows 10/11
- .NET 8 SDK (to build from source)
- Tesseract language data in `assets/tessdata/` (for example `eng.traineddata`)

To automate elevated windows such as Task Manager or Device Manager, run this app as Administrator. Windows UIPI blocks automation of elevated targets otherwise.

## Automation key tokens

Keystroke and SetText values take ordinary Unicode text plus tokens such as `{ENTER}`, `{TAB}`, `{ESC}`, `{BACKSPACE}`, `{DELETE}`, `{LEFT}`, `{RIGHT}`, `{UP}`, `{DOWN}`, `{HOME}`, `{END}`, `{PAGEUP}`, `{PAGEDOWN}`, `{F1}` to `{F12}`, or combinations such as `{CTRL+Z}`. Invalid tokens are rejected instead of silently sending partial input.

Automation only starts when you press **Run Automation**. Mouse clicks cannot be automatically undone; keyboard and text undo sends Ctrl+Z to the focused target.

## Mapping files

Use **Load Rules** and **Save Rules** to manage JSON rules. Saving creates missing parent directories. Keep writable rules outside a protected install directory when running from `Program Files`.

```json
{
  "rules": [
    { "name": "Click OK", "enabled": true, "pattern": "OK", "actions": [{ "type": "Keystroke", "value": "{ENTER}" }] }
  ]
}
```

## CAD TIFF export

**Export TIFF** writes the current capture, imported image, or PDF page as a TIFF 6.0 raster built for AutoCAD `IMAGEATTACH` (also MicroStation and Civil 3D). Choose a pixel format and DPI in the **CAD RASTER** bar:

- **Grayscale 8-bit, LZW**: the default, and the most reliable for AutoCAD.
- **24-bit RGB, LZW**: for colour drawings and shaded photos.
- **1-bit, CCITT Group 4**: the smallest file, sharpest line work.

Files carry no alpha channel, a correct photometric tag, and an X/Y resolution tag, so a 300 DPI sheet inserts at true scale: a 3000 px wide sheet lands 10 inches wide. With a PDF open, tick **All pages** to export one file per page, for attaching to separate drawing layers. Files go to `Pictures\OcrAutomation`.

## Vector export (raster to SVG / DXF)

**Export SVG** and **Export DXF** trace the current capture, imported image, or PDF page into closed polylines:

- **DXF** is AutoCAD R12 ASCII (`POLYLINE` / `VERTEX` / `SEQEND`, closed flag, layer `VECTOR`), so AutoCAD, LibreCAD, QCAD, MicroStation, and Civil 3D open it without a translator. Y is flipped for CAD's Y-up axis.
- **SVG** is a path per contour, useful for review and for editors that import paths.

This is contour tracing, not symbol recognition: ink outlines become editable polylines, but text stays as outlines (run OCR for text) and arcs arrive as short segments. Threshold is Otsu by default; simplification is Douglas-Peucker at 1.5 px.

## Limitations

Protected and secure-desktop content, minimized windows, GPU surfaces, and some elevated applications cannot be captured by ordinary Win32 APIs. DPI scaling and multi-monitor capture are supported on a best-effort basis. If a capture comes back black or empty, restore the target window and retry with a visible, non-elevated window.

## Build and run

```powershell
dotnet restore OcrAutomation.sln
dotnet build OcrAutomation.sln -c Release
dotnet test OcrAutomation.sln -c Release
dotnet publish src/OcrAutomation/OcrAutomation.csproj -c Release -r win-x64 --self-contained true -o publish-loose
```

Do NOT publish with `-p:PublishSingleFile=true`. Tesseract 5.2.0's native loader resolves libraries through `Assembly.Location`, which is empty in single-file bundles, so the OCR engine never starts. `publish-loose/` is the official build (verified: 90% OCR, against an engine-dead single-file build).

Test the published executable from the output directory, not only from the source tree. UIA smoke scripts live in `tools/` (`uia_refresh.ps1`, `uia_capture_ocr.ps1`, `uia_log.ps1`, `uia_rows_raster.ps1`).

## Troubleshooting

- **OCR returns no text**: make sure the target window is visible and not minimized. v2 runs OCR on raw and preprocessed images and keeps the winner; an empty result now logs hints.
- **Capture is black**: the window may be running at a different DPI. Use Region capture.
- **Automation blocked**: the target window is elevated. Run this app as Administrator.
- **"No OCR engine"**: the old single-file `publish/` build cannot start Tesseract. Use `publish-loose/OcrAutomation.exe`. The log now prints the init error detail.
