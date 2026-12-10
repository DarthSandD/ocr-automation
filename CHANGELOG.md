# Changelog

## v2.7.0 (2026-12-09)

Dark mode toggle, from Darren's review of the v2.6.0 screenshot ("too plain white, add also the dark mode toggle").

- **Dark mode toggle in the header**: a Dark/Light button next to the status pill switches the whole window between the light Apple theme and a dark theme (dark canvas #1C1C1E, dark cards #2C2C2E, blue accent #0A84FF), with no restart. The capture sheet stays white in both modes, so the document still reads as a document.
- **Choice remembered**: the theme is saved to %LocalAppData%\OcrAutomation\settings.json and reapplied on launch. `--dark` / `--light` flags override it for one launch without rewriting the saved choice.
- **How it works**: the theme is split into two palette dictionaries (LightTheme.xaml, DarkTheme.xaml, same keys) plus one shared styles file (ThemeStyles.xaml); every brush reference is a DynamicResource, so swapping the merged palette dictionary repaints the live window.
- **Smoke proves the toggle live**: the UIA smoke script clicks the toggle in the running app, so the final screenshot shows the dark theme with OCR and exports still green.

## v2.6.0 (2026-12-09)

Richer, smoother UI on the same light Apple base, from Darren's review of the v2.5.0 screenshot ("just lacks elements, make it more rich in visual and smooth").

- **Step rail with done states**: the 3-step bar now lifts off the canvas with a soft shadow, steps are joined by a track line and chevron, and each circle turns green with a check once its step is done (captured, read, exported). Run OCR and Export TIFF stay disabled until a capture exists, so the rail reads as a real sequence.
- **Header with a scan mark**: blue rounded square with a scan-frame glyph, title plus the subtitle "Capture, read, export to CAD", and a live status dot next to the status pill (green ready, amber working).
- **Live captions, all real data**: Capture shows its pixel size, Text shows a confidence chip ("91% confidence") and a word-count footer, Log shows its entry count. Confidence moved out of the header into the Text pane, next to the text it describes.
- **Capture as a sheet**: the image sits on a white sheet with a soft shadow inside a grey well, so it reads as a document instead of a hole in the page.
- **Smooth**: the window fades in on load, and the More panel fades in when opened.

## v2.5.0 (2026-12-09)

Apple-style UI refresh, and the three fixes from Darren's review of the v2.4.0 screenshot.

- **Apple design**: light theme throughout, light grey canvas (#F5F5F7), white cards, system blue (#0071E3) accent, 14px card corners, Segoe UI Variable, sentence-case labels, numbered step circles in the 3-step bar. The old navy/amber dark theme is gone.
- **Bigger capture preview**: the Capture pane is now 1.6x the Text pane, and its inner background is white instead of black, so the capture fills the pane instead of sitting small in a black box.
- **Rules pane hides when empty**: it collapses and Capture/Text expand into its space. Root cause also fixed, in two parts: `sample_mappings.json` is now bundled in the published build (it never was), and the loader now deserialises case-insensitively. The file is camelCase (`rules`, `name`, `type`, `value`) while the model is PascalCase, and the default case-sensitive setting silently loaded 0 rules on every build. The sample file's `actionType`/`actionValue` fields are renamed to the `type`/`value` the code and README actually use. A new unit test loads the real sample file and asserts 7 rules.
- **Taller log**: 190px instead of 150px, in a taller 880px window, so log lines are no longer cut off at the bottom.
- **Empty states**: Capture and Text panes now say what to do next ("No capture yet...", "No text yet...") instead of showing blank boxes.

## v2.4.0 (2026-12-04)

Snip-to-text workflow and raster-to-vector export.

- **Snip & Extract Text**: one action selects a screen region, runs OCR, and copies the text to the clipboard — the same flow as Windows Snipping Tool text extraction, but the result lands in the app's TEXT notepad automatically
- **Paste Image**: grabs an image from the clipboard (e.g. Win+Shift+S) and extracts its text
- **Auto OCR** toggle (on by default): capture, import, and PDF page renders run OCR automatically and copy text to the clipboard
- **Export SVG / Export DXF**: traces the current raster into vector paths. DXF is AutoCAD R12 with closed POLYLINE entities (readable by AutoCAD, LibreCAD, QCAD, MicroStation); SVG is for review/editing
- Vectorizer uses Otsu thresholding and Douglas-Peucker simplification; DXF coordinates are Y-flipped for CAD
- UI layout fix: CAD RASTER bar no longer overlays the selector row

## v2.3.0 (2026-12-02)

CAD-ready TIFF export.

- New **Export TIFF** button and **CAD RASTER** bar: pixel format and DPI selectors, plus an **All pages** option for PDFs
- Three modes: 8-bit grayscale (LZW), 24-bit RGB (LZW), 1-bit black-and-white (CCITT Group 4)
- TIFF 6.0 tags written for AutoCAD `IMAGEATTACH`: no alpha channel, per-mode photometric, and X/Y resolution tags so sheets insert at true scale — also suits MicroStation and Civil 3D
- PDF **All pages** writes one file per page, so each sheet attaches to its own drawing layer
- Tests read the written files back and assert the tags AutoCAD depends on, including a pixel round-trip and multi-page directory checks

Verified: CI build and test green on `windows-latest`; published win-x64 artifact produced.

## v2.2 (2026-09-10)

File → CAD-grade raster import.

- New **Import** button: PDF and image files (PDF/PNG/JPG/BMP/TIFF)
- PDFs rasterize at 150/300/600 DPI via Pdfium (PDFtoImage engine) — 300 DPI default, detail suitable for AutoCAD/MicroStation raster attach
- Page navigation (‹ Page X / N ›) appears when a PDF is loaded; changing DPI re-renders live
- Imported raster feeds everything: Run OCR, To Rows, Save Raster (lossless PNG), automation rules
- Regression test renders a real PDF at 300 DPI and asserts CAD-usable dimensions

Verified: tests 14 passed / 1 skipped; live UI shows Import + DPI 300 + nav slot.

## v2.1 (2026-09-10)

Sleek dark minimalist UI (navy/yellow), same features.

- ModernTheme.xaml: dark slate cards, amber primaries, ghost secondaries, dark ComboBox/DataGrid/log
- Header with status + confidence pills; CAPTURE / TEXT / RULES cards
- Target dropdown ToString fix (real titles, never type names)
- csproj version stamped 2.0.0+, single-file officially retired in code + docs

## v2.0.0 (2026-09-10)

Fixed the core complaint: the app captured pixels but returned no text.

- Screen-safe preprocessing by default (adaptive threshold + sharpening off for screenshots, small captures auto-upscaled for Tesseract)
- Dual-path OCR: runs raw + preprocessed, keeps the better result, logs the winner
- Tesseract PageSegMode Auto; broken Windows-Media-OCR stub no longer hijacks engine selection
- Empty-result hint in the log when nothing is recognized
- Engine init errors surfaced in the log with inner-cause chain (this is how the single-file issue was diagnosed)
- New **To Rows** button: OCR text cleaned into notepad rows
- New **Save Raster** button: capture saved as timestamped PNG in Pictures/OcrAutomation
- Single-file publishing disabled (Tesseract 5.2.0 native loader incompatible); `publish-loose/` is the official build
- Regression test: preprocessed screenshot must still recognize text
- UIA automation scripts under `tools/` (refresh / capture+OCR / log / rows+raster)

Verified live: Refresh 9 windows, Notepad capture, OCR 90% / 1581 chars, 20 rows, 44KB PNG. Build 0 warnings, tests 13 passed / 1 skipped.

## v1.1 (2026-09-09)

- Save-rules validation blocks bad saves with a clear message
- 5 new MappingServiceTests
- Build 0 warnings, tests 12 passed / 1 skipped
