# Toggle-Hold.ps1  -  turns the watcher's HOLD on or off.
# On hold, games are still detected and recorded, but BladeTune never changes the mode or fans,
# so every test run happens in the state you set (Synapse, or bhelper).
$rc = $PSScriptRoot
$hold = Join-Path $rc 'hold'
Add-Type -AssemblyName System.Windows.Forms
# one program at a time talks to the laptop: the watcher, the recorder and the app use the same lock
$bhLock = New-Object System.Threading.Mutex($false, 'Local\BladeTuneDevice'); try { [void]$bhLock.WaitOne(5000) } catch { }
$st = & (Join-Path $rc 'bhelper.exe') status 2>&1 | Out-String
try { $bhLock.ReleaseMutex() } catch { }
$now = @()
if ($st -match 'Performance:\s*(\w+)') { $now += "Mode: $($Matches[1])" }
if ($st -match 'CPU Boost:\s*(\w+)') { $now += "CPU: $($Matches[1])" }
if ($st -match 'GPU Boost:\s*(\w+)') { $now += "GPU: $($Matches[1])" }
if ($st -match 'Max Fan:\s*(\w+)') { $now += "Max fans: $($Matches[1])" }
$state = $now -join '   '
if (Test-Path $hold) {
  Remove-Item $hold -Force
  Add-Content (Join-Path $rc 'watcher.log') ("{0:yyyy-MM-dd HH:mm:ss}  HOLD OFF (by hand). $state" -f (Get-Date))
  [void][System.Windows.Forms.MessageBox]::Show("Hold is OFF.`n`nThe watcher switches modes again when games start and stop (from the next game).`n`nNow: $state", 'BladeTune', 'OK', 'Information')
} else {
  New-Item -ItemType File $hold -Force | Out-Null
  Add-Content (Join-Path $rc 'watcher.log') ("{0:yyyy-MM-dd HH:mm:ss}  HOLD ON (by hand). $state" -f (Get-Date))
  [void][System.Windows.Forms.MessageBox]::Show("Hold is ON.`n`nThe watcher won't change the mode or fans until you turn hold off. Games are still recorded.`n`nNow: $state`n`nRun Check.ps1 before each test.", 'BladeTune', 'OK', 'Information')
}
