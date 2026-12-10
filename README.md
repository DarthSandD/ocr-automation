# OCR Automation

Offline Windows OCR, from screen to CAD. Snip a region, read the text, turn it into rows, images, or CAD-ready vectors. It does not watch in the background, and it installs no global hooks.

**[Download v2.4.0 for Windows](https://github.com/DarthSandD/ocr-automation/releases/latest)** — portable ZIP, no install, no admin.

![OCR Automation hero](screenshots/ocr-automation-hero.webp)

## Screenshots

![OCR Automation v2.7, latest real UI](screenshots/v2.7-ui-smoke.png)
*The latest real product shot, v2.7.0 on Windows: the dark UI with the 3-step flow (Capture, Read, Export to CAD), the Light/Dark toggle, the 7 default rules loaded and visible, OCR reading SMOKE TARGET 123 at 91 percent confidence in the text pane, and TIFF and DXF exported. Taken from the UI smoke run, 9 Dec 2026.*

![OCR Automation dark UI, empty state](screenshots/v2.1-dark-clean.png)
*The dark UI: Capture, Text, and Rules panes, before a capture.*

## What it does

| | |
| --- | --- |
| **Snip and read** | Drag a region like Snipping Tool, capture a whole window, paste an image, or import a PDF or image. Text is read at once, shown in the TEXT pane, and copied to the clipboard. |
| **Clean it up** | **To Rows** turns the text into notepad rows. **Save PNG** saves the capture, **Copy Text** copies it again. |
| **Take it to CAD** | **Export TIFF** makes a CAD-ready raster for AutoCAD `IMAGEATTACH`. **Export SVG** and **Export DXF** trace it into editable vector paths. |
| **Automate, on your say-so** | **Automate** runs matching rules from `sample_mappings.json`, only when you press **Run Automation**. |

Auto OCR is on by default: it runs after any capture or import and copies the result to the clipboard. Only Tesseract is used, with English data bundled and extracted beside the executable on first start. The Windows Media OCR entry is a non-functional stub and is never selected.

## Quick start

No SDK needed. Launch `publish-loose/OcrAutomation.exe` (self-contained, official build), then:

1. **Snip & Extract Text**, and drag a region. Or **Paste Image** for something already on the clipboard (Win+Shift+S, then paste here), **Import File** for a PDF or image, or **Capture Window** for a whole window. PDFs render at 150, 300, or 600 DPI, with page navigation.
2. **To Rows** to clean the text up, **Save PNG** to save the capture, or **Copy Text**.
3. **Export TIFF** for a CAD-ready raster, or **Export SVG / Export DXF** for vector paths. **Automate** runs your rules.

To automate elevated windows such as Task Manager or Device Manager, run the app as Administrator. Windows UIPI blocks automation of elevated targets otherwise.

## What you need

- Windows 10/11
- Tesseract language data in `assets/tessdata/` (for example `eng.traineddata`)
- .NET 8 SDK, only if you build from source

<details>
<summary><strong>Automation: rules and key tokens</strong></summary>

Use **Load Rules** and **Save Rules** to manage JSON rules. Saving creates missing parent directories. Keep writable rules outside a protected install directory when running from `Program Files`.

```json
{
  "rules": [
    { "name": "Click OK", "enabled": true, "pattern": "OK", "actions": [{ "type": "Keystroke", "value": "{ENTER}" }] }
  ]
}
```

Keystroke and SetText values take ordinary Unicode text plus tokens such as `{ENTER}`, `{TAB}`, `{ESC}`, `{BACKSPACE}`, `{DELETE}`, `{LEFT}`, `{RIGHT}`, `{UP}`, `{DOWN}`, `{HOME}`, `{END}`, `{PAGEUP}`, `{PAGEDOWN}`, `{F1}` to `{F12}`, or combinations such as `{CTRL+Z}`. Invalid tokens are rejected instead of silently sending partial input.

Automation only starts when you press **Run Automation**. Mouse clicks cannot be automatically undone; keyboard and text undo sends Ctrl+Z to the focused target.

</details>

<details>
<summary><strong>CAD TIFF export</strong></summary>

**Export TIFF** writes the current capture, imported image, or PDF page as a TIFF 6.0 raster built for AutoCAD `IMAGEATTACH` (also MicroStation and Civil 3D). Choose a pixel format and DPI in the **CAD RASTER** bar:

- **Grayscale 8-bit, LZW**: the default.
- **24-bit RGB, LZW**: for colour drawings and shaded photos.
- **1-bit, CCITT Group 4**: the smallest file, sharpest line work, and the format proven in AutoCAD: attached 10 Dec 2026, the white background turns invisible and only the linework shows. Grayscale LZW renders as a black box in AutoCAD's strict reader, so use Black & white for AutoCAD.

Files carry no alpha channel, a correct photometric tag, multi-strip layout (RowsPerStrip 256), and an X/Y resolution tag, so a 300 DPI sheet inserts at true scale: a 3000 px wide sheet lands 10 inches wide. With a PDF open, tick **All pages** to export one file per page, for attaching to separate drawing layers. Files go to `Pictures\OcrAutomation`.

Measured 10 Dec 2026: a CAD drawing reads 17 of 28 dimensions, and dense technical text reads 98.9 percent of words at 99.2 percent precision.

</details>

<details>
<summary><strong>Vector export (raster to SVG / DXF)</strong></summary>

**Export SVG** and **Export DXF** trace the current capture, imported image, or PDF page into closed polylines:

- **DXF** is AutoCAD R12 ASCII (`POLYLINE` / `VERTEX` / `SEQEND`, closed flag, layer `VECTOR`), so AutoCAD, LibreCAD, QCAD, MicroStation, and Civil 3D open it without a translator. Y is flipped for CAD's Y-up axis.
- **SVG** is a path per contour, useful for review and for editors that import paths.

This is contour tracing, not symbol recognition: ink outlines become editable polylines, but text stays as outlines (run OCR for text) and arcs arrive as short segments. Threshold is Otsu by default; simplification is Douglas-Peucker at 1.5 px.

</details>

<details>
<summary><strong>Limitations</strong></summary>

Protected and secure-desktop content, minimized windows, GPU surfaces, and some elevated applications cannot be captured by ordinary Win32 APIs. DPI scaling and multi-monitor capture are supported on a best-effort basis. If a capture comes back black or empty, restore the target window and retry with a visible, non-elevated window.

</details>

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

- **OCR returns no text**: make sure the target window is visible and not minimized. v2.7 runs several OCR passes (raw, preprocessed, sparse text) and merges the best lines, plus rotated passes when the first read is weak; an empty result now logs hints.
- **Capture is black**: the window may be running at a different DPI. Use Region capture.
- **Automation blocked**: the target window is elevated. Run this app as Administrator.
- **"No OCR engine"**: the old single-file `publish/` build cannot start Tesseract. Use `publish-loose/OcrAutomation.exe`. The log now prints the init error detail.
