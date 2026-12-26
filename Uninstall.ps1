# Uninstall.ps1  -  stops BladeTune and takes it out of your Start menu and Startup folder. Your settings, game list and recordings stay in the app folder.
# If you ran the admin setups, undo those first, in an admin PowerShell:
#   setup\Setup-Sensors-Admin.ps1 -Undo     and     setup\Setup-Battery-Caps-Admin.ps1 -Undo
$app = Join-Path $PSScriptRoot 'app'
Get-Process BladeTune -ErrorAction SilentlyContinue | Where-Object Path -eq (Join-Path $app 'BladeTune.exe') | Stop-Process -Force
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like "*-File `"$app\Watcher.ps1`"*" -or $_.CommandLine -like "*-File `"$app\Recorder.ps1`"*" } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
foreach ($d in 'Startup', 'Programs') { $l = Join-Path ([Environment]::GetFolderPath($d)) 'BladeTune.lnk'; if (Test-Path -LiteralPath $l) { Remove-Item -LiteralPath $l } }
Write-Host 'BladeTune is stopped and no longer starts at sign-in. The performance mode stays as it is now; change it in Synapse if you like.'
if (Get-ScheduledTask -TaskPath '\BladeTune\' -ErrorAction SilentlyContinue) { Write-Host 'The admin tasks are still there: see the top of this script for how to remove them.' -ForegroundColor Yellow }
