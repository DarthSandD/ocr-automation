param(
  [string]$DiagDir = "smoke",
  [switch]$SkipCapture
)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

# End-to-end smoke for Export TIFF on a Windows desktop (including hosted CI).
# Expects OcrAutomation.exe already running. Never exits early: it always dumps
# the app's UIA log and the output directory so a failure is diagnosable.
#
# Exit: 0 ok | 1 no proc/window | 2 missing button | 3 no new tiff | 4 gdi fail | 5 ocr text not found

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $DiagDir | Out-Null
function Say($m) { Write-Host $m }

$proc = Get-Process OcrAutomation -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Say "NO_PROC"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
if (-not $win) { Say "NO_WINDOW"; exit 1 }
Say ("WINDOW:{0}" -f $win.Current.Name)

function Find-Btn($name) {
  $c = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $name)
  return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}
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

function Test-OcrText {
  # Poll the UI dump until the recognised text shows up, or time out.
  # The smoke capture reads "OCR AUTOMATION SMOKE TARGET 123", so the
  # TEXT pane and the log must contain SMOKE TARGET 123. This is the proof
  # that OCR actually ran and read, not just that a picture was loaded.
  for ($i = 0; $i -lt 30; $i++) {
    Dump-Ui
    $dump = Join-Path $DiagDir "ui-dump.txt"
    if (Test-Path $dump) {
      $hit = Select-String -Path $dump -Pattern "SMOKE TARGET 123" -SimpleMatch -Quiet
      if ($hit) { Say "OCR_OK:SMOKE TARGET 123 found in UI"; return $true }
    }
    Start-Sleep -Seconds 2
  }
  Say "OCR_FAIL:SMOKE TARGET 123 not found in UI after 60s"
  return $false
}

$outDir = Join-Path $env:USERPROFILE "Pictures\OcrAutomation"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$before = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
Say ("OUTDIR:{0} BEFORE:{1}" -f $outDir, $before.Count)

$target = $null
$ok = $true
# The secondary tools (Refresh, Capture Window, Export DXF) now live under
# More, so open it first. The 3-step bar (Snip, Run OCR, Export TIFF) is
# always visible and needs no More click.
$ok = (Try-Btn "More") -and $ok
Start-Sleep -Seconds 1
if (-not $SkipCapture) {
  # Hosted runners often have no capturable user windows, or mark them elevated.
  # Create a plain WinForms window in a separate process as a stable target.
  $target = Start-Process powershell -PassThru -ArgumentList @(
    '-NoProfile','-STA','-Command',
    "Add-Type -AssemblyName System.Windows.Forms; Add-Type -AssemblyName System.Drawing; $f=New-Object System.Windows.Forms.Form; $f.Text='OCR_SMOKE_TARGET'; $f.Size=New-Object System.Drawing.Size(640,360); $f.StartPosition='CenterScreen'; $f.BackColor=[System.Drawing.Color]::White; $l=New-Object System.Windows.Forms.Label; $l.Text='OCR AUTOMATION SMOKE TARGET 123'; $l.Font=New-Object System.Drawing.Font('Arial',24); $l.AutoSize=$true; $l.Location=New-Object System.Drawing.Point(40,120); $f.Controls.Add($l); $f.TopMost=$true; $f.ShowDialog() | Out-Null"
  )
  Start-Sleep -Seconds 3
  $ok = (Try-Btn "Refresh") -and $ok
  Start-Sleep -Seconds 3
  $ok = (Try-Btn "Capture Window") -and $ok
  Start-Sleep -Seconds 5
}

# Prove OCR actually works: run it on the loaded capture and check the
# recognised text says SMOKE TARGET 123. This must pass before any export,
# otherwise the screenshot only proves a picture was loaded, not read.
$ok = (Try-Btn "Run OCR") -and $ok
if (-not (Test-OcrText)) { Dump-Ui; exit 5 }

$ok = (Try-Btn "Export TIFF") -and $ok
Start-Sleep -Seconds 8

# Vector export (v2.4+). Non-fatal: older builds have no DXF button.
$null = Try-Btn "Export DXF"
Start-Sleep -Seconds 5

# Close More again, so the final screenshot shows the default view: just
# the 3-step bar, no secondary panel. Non-fatal if the click misses.
$null = Try-Btn "More"
Start-Sleep -Seconds 1

# v2.7: prove the dark-mode toggle works in the live app, then leave the
# window dark so the final screenshot shows the dark theme. Non-fatal if
# the click misses: the screenshot still shows light mode, but the log
# flags DARK_TOGGLE_MISSING so a reviewer can tell the toggle was never
# exercised. The button's UIA name is "Dark mode" (AutomationProperties).
if (-not (Try-Btn "Dark mode")) { Say "DARK_TOGGLE_MISSING" }
Start-Sleep -Seconds 1

Dump-Ui
Get-ChildItem $outDir -ErrorAction SilentlyContinue |
  Format-Table Name, Length, LastWriteTime -AutoSize |
  Out-String | Out-File -FilePath (Join-Path $DiagDir "outdir.txt") -Encoding utf8

if ($target -and -not $target.HasExited) { Stop-Process -Id $target.Id -Force -ErrorAction SilentlyContinue }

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
Say "SMOKE_OK"
