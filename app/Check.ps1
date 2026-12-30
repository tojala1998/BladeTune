# Check.ps1  -  pre-run check before a benchmark or tuning test. Reads only; changes nothing.
# Shows the REAL state (what the hardware enforces, not what a switch reported) and whether the recorder
# is actually collecting data. PASS = fine, WARN = check it, FAIL = fix before the run.
param([switch]$NoPause)

$rc      = $PSScriptRoot
$bhelper = Join-Path $rc 'bhelper.exe'
$pl      = Join-Path $rc 'recordings'
$pmCsv   = Join-Path $env:ProgramFiles 'BladeTune\live\presentmon-live.csv'
$config  = try { Get-Content -LiteralPath (Join-Path $rc 'config.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json } catch { $null }
function Get-Watts([string]$level) { $w = $config.gpuWatts.$level -as [double]; if ($w -gt 0) { $w } else { 0 } }   # 0 = not measured yet
$script:fails = 0; $script:warns = 0
function Show-Row([string]$status, [string]$what, [string]$detail) {
  $c = @{ PASS = 'Green'; WARN = 'Yellow'; FAIL = 'Red'; INFO = 'Gray' }[$status]
  if ($status -eq 'FAIL') { $script:fails++ } elseif ($status -eq 'WARN') { $script:warns++ }
  Write-Host ("  {0,-5}" -f $status) -ForegroundColor $c -NoNewline
  Write-Host (" {0,-22} {1}" -f $what, $detail)
}
function Age([string]$path) { try { ((Get-Date) - (Get-Item -LiteralPath $path -ErrorAction Stop).LastWriteTime).TotalSeconds } catch { 1e9 } }

Write-Host ''
Write-Host ("  BladeTune pre-run check  {0:yyyy-MM-dd HH:mm:ss}" -f (Get-Date)) -ForegroundColor Cyan
Write-Host ''

# --- power ---
Add-Type -AssemblyName System.Windows.Forms
$ps = [System.Windows.Forms.SystemInformation]::PowerStatus
if ($ps.PowerLineStatus -eq 'Online') { Show-Row PASS 'Power' ("charger connected, battery {0:P0}" -f $ps.BatteryLifePercent) }
else { Show-Row FAIL 'Power' 'ON BATTERY: results will be much lower' }

# --- Razer state ---
# one program at a time talks to the laptop: the watcher, the recorder and the app use the same lock
$bhLock = New-Object System.Threading.Mutex($false, 'Local\BladeTuneDevice'); try { [void]$bhLock.WaitOne(5000) } catch { }
$st = & $bhelper status 2>&1 | Out-String
try { $bhLock.ReleaseMutex() } catch { }
$mode = if ($st -match 'Performance:\s*(\w+)') { $Matches[1] } else { '?' }
$cpu  = if ($st -match 'CPU Boost:\s*(\w+)') { $Matches[1] } else { '-' }
$gpu  = if ($st -match 'GPU Boost:\s*(\w+)') { $Matches[1] } else { '-' }
$fan  = if ($st -match 'Max Fan:\s*(\w+)') { $Matches[1] } else { '?' }
if ($mode -eq '?') { Show-Row FAIL 'Razer mode' ('could not read: ' + ($st -replace '\s+',' ').Trim()) }
else { Show-Row $(if ($mode -eq 'Custom') { 'PASS' } else { 'WARN' }) 'Razer mode' "$mode  (CPU $cpu, GPU $gpu)$(if ($mode -ne 'Custom') { '  - tuning runs are normally done in Custom' })" }
Show-Row $(if ($fan -eq 'Enable') { 'PASS' } else { 'WARN' }) 'Max fans' $fan

# --- GPU: what the driver actually enforces ---
$q = (& nvidia-smi --query-gpu=enforced.power.limit,power.default_limit,power.max_limit,power.draw,temperature.gpu,clocks_event_reasons.active --format=csv,noheader,nounits 2>$null | Select-Object -First 1) -split ',\s*'
if ($q.Count -ge 5) {
  $lim = $q[0] -as [double]
  $need = if ($mode -eq 'Custom') { switch ($gpu) { 'High' { [math]::Max(0, (Get-Watts 'high') - 5) } 'Medium' { [math]::Max(0, (Get-Watts 'medium') - 5) } default { 0 } } } else { 0 }
  $txt = "enforced $lim W (default $($q[1]), max $($q[2])), now $($q[3]) W, $($q[4]) C"
  if ($need -and $lim -lt $need) { Show-Row FAIL 'GPU power limit' "$txt  - GPU $gpu should allow ${need}+ W. Fix: bhelper.exe set gpu $($gpu.ToLower())" }
  else { Show-Row PASS 'GPU power limit' $txt }
} else { Show-Row FAIL 'GPU power limit' 'nvidia-smi gave no answer' }

$sess = Get-ChildItem "$pl\sessions\*.csv" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1

# --- watcher ---
$procs = Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Select-Object ProcessId, CommandLine
$w = $procs | Where-Object { $_.CommandLine -like "*$rc\Watcher.ps1*" }
if (-not $w) { Show-Row FAIL 'Watcher' 'not running (start it with Start-BladeTune.vbs)' }
elseif (Test-Path "$rc\pause") { Show-Row WARN 'Watcher' 'PAUSED: no game detection, so nothing gets recorded either (delete the file named pause)' }
elseif (Test-Path "$rc\hold") { Show-Row PASS 'Watcher' 'running, ON HOLD: will not change mode or fans (good for tuning)' }
else { Show-Row INFO 'Watcher' 'running, not on hold: it switches modes when games start and stop (use Hold while tuning)' }
$lp = Select-String -Path "$rc\watcher.log" -Pattern 'PROBLEM' -ErrorAction SilentlyContinue | Select-Object -Last 1
if ($lp -and $lp.Line -match '^(\S+ \S+)' -and ((Get-Date) - [datetime]$Matches[1]).TotalHours -lt 12) { Show-Row WARN 'Watcher problems' $lp.Line }

# --- recorder ---
$r = $procs | Where-Object { $_.CommandLine -like "*$rc\Recorder.ps1*" }
if (-not $r) { Show-Row FAIL 'Recorder' 'not running (start it with Start-BladeTune.vbs)' } else { Show-Row PASS 'Recorder' 'running' }
$label = if (Test-Path "$pl\label.txt") { ((Get-Content "$pl\label.txt" -TotalCount 1) -as [string]).Trim() } else { '' }
Show-Row INFO 'Label' $(if ($label) { "'$label'  (recordings\label.txt, goes into the file names)" } else { 'none set (recordings\label.txt)' })
foreach ($t in 'Start Sensors', 'Stop Sensors', 'Restart PresentMon') {
  $x = Get-ScheduledTask -TaskPath '\BladeTune\' -TaskName $t -ErrorAction SilentlyContinue
  if (-not $x) { Show-Row $(if ($t -eq 'Restart PresentMon') { 'WARN' } else { 'FAIL' }) "Task: $t" 'missing (run setup\Setup-Sensors-Admin.ps1 as admin)' }
}

$game = if (Test-Path "$rc\active.txt") { (Get-Content "$rc\active.txt" -TotalCount 1) } else { $null }
if ($game) {
  Show-Row INFO 'Game detected' $game
  if (Get-Process HWiNFO64 -ErrorAction SilentlyContinue) { Show-Row PASS 'HWiNFO' 'running' } else { Show-Row FAIL 'HWiNFO' 'not running: no CPU temps/voltages in the recording' }
  if (Get-Process presentmon -ErrorAction SilentlyContinue) {
    $a = Age $pmCsv
    $util = (& nvidia-smi --query-gpu=utilization.gpu --format=csv,noheader,nounits 2>$null | Select-Object -First 1) -as [double]
    if ($a -le 5) { Show-Row PASS 'PresentMon' 'running, frame data is fresh' }
    elseif ($util -ge 40) { Show-Row FAIL 'PresentMon' ("running but no new frame data for {0:N0} s while the GPU is {1}% busy (the recorder restarts it after 10 s)" -f $a, $util) }
    else { Show-Row PASS 'PresentMon' ("running; no frames for {0:N0} s, normal in a menu or loading screen (GPU {1}% busy)" -f $a, $util) }
  } else { Show-Row FAIL 'PresentMon' 'not running: no FPS in the recording' }
  if ($sess -and (Age $sess.FullName) -le 5) {
    Show-Row PASS 'Recording' $sess.Name
    $last = Import-Csv -LiteralPath $sess.FullName | Select-Object -Last 1
    Show-Row INFO 'Last row' ("CPU {0} C {1} W, PL1/PL2 {2}/{3} W, max VID {4} V | GPU {5} C {6} W, limited by: {7} | FPS {8}" -f $last.cpu_pkg_temp_c, $last.cpu_pkg_w, $last.cpu_pl1_w, $last.cpu_pl2_w, $last.cpu_vid_max_v, $last.gpu_temp_c, $last.gpu_power_w, $last.gpu_limited_by, $last.fps)
  } else { Show-Row FAIL 'Recording' 'no session file being written right now' }
} else {
  Show-Row INFO 'Game detected' 'none: HWiNFO, PresentMon and the recording start when a game launches'
}

# --- CPU tuning tool ---
$ts = Get-Process ThrottleStop -ErrorAction SilentlyContinue
Show-Row INFO 'ThrottleStop' $(if ($ts) { 'running (check its FIVR/TPL values match your current step)' } else { 'not running' })

# --- stability ---
$wh = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WHEA-Logger'; Id = 1, 17, 18, 19, 20, 47; StartTime = (Get-Date).AddHours(-24) } -ErrorAction SilentlyContinue)
if ($wh.Count) { Show-Row FAIL 'WHEA errors (24 h)' ("{0}, newest {1:HH:mm} ID {2}: a hardware error (too deep an undervolt?)" -f $wh.Count, $wh[0].TimeCreated, $wh[0].Id) }
else { Show-Row PASS 'WHEA errors (24 h)' 'none' }

# --- things that skew results ---
$busy = Get-Process takeown, icacls, robocopy -ErrorAction SilentlyContinue
if ($busy) { Show-Row WARN 'Background work' ("{0} running (big file job): results may be a little lower" -f (($busy.ProcessName | Select-Object -Unique) -join ', ')) }
if (-not $busy) { Show-Row PASS 'Background work' 'no big file jobs running' }

Write-Host ''
if ($script:fails) { Write-Host "  $($script:fails) FAIL, $($script:warns) WARN: fix the FAILs before the run." -ForegroundColor Red }
elseif ($script:warns) { Write-Host "  No FAILs, $($script:warns) WARN: OK to run if the warnings are expected." -ForegroundColor Yellow }
else { Write-Host '  All good: OK to run.' -ForegroundColor Green }
Write-Host ''
if (-not $NoPause) { Read-Host '  Press Enter to close' | Out-Null }
