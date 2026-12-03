Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

# Smoke test for the CAD TIFF export path. Run on Windows with OcrAutomation
# already open and a capture/PDF page loaded (use uia_capture_ocr.ps1 first,
# or Import a file in the UI).
#
# What it proves: the Export TIFF button invokes, the app writes a .tif under
# Pictures\OcrAutomation, and the log records the output path. It does NOT
# prove AutoCAD renders the raster — attach the written file with IMAGEATTACH
# for that.

$proc = Get-Process OcrAutomation -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $proc) { Write-Output "NO_PROC"; exit 1 }
$win = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)

function Find-ByName($name) {
  $c = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, $name)
  return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}

$outDir = Join-Path $env:USERPROFILE "Pictures\OcrAutomation"
$before = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)

$btn = Find-ByName "Export TIFF"
if (-not $btn) { Write-Output "NO_EXPORT_BUTTON"; exit 2 }
$btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
Write-Output "INVOKED_EXPORT_TIFF"
Start-Sleep -Seconds 5

$after = @(Get-ChildItem $outDir -Filter *.tif -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
$new = @($after | Where-Object { $before -notcontains $_.FullName })
if ($new.Count -eq 0) {
  Write-Output "NO_NEW_TIFF"
  exit 3
}
$new[0] | Format-Table Name, Length, LastWriteTime -AutoSize | Out-String | Write-Output

# Dump the lines that mention the written file so the path is visible even if
# the log scrolled.
$lists = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::List)))
foreach ($list in $lists) {
  try {
    $sp = $list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $sp.SetScrollPercent(-1, 100) | Out-Null
  } catch {}
}
Start-Sleep -Seconds 1
$texts = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
  (New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
foreach ($t in $texts) {
  try {
    $n = $t.Current.Name
    if ($n -like "*TIFF*" -or $n -like "*tif*" -or $n -like "*IMAGEATTACH*" -or $n -like "*Error exporting*") {
      Write-Output ("LOG: [{0}]" -f $n)
    }
  } catch {}
}
