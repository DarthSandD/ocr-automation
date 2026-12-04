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
# Exit: 0 ok | 1 no proc/window | 2 missing button | 3 no new tiff | 4 gdi fail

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
  foreach ($ct in @([System.Windows.Automation.ControlType]::ListItem, [System.Windows.Automation.ControlType]::Text)) {
    $els = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
      (New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ct)))
    foreach ($e in $els) {
      try {
        $n = $e.Current.Name
        if (-not [string]::IsNullOrWhiteSpace($n)) {
          [void]$sb.AppendLine(("{0}|{1}" -f $ct.ProgrammaticName, $n))
        }
      } catch {}
    }
  }
  $sb.ToString() | Out-File -FilePath $path -Encoding utf8
  Say "DUMP:$path"
}

$outDir = Join-Path $env:USERPROFILE "Pictures\OcrAutomation"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$before = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
Say ("OUTDIR:{0} BEFORE:{1}" -f $outDir, $before.Count)

$target = $null
$ok = $true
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

$ok = (Try-Btn "Export TIFF") -and $ok
Start-Sleep -Seconds 8

# Vector export (v2.4+). Non-fatal: older builds have no DXF button.
$null = Try-Btn "Export DXF"
Start-Sleep -Seconds 5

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
