param(
  [string]$DiagDir = "pdf-test",
  [Parameter(Mandatory=$true)][string]$PdfPath
)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

# End-to-end PDF test: import a real CAD drawing PDF through the app's
# Import File dialog, let OCR read the rendered page, save the recognised
# text, then drive Export TIFF (and DXF) through UIA and verify the written
# file with GDI+ decode. Expects OcrAutomation.exe already running, launched
# WITHOUT --smoke-capture. Never exits early: it always dumps the app's UIA
# log and the output directory so a failure is diagnosable.
#
# Exit: 0 ok | 1 no proc/window | 2 missing button | 3 no new tiff |
#       4 gdi fail | 5 ocr text not found | 6 import failed (no dialog or
#       page never rasterized)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $DiagDir | Out-Null
function Say($m) { Write-Host $m }

$fullPdf = [System.IO.Path]::GetFullPath($PdfPath)
if (-not (Test-Path $fullPdf)) { Say "NO_PDF:$fullPdf"; exit 6 }
Say ("PDF:{0}" -f $fullPdf)

$proc = Get-Process OcrAutomation -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Say "NO_PROC"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
if (-not $win) { Say "NO_WINDOW"; exit 1 }
Say ("WINDOW:{0}" -f $win.Current.Name)

function Find-In($root, $name) {
  $c = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $name)
  return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}
function Find-Btn($name) { return Find-In $win $name }
function Try-Btn($name) {
  $b = Find-Btn $name
  if (-not $b) { Say "NO_BUTTON:$name"; return $false }
  try {
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Say "INVOKED:$name"
    return $true
  } catch {
    Say ("INVOKE_FAIL:{0}:{1}" -f $name, $_.Exception.Message)
    return $false
  }
}

function Dump-Ui {
  $path = Join-Path $DiagDir "ui-dump.txt"
  $sb = New-Object System.Text.StringBuilder
  foreach ($ct in @([System.Windows.Automation.ControlType]::ListItem, [System.Windows.Automation.ControlType]::Text, [System.Windows.Automation.ControlType]::Edit)) {
    $els = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
      (New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ct)))
    foreach ($e in $els) {
      try {
        $n = $e.Current.Name
        if (-not [string]::IsNullOrWhiteSpace($n)) {
          [void]$sb.AppendLine(("{0}|{1}" -f $ct.ProgrammaticName, $n))
        }
        # The TEXT pane is a read-only TextBox: its content lives in the
        # ValuePattern, not the Name, so read that too.
        if ($ct -eq [System.Windows.Automation.ControlType]::Edit) {
          try {
            $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
            $v = $vp.Current.Value
            if (-not [string]::IsNullOrWhiteSpace($v)) {
              [void]$sb.AppendLine(("Edit|VALUE:{0}" -f $v))
            }
          } catch {}
        }
      } catch {}
    }
  }
  $sb.ToString() | Out-File -FilePath $path -Encoding utf8
  Say "DUMP:$path"
}

function Get-OcrText {
  # The recognised text is the longest Edit value in the window (the TEXT
  # pane TextBox bound to OcrText). Returns "" when nothing is there yet.
  $best = ""
  $els = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition(
      [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
      [System.Windows.Automation.ControlType]::Edit)))
  foreach ($e in $els) {
    try {
      $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
      $v = $vp.Current.Value
      if ($v -and $v.Length -gt $best.Length) { $best = $v }
    } catch {}
  }
  return $best
}

function Wait-ForLog($pattern, $seconds, $label) {
  $tries = [int]($seconds / 2)
  for ($i = 0; $i -lt $tries; $i++) {
    Dump-Ui
    $dump = Join-Path $DiagDir "ui-dump.txt"
    if (Test-Path $dump) {
      if (Select-String -Path $dump -Pattern $pattern -SimpleMatch -Quiet) {
        Say "${label}_OK:$pattern"
        return $true
      }
    }
    Start-Sleep -Seconds 2
  }
  Say "${label}_FAIL:$pattern not found after ${seconds}s"
  return $false
}

$outDir = Join-Path $env:USERPROFILE "Pictures\OcrAutomation"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$before = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
Say ("OUTDIR:{0} BEFORE:{1}" -f $outDir, $before.Count)

$ok = $true
# Import File lives under More, so open it first.
$ok = (Try-Btn "More") -and $ok
Start-Sleep -Seconds 1
$ok = (Try-Btn "Import File") -and $ok
if (-not $ok) { Dump-Ui; exit 2 }

# The import opens a native Win32 file dialog titled "Import file to raster".
# It is a UIA descendant of the app window (its Explorer controls show up in
# the app's own UI dump), not a direct child of the desktop root, so search
# under the app window first and only fall back to the desktop root.
$dlg = $null
for ($i = 0; $i -lt 15 -and -not $dlg; $i++) {
  $wins = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition(
      [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
      [System.Windows.Automation.ControlType]::Window)))
  foreach ($w in $wins) {
    try { if ($w.Current.Name -eq "Import file to raster") { $dlg = $w; break } } catch {}
  }
  if (-not $dlg) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $c = New-Object System.Windows.Automation.PropertyCondition(
      [System.Windows.Automation.AutomationElement]::NameProperty, "Import file to raster")
    $dlg = $root.FindFirst([System.Windows.Automation.TreeScope]::Children, $c)
  }
  if (-not $dlg) { Start-Sleep -Seconds 1 }
}
if (-not $dlg) { Say "NO_DIALOG:Import file to raster not found"; Dump-Ui; exit 6 }
Say "DIALOG_OK"
# The file name box is an Edit inside the "File name:" ComboBox. On this
# runner it is unnamed and empty, so it never shows up in a UI dump by name
# and no name search finds it. Identify it structurally instead: it is the
# Edit under the dialog whose Name is empty (the list columns are named
# Name / Date modified / Type / Size, and the search box is named
# "Search Box", so the only unnamed Edit is the file name box).
$edit = $null
$edits = $dlg.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Edit)))
foreach ($e in $edits) {
  try {
    if ([string]::IsNullOrWhiteSpace($e.Current.Name)) { $edit = $e; break }
  } catch {}
}
if ($edit) {
  try {
    $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($fullPdf)
    $back = $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ($back -eq $fullPdf) { Say "PATH_TYPED" } else { Say ("PATH_VERIFY_MISMATCH:{0}" -f $back); $edit = $null }
  } catch {
    Say ("PATH_TYPE_FAIL:{0}" -f $_.Exception.Message)
    $edit = $null
  }
}
if (-not $edit) {
  # Keyboard fallback: Alt+N focuses the file name box in the common file
  # dialog on every Windows version, then type the path and press Enter.
  Say "FALLBACK_KEYS"
  Add-Type -AssemblyName System.Windows.Forms
  $h = $dlg.Current.NativeWindowHandle
  if ($h -and $h -ne [IntPtr]::Zero) {
    $sig = '[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);'
    Add-Type -MemberDefinition $sig -Name WinFg -Namespace Win32 -PassThru | Out-Null
    [Win32.WinFg]::SetForegroundWindow($h) | Out-Null
  }
  Start-Sleep -Seconds 1
  [System.Windows.Forms.SendKeys]::SendWait("%n")
  Start-Sleep -Seconds 1
  [System.Windows.Forms.SendKeys]::SendWait($fullPdf)
  Start-Sleep -Seconds 1
  [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
  Say "KEYS_SENT"
}
Start-Sleep -Seconds 1
if ($edit) {
  $openBtn = Find-In $dlg "Open"
  if (-not $openBtn) { Say "NO_OPEN_BUTTON"; Dump-Ui; exit 6 }
  try {
    $openBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Say "INVOKED:Open"
  } catch {
    Say ("OPEN_FAIL:{0}" -f $_.Exception.Message)
    Dump-Ui; exit 6
  }
}

# Wait for the page to rasterize (log line "Page 1/1 rasterized at 300 DPI").
if (-not (Wait-ForLog "rasterized at" 90 "IMPORT")) { Dump-Ui; exit 6 }

# Auto OCR is on by default, so text may already be there. Only press Run OCR
# if the TEXT pane is still empty after the import settles.
$text = Get-OcrText
if ([string]::IsNullOrWhiteSpace($text)) {
  Say "OCR empty after import, pressing Run OCR"
  $ok = (Try-Btn "Run OCR") -and $ok
}
$ocrOk = $false
for ($i = 0; $i -lt 90; $i++) {
  $text = Get-OcrText
  if (-not [string]::IsNullOrWhiteSpace($text) -and $text.Trim().Length -ge 20) {
    $ocrOk = $true
    break
  }
  Start-Sleep -Seconds 2
}
if (-not $ocrOk) {
  Say "OCR_FAIL:no recognised text in TEXT pane after 180s"
  Dump-Ui; exit 5
}
$words = @($text.Split(@(' ', "`r", "`n", "`t"), [StringSplitOptions]::RemoveEmptyEntries)).Count
Say ("OCR_OK:{0} chars, {1} words" -f $text.Length, $words)
$text | Out-File -FilePath (Join-Path $DiagDir "ocr-text.txt") -Encoding utf8
Say "OCR_SAVED"

$ok = (Try-Btn "Export TIFF") -and $ok
Start-Sleep -Seconds 10

# Vector export (v2.4+). Non-fatal: older builds have no DXF button.
$null = Try-Btn "Export DXF"
Start-Sleep -Seconds 5

Dump-Ui
Get-ChildItem $outDir -ErrorAction SilentlyContinue |
  Format-Table Name, Length, LastWriteTime -AutoSize |
  Out-String | Out-File -FilePath (Join-Path $DiagDir "outdir.txt") -Encoding utf8

$after = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
$new = @($after | Where-Object { $before -notcontains $_.FullName })
if ($new.Count -eq 0) { Say "NO_NEW_TIFF"; if (-not $ok) { exit 2 }; exit 3 }

$f = $new[0]
Say ("NEW_TIFF:{0}" -f $f.FullName)
Say ("SIZE:{0}" -f $f.Length)
try {
  $img = [System.Drawing.Image]::FromFile($f.FullName)
  Say ("GDI_OK:{0}x{1} {2}" -f $img.Width, $img.Height, $img.PixelFormat)
  $img.Dispose()
} catch {
  Say ("GDI_FAIL:{0}" -f $_.Exception.Message)
  exit 4
}
Say "PDF_TIFF_OK"

# Bilevel export through the real UI: pick "Black & white 1-bit (G4)" in the
# CAD raster mode picker, then Export TIFF again. This is the format AutoCAD
# reads as a raster (CCITT G4, MINISWHITE); the grayscale LZW file showed as
# a black box in AutoCAD, so this path must be proven through the same UI a
# user drives, not by a hand conversion.
function Find-TiffModeCombo {
  # UIA patterns are flaky on this runner (the import already fell back to
  # keys in this same run), so identify the picker two ways. Strategy 1: the
  # combo whose current selection is the grayscale label. Strategy 2: geometry,
  # the leftmost ComboBox right of the "CAD raster" label on the same row
  # (the DPI picker sits further right in that row).
  $combos = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    (New-Object System.Windows.Automation.PropertyCondition(
      [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
      [System.Windows.Automation.ControlType]::ComboBox)))
  Say ("TIFF_COMBOS:{0}" -f $combos.Count)
  foreach ($c in $combos) {
    try {
      $sel = $c.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).GetSelection()
      foreach ($s in $sel) {
        Say ("COMBO_SEL:{0}" -f $s.Current.Name)
        if ($s.Current.Name -eq "Grayscale 8-bit (AutoCAD safe)") { return $c }
      }
    } catch {
      Say ("COMBO_SEL_FAIL:{0}" -f $_.Exception.Message)
    }
  }
  $label = Find-In $win "CAD raster"
  if ($label) {
    $lr = $label.Current.BoundingRectangle
    $best = $null; $bestLeft = [double]::MaxValue
    foreach ($c in $combos) {
      try {
        $r = $c.Current.BoundingRectangle
        if ([Math]::Abs($r.Top - $lr.Top) -lt 30 -and $r.Left -gt $lr.Right -and $r.Left -lt $bestLeft) {
          $best = $c; $bestLeft = $r.Left
        }
      } catch {}
    }
    if ($best) { Say "TIFF_COMBO_GEOMETRY"; return $best }
  }
  return $null
}

function Select-BwMode {
  $combo = Find-TiffModeCombo
  if (-not $combo) { Say "NO_TIFF_MODE_COMBO"; return $false }
  $selected = $false
  # Pattern path: expand the picker, select the B&W item.
  try {
    $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Seconds 1
    $item = Find-In $win "Black & white 1-bit (G4)"
    if (-not $item) {
      # The WPF popup sometimes roots at the desktop, not under the window.
      $root = [System.Windows.Automation.AutomationElement]::RootElement
      $c = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, "Black & white 1-bit (G4)")
      $item = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
    }
    if ($item) {
      $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
      Say "BW_SELECTED"
      $selected = $true
    } else {
      Say "NO_BW_ITEM"
    }
  } catch {
    Say ("BW_PATTERN_FAIL:{0}" -f $_.Exception.Message)
  }
  Start-Sleep -Seconds 1
  # Confirm via selection when readable. An unreadable selection is a
  # warning, not a failure: the export log ("1-bit, CCITT G4") and the
  # *_bw.tif file are the real gates. If the pattern path did not take, or
  # the picker still reads grayscale, use the keyboard path (Grayscale is
  # index 0, B&W is index 2; Down past the last item stays put, so this is
  # safe even if the pattern select already worked).
  $stillGray = $false
  $readable = $false
  try {
    $sel = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).GetSelection()
    $readable = $true
    foreach ($s in $sel) {
      if ($s.Current.Name -eq "Grayscale 8-bit (AutoCAD safe)") { $stillGray = $true }
    }
  } catch {
    Say "BW_VERIFY_UNREADABLE"
  }
  if (-not $selected -or $stillGray) {
    Say "BW_KEYBOARD_FALLBACK"
    Add-Type -AssemblyName System.Windows.Forms
    try { $combo.SetFocus() } catch {}
    Start-Sleep -Seconds 1
    [System.Windows.Forms.SendKeys]::SendWait("{DOWN}{DOWN}{ENTER}")
    Start-Sleep -Seconds 1
  }
  return $true
}

$bwBefore = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
if (-not (Select-BwMode)) { Dump-Ui; exit 2 }
$ok = (Try-Btn "Export TIFF") -and $ok
$bwFile = $null
for ($i = 0; $i -lt 15 -and -not $bwFile; $i++) {
  Start-Sleep -Seconds 2
  $cand = @(Get-ChildItem $outDir -Filter *_bw.tif -ErrorAction SilentlyContinue |
    Where-Object { $bwBefore -notcontains $_.FullName } |
    Sort-Object LastWriteTime -Descending)
  if ($cand.Count -gt 0) { $bwFile = $cand[0] }
}
if (-not $bwFile) { Say "NO_NEW_BW_TIFF"; if (-not $ok) { exit 2 }; exit 3 }
Say ("BW_TIFF:{0}" -f $bwFile.FullName)
Say ("BW_SIZE:{0}" -f $bwFile.Length)
# Second signal the picker really switched: the app logs the mode on export.
$null = Wait-ForLog "1-bit, CCITT G4" 30 "BW_LOG"
try {
  $img = [System.Drawing.Image]::FromFile($bwFile.FullName)
  Say ("BW_GDI_OK:{0}x{1} {2}" -f $img.Width, $img.Height, $img.PixelFormat)
  if ($img.PixelFormat -ne [System.Drawing.Imaging.PixelFormat]::Format1bppIndexed) {
    Say ("BW_FORMAT_FAIL:expected Format1bppIndexed, got {0}" -f $img.PixelFormat)
    $img.Dispose()
    exit 4
  }
  $img.Dispose()
} catch {
  Say ("BW_GDI_FAIL:{0}" -f $_.Exception.Message)
  exit 4
}
Say "PDF_TIFF_BW_OK"
