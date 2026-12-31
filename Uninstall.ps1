# Uninstall.ps1  -  stops BladeTune and takes it out of your Start menu and Startup folder. Your settings, game list and recordings stay in the app folder.
# If you ran the admin setups, undo those first, in an admin PowerShell:
#   setup\Setup-Sensors-Admin.ps1 -Undo     and     setup\Setup-Battery-Caps-Admin.ps1 -Undo
$app = Join-Path $PSScriptRoot 'app'
Get-Process BladeTune -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $app 'BladeTune.exe') | Stop-Process -Force
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -and ($_.CommandLine.Contains("-File `"$app\Watcher.ps1`"") -or $_.CommandLine.Contains("-File `"$app\Recorder.ps1`"")) } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
# if BladeTune ran the fans, give them back to the laptop's own curve
if (Test-Path -LiteralPath "$app\fans-held") { $p = Start-Process -FilePath "$app\BladeTune.exe" -ArgumentList '-fans-back' -PassThru; if (-not $p.WaitForExit(8000) -or (Test-Path -LiteralPath "$app\fans-held")) { Write-Host 'The fans could not be given back to the laptop. Pick another performance mode in Synapse to do that.' -ForegroundColor Yellow } }
# in case a game was running: stop HWiNFO and PresentMon, and put the battery CPU cap back that was lifted for the game
if ((Test-Path -LiteralPath "$app\active.txt") -and (Get-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Stop Sensors' -ErrorAction SilentlyContinue)) { Start-ScheduledTask -TaskPath '\BladeTune\' -TaskName 'Stop Sensors' }
$cap = "$app\cpu-cap-lifted.txt"
if ((Test-Path -LiteralPath $cap) -and (Get-Content -LiteralPath $cap -Raw) -match '^([0-9a-f-]{36}) (\d+) (\d+)\s*$') {
  $plan = $Matches[1]; $bad = $false
  powercfg /setdcvalueindex $plan SUB_PROCESSOR PROCFREQMAX $Matches[2]; if ($LASTEXITCODE) { $bad = $true }
  powercfg /setdcvalueindex $plan SUB_PROCESSOR PROCFREQMAX1 $Matches[3]; if ($LASTEXITCODE) { $bad = $true }
  if ((powercfg /getactivescheme | Out-String).Contains($plan)) { powercfg /setactive $plan }
  if ($bad) { Write-Host 'The battery CPU cap could not be put back.' -ForegroundColor Yellow } else { Remove-Item -LiteralPath $cap }
}
foreach ($f in 'active.txt', 'current-game.txt', 'squeezed.txt', 'working.txt') { if (Test-Path -LiteralPath "$app\$f") { Remove-Item -LiteralPath "$app\$f" } }
foreach ($d in 'Startup', 'Programs') { $l = Join-Path ([Environment]::GetFolderPath($d)) 'BladeTune.lnk'; if (Test-Path -LiteralPath $l) { Remove-Item -LiteralPath $l } }
Write-Host 'BladeTune is stopped and no longer starts at sign-in. The performance mode stays as it is now; change it in Synapse if you like.'
if (Get-ScheduledTask -TaskPath '\BladeTune\' -ErrorAction SilentlyContinue) { Write-Host 'The admin tasks are still there: see the top of this script for how to remove them.' -ForegroundColor Yellow }
