Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing

# End-to-end smoke for Export TIFF on a Windows desktop (including hosted CI).
# Launches nothing — expects OcrAutomation.exe to already be running. It:
#   1) Refreshes the window list
#   2) Captures a window (the app auto-picks the first non-elevated window)
#   3) Clicks Export TIFF
#   4) Asserts a new .tif landed in Pictures\OcrAutomation and GDI+ can decode it
#
# Exit codes: 0 ok, 1 no process, 2 missing button, 3 no new tiff, 4 gdi decode fail

$ErrorActionPreference = "Stop"
$proc = Get-Process OcrAutomation -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Output "NO_PROC"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
if (-not $win) { Write-Output "NO_WINDOW"; exit 1 }

function Find-Btn($name) {
  $c = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $name)
  return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}
function Invoke-Btn($name) {
  $b = Find-Btn $name
  if (-not $b) { Write-Output "NO_BUTTON:$name"; return $false }
  $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  Write-Output "INVOKED:$name"
  return $true
}

$outDir = Join-Path $env:USERPROFILE "Pictures\OcrAutomation"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$before = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)

# Hosted runners often have no obvious user windows. Open Notepad so the app
# has a stable, non-elevated capture target that isn't itself.
$note = Start-Process notepad -PassThru -ErrorAction SilentlyContinue
Start-Sleep -Seconds 2

if (-not (Invoke-Btn "Refresh")) { exit 2 }
Start-Sleep -Seconds 3
if (-not (Invoke-Btn "Capture Window")) { exit 2 }
Start-Sleep -Seconds 5
if (-not (Invoke-Btn "Export TIFF")) { exit 2 }
Start-Sleep -Seconds 8

if ($note -and -not $note.HasExited) { Stop-Process -Id $note.Id -Force -ErrorAction SilentlyContinue }

$after = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
$new = @($after | Where-Object { $before -notcontains $_.FullName })
if ($new.Count -eq 0) { Write-Output "NO_NEW_TIFF"; exit 3 }

$f = $new[0]
Write-Output ("NEW_TIFF:{0}" -f $f.FullName)
Write-Output ("SIZE:{0}" -f $f.Length)

try {
  $img = [System.Drawing.Image]::FromFile($f.FullName)
  Write-Output ("GDI_OK:{0}x{1} {2}" -f $img.Width, $img.Height, $img.PixelFormat)
  $img.Dispose()
} catch {
  Write-Output ("GDI_FAIL:{0}" -f $_.Exception.Message)
  exit 4
}

# Dump log lines mentioning TIFF/export/error for the artifact.
$texts = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
foreach ($t in $texts) {
  try {
    $n = $t.Current.Name
    if ($n -match "TIFF|tif|IMAGEATTACH|Export|Error exporting") { Write-Output ("LOG:{0}" -f $n) }
  } catch {}
}
Write-Output "SMOKE_OK"
