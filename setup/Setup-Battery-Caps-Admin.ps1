# Setup-Battery-Caps-Admin.ps1  -  optional: longer battery life. Run in an ADMIN PowerShell. Plugged in, nothing changes.
#   1. CPU: the current Windows power plan gets a "maximum processor frequency" on battery (default 3000 MHz), for P and E cores
#   2. GPU: a scheduled task (\BladeTune\Battery GPU Cap, runs as SYSTEM) caps the GPU clock on battery (default 1500 MHz) and removes the cap
#      on AC. It runs on every plug/unplug, on wake from sleep and at startup.
# Undo:  Setup-Battery-Caps-Admin.ps1 -Undo   (sets the CPU limit on battery back to 0 = no limit)
param([switch]$Undo, [ValidateRange(800, 6000)][int]$CpuMHz = 3000, [ValidateRange(300, 3000)][int]$GpuMHz = 1500)
$ErrorActionPreference = 'Stop'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  Write-Host 'Run this from an ADMIN PowerShell.' -ForegroundColor Red; exit 1 }
$dir = Join-Path $env:ProgramFiles 'BladeTune'; $live = Join-Path $dir 'live'; $smi = "$env:SystemRoot\System32\nvidia-smi.exe"
function Set-CpuCap([int]$mhz) { foreach ($s in 'PROCFREQMAX', 'PROCFREQMAX1') { & powercfg.exe /setdcvalueindex SCHEME_CURRENT SUB_PROCESSOR $s $mhz 2>&1 | Out-Null }; & powercfg.exe /setactive SCHEME_CURRENT }

if ($Undo) {
  Set-CpuCap 0
  Unregister-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Battery GPU Cap' -Confirm:$false -ErrorAction SilentlyContinue
  & $smi -rgc | Out-Null
  foreach ($f in "$dir\Battery-GpuCap.ps1", "$live\gpu-capped.txt", "$live\gpu-cap-mhz.txt", "$live\battery-gpu.log", "$live\battery-gpu.log.old") { if (Test-Path $f) { Remove-Item $f -Force } }
  foreach ($d in $live, $dir) { if ((Test-Path $d) -and -not (Get-ChildItem $d -Force)) { Remove-Item $d } }
  Write-Host 'Battery caps removed.' -ForegroundColor Green; exit
}
if (-not (Test-Path $smi)) { throw 'nvidia-smi.exe was not found.' }

# The script runs as SYSTEM, so it goes in a folder only admins can change
New-Item -ItemType Directory -Force $dir | Out-Null
& icacls.exe $dir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE) { throw "Could not set the rights on $dir" }
New-Item -ItemType Directory -Force $live | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'Battery-GpuCap.ps1') "$dir\Battery-GpuCap.ps1" -Force

Set-Content "$live\gpu-cap-mhz.txt" $GpuMHz   # shown on the Battery page
Set-CpuCap $CpuMHz
Write-Host "1. CPU: at most $CpuMHz MHz on battery"

$app = Join-Path (Split-Path -Parent $PSScriptRoot) 'app'
$ev = New-CimInstance -CimClass (Get-CimClass -ClassName MSFT_TaskEventTrigger -Namespace Root/Microsoft/Windows/TaskScheduler) -ClientOnly
$ev.Enabled = $true
$ev.Subscription = '<QueryList><Query Id="0" Path="System"><Select Path="System">*[System[Provider[@Name=''Microsoft-Windows-Kernel-Power''] and (EventID=105 or EventID=107)]]</Select></Query></QueryList>'
$act  = New-ScheduledTaskAction -Execute "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dir\Battery-GpuCap.ps1`" -MaxMHz $GpuMHz -App `"$app`""
$set  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances Queue -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
$prin = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
Register-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Battery GPU Cap' -Description 'BladeTune: caps the GPU clock on battery, removes the cap on AC' -Trigger @($ev, (New-ScheduledTaskTrigger -AtStartup)) -Action $act -Settings $set -Principal $prin -Force | Out-Null
Start-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Battery GPU Cap'; Start-Sleep -Seconds 8
Write-Host "2. GPU: at most $GpuMHz MHz on battery. Last result:"
Get-Content "$live\battery-gpu.log" -Tail 2 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "   $_" }
