# Battery-GpuCap.ps1  -  caps the GPU clock on battery and removes the cap on AC.
# setup\Setup-Battery-Caps-Admin.ps1 copies this to C:\Program Files\BladeTune (only admins can change it there) and runs that copy
# as SYSTEM from a scheduled task, on every plug/unplug, on wake from sleep and at startup.
#   On battery: nvidia-smi -lgc 210,<MaxMHz>     On AC: nvidia-smi -rgc
#   While the cap is on, live\gpu-capped.txt exists (the watcher checks it). Log: live\battery-gpu.log
#   With a file named "hold" in the app folder, nothing is changed.

param([int]$MaxMHz = 1500, [string]$App = '')

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$log  = Join-Path $here 'live\battery-gpu.log'
$flag = Join-Path $here 'live\gpu-capped.txt'
$smi  = Join-Path $env:SystemRoot 'System32\nvidia-smi.exe'

function Write-Log([string]$m) {
  try {
    if ((Test-Path $log) -and (Get-Item $log).Length -gt 256KB) { Move-Item $log "$log.old" -Force }
    Add-Content -Path $log -Value ("{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $m)
  } catch {}
}
function Format-Clean([string]$s) { ($s -replace '[^\x20-\x7e]', ' ' -replace '\s+', ' ').Trim() }

Start-Sleep -Seconds 2   # let the power source settle (unplugging can bounce)
Add-Type -AssemblyName System.Windows.Forms
$onAC = [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -eq 'Online'

if ($App -and (Test-Path -LiteralPath (Join-Path $App 'hold'))) { Write-Log ("hold is on, not changing the GPU clock (on AC: {0})" -f $onAC); exit 0 }
if (-not (Test-Path $smi)) { Write-Log "nvidia-smi.exe not found, nothing done"; exit 1 }

if ($onAC) {
  $o = & $smi -rgc 2>&1 | Out-String
  if ($LASTEXITCODE -eq 0) { Remove-Item $flag -Force -ErrorAction SilentlyContinue }
  Write-Log ("plugged in: GPU clock cap removed (exit {0}): {1}" -f $LASTEXITCODE, (Format-Clean $o))
} else {
  $o = & $smi -lgc "210,$MaxMHz" 2>&1 | Out-String
  if ($LASTEXITCODE -eq 0) { Set-Content -Path $flag -Value ("capped at {0} MHz since {1:yyyy-MM-dd HH:mm:ss}" -f $MaxMHz, (Get-Date)) -Encoding UTF8 }
  Write-Log ("on battery: GPU clock capped at {0} MHz (exit {1}): {2}" -f $MaxMHz, $LASTEXITCODE, (Format-Clean $o))
}
$q = & $smi -q -d PERFORMANCE 2>&1 | Select-String 'Applications Clocks Setting|SW Power Cap|HW Slowdown' | ForEach-Object { Format-Clean $_.Line }
Write-Log ("  driver reports: " + ($q -join '; '))
