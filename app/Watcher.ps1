# Watcher.ps1  -  gives every game its own performance mode (list: game-profiles.txt) and goes back to Balanced as soon as
# the last one closes. Checks every 2 s. Runs hidden at sign-in (Start-BladeTune.vbs).
#
#   Pause:   create an empty file named "pause" next to this script (delete it to resume)
#            (paused = nothing at all, not even game detection, so the recorder doesn't run either)
#   Hold:    an empty file named "hold" next to this script (Toggle-Hold.ps1).
#            Games are still detected and recorded, but the performance mode and fans are never changed.
#            Use it while benchmarking or undervolting, so every run happens in the one state you set.
#   Log:     watcher.log next to this script
#   Check:   Check.ps1 shows the real state
#
# Uses bhelper.exe from stvnksslr/razer-laptop-tools (MIT). See the README for how to get it.
#
# Rules:
#  - Everything below is about AC power, unless it says battery.
#  - A game on the list gets its own mode when it starts, whatever the mode was before. A game that is not on the list changes
#    nothing; BladeTune.exe shows a popup to pick a mode, which is saved and applied at once. "ignore" in the list = not a game.
#  - The list is read again whenever it changes, also while a game runs. Changes made in Synapse while playing are
#    left alone until the game closes.
#  - When the last game or creative app closes, Custom always goes back to Balanced and max fans go off, even if they were
#    set by hand. Balanced or Silent picked by hand is left alone.
#  - CPU and GPU levels are set after the switch to Custom, because the switch alone left the GPU at its Low power limit.
#  - After every change it checks the REAL state: the mode, max fans, and the GPU's enforced power limit from nvidia-smi.
#    If it's wrong it fixes it once; if it is still wrong it shows a notification (and logs "PROBLEM").
#  - Battery: when the charger is unplugged it switches to Silent. When the charger goes back in, it applies Balanced and normal
#    fans, or the game's own mode if one runs. A game on the list gets its own mode on battery too, without max fans, and as far as
#    the battery allows. An empty file named "battery-games-off" keeps every game on Silent instead (switch on the Battery page).
#    The optional clock caps on battery come from setup\Setup-Battery-Caps-Admin.ps1. The CPU cap is lifted while a game runs.

$ErrorActionPreference = 'Continue'
$here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$bhelper = Join-Path $here 'bhelper.exe'
$log     = Join-Path $here 'watcher.log'
$pause   = Join-Path $here 'pause'
$hold    = Join-Path $here 'hold'
$stateFile = Join-Path $here 'active.txt'           # present while a game/app is running; read by Recorder.ps1
$profileFile = Join-Path $here 'game-profiles.txt'  # the modes, and one line per game
$askApp    = Join-Path $here 'BladeTune.exe'        # the popup for games that are not on the list
$gameFile  = Join-Path $here 'current-game.txt'     # the running game's name in the list; read by the selector (Ctrl+Alt+Shift+P)
$applyFlag = Join-Path $here 'apply-now'            # written by the selector: set the listed mode again, even if the line did not change
$batteryOff = Join-Path $here 'battery-games-off'    # present = games stay on Silent on battery
$folderFile = Join-Path $here 'game-folders.txt'     # where games are (Settings page); made from the list below the first time
$liftFile  = Join-Path $here 'squeezed.txt'         # written by BladeTune while another program slows the game down: extra levels for now, never saved
$cpuCapFile = Join-Path $here 'cpu-cap-lifted.txt'   # the power plan and its battery CPU caps, while they are lifted for a game
$gpuCapFlag = Join-Path $env:ProgramFiles 'BladeTune\live\gpu-capped.txt'   # written by the battery task while the GPU clock cap is on
$PollSeconds    = 2     # one scan takes ~20 ms
$ReleaseSeconds = 0     # switch back as soon as the last game/app is gone

$config = try { Get-Content -LiteralPath (Join-Path $here 'config.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json } catch { $null }
function Get-Watts([string]$level, [double]$fallback) { $w = $config.gpuWatts.$level -as [double]; if ($w -gt 0) { $w } else { $fallback } }

# Anything running from these folders counts as a game: every Steam library, the usual store folders, and "gameFolders" in config.json...
$steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
if (-not $steam) { $steam = 'C:\Program Files (x86)\Steam' }
$SteamCommon = @(try { [regex]::Matches((Get-Content -LiteralPath (Join-Path $steam 'steamapps\libraryfolders.vdf') -Raw -ErrorAction Stop), '"path"\s+"([^"]+)"') | ForEach-Object { $_.Groups[1].Value.Replace('\\', '\').TrimEnd('\') + '\steamapps\common\' } } catch { })
$GameRoots = @($SteamCommon) + @('C:\XboxGames\', 'C:\Program Files\Epic Games\', 'C:\Program Files (x86)\GOG Galaxy\Games\', 'C:\Games\') +
  @($config.gameFolders | Where-Object { $_ } | ForEach-Object { "$_".TrimEnd('\') + '\' })
if (-not (Test-Path -LiteralPath $folderFile)) { try { Set-Content -LiteralPath $folderFile -Encoding UTF8 -Value (@('# Anything running from these folders counts as a game. One folder per line.') + $GameRoots) } catch {} }
# ...except these helpers (regex on the program name, without .exe)...
$HelperNames = '^(UnityCrashHandler(32|64)?|CrashReport(er|Client)?|crashpad_handler|.*CrashHandler.*|.*ErrorReporter.*|REDprelauncher|EasyAntiCheat.*|BEService.*|vc_?redist.*|dxsetup|DXSETUP|.*[Uu]ninstall.*|.*[Ss]etup.*|ModOrganizer|nxmhandler|QtWebEngineProcess|wallpaper(32|64)|webwallpaper(32|64)|ui32|steamwebhelper|cefsharp.*|CefSharp.*)$'
# ...and these folders: Wallpaper Engine runs all the time, and Steam's shared installers (C++ runtimes, .NET, DirectX) run before a game's first launch.
$IgnoreRoots = @($SteamCommon | ForEach-Object { "${_}wallpaper_engine\"; "${_}Steamworks Shared\" }) + @($config.ignoreFolders | Where-Object { $_ } | ForEach-Object { "$_".TrimEnd('\') + '\' })

# Adobe creative apps (program names without .exe). Acrobat is deliberately not here.
$CreativeNames = '^(Photoshop|Adobe Premiere Pro|Adobe Media Encoder|Illustrator|Dreamweaver|AfterFX|InDesign|Adobe Audition|Animate|Adobe Character Animator|Lightroom|Adobe Substance 3D .*)$'

Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace BladeTuneWatcher -Name Shell -MemberDefinition @'
[DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
[DllImport("kernel32.dll", SetLastError=true)] static extern System.IntPtr OpenProcess(int access, bool inherit, int pid);
[DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(System.IntPtr h, int flags, System.Text.StringBuilder sb, ref int size);
[DllImport("kernel32.dll")] static extern bool CloseHandle(System.IntPtr h);
[DllImport("user32.dll")] static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] static extern int GetWindowThreadProcessId(System.IntPtr w, out int pid);
public static string ForegroundPath() { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); return pid == 0 ? null : ImagePath(pid); }
public static string ImagePath(int pid) {
  System.IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
  if (h == System.IntPtr.Zero) return null;
  try { var sb = new System.Text.StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
  finally { CloseHandle(h); }
}
'@

function Write-Log([string]$msg) {
  try {
    if ((Test-Path $log) -and (Get-Item $log).Length -gt 512KB) { Move-Item $log "$log.old" -Force }
    Add-Content -Path $log -Value ("{0:yyyy-MM-dd HH:mm:ss}  {1}" -f (Get-Date), $msg)
  } catch {}
}

# One program at a time talks to the laptop: watcher, recorder and app share this lock (two at once gave "Device error").
$bhLock = New-Object System.Threading.Mutex($false, 'Local\BladeTuneDevice')
function Invoke-Bh {
  $own = $false
  try {
    try { $own = $bhLock.WaitOne(5000) } catch [System.Threading.AbandonedMutexException] { $own = $true }
    & $bhelper @args 2>&1
  } finally { if ($own) { $bhLock.ReleaseMutex() } }
}
function Get-PerfMode {
  for ($try = 1; $try -le 3; $try++) {   # a read sometimes fails; the Razer battery mode never gives a mode
    $out = Invoke-Bh status 2>&1 | Out-String
    if ($out -match 'Performance:\s*(\w+)') { return $Matches[1] }
    if ($out -notmatch 'error') { break }; Start-Sleep -Milliseconds 400
  }
  Write-Log ("could not read mode: " + ($out -replace '\s+',' ').Trim())
  return $null
}

# game-profiles.txt: [modes] "Name = CPU high, GPU low, fans max" and [games] "Folder or program name = Mode".
# Read again only when the file changed.
$script:list = $null; $script:listTime = [datetime]::MinValue
function Get-ProfileList {
  $time = try { (Get-Item -LiteralPath $profileFile -ErrorAction Stop).LastWriteTimeUtc } catch { [datetime]::MinValue }
  if ($script:list -and $time -eq $script:listTime) { return $script:list }
  $l = @{ Modes = @{ balanced = @{ Kind = 'balanced' }; silent = @{ Kind = 'silent' }; ignore = @{ Kind = 'ignore' } }; Games = @{} }
  $lines = try { @(Get-Content -LiteralPath $profileFile -Encoding UTF8 -ErrorAction Stop) } catch {
    if ($script:list) { return $script:list }   # being saved right now: keep the old list, read it at the next scan
    Write-Log '  game-profiles.txt could not be read: every game counts as not listed'; @()
  }
  $section = ''
  foreach ($line in $lines) {
    if ($line -match '^\s*(#|$)') { continue }
    if ($line -match '^\s*\[(\w+)\]\s*$') { $section = $Matches[1]; continue }
    if ($section -eq 'modes' -and $line -match '^\s*(.+?)\s*=\s*CPU (low|medium|high|boost)\s*,\s*GPU (low|medium|high)\s*,\s*fans (max|auto)\s*$') {
      $l.Modes[$Matches[1]] = @{ Kind = 'custom'; Cpu = $Matches[2].ToLower(); Gpu = $Matches[3].ToLower(); Fans = $Matches[4].ToLower() }
    } elseif ($section -eq 'games' -and $line -match '^\s*(.+?)\s*=\s*([^=]+?)\s*$' -and $l.Modes.ContainsKey($Matches[2])) { $l.Games[$Matches[1]] = $Matches[2] }
    else { Write-Log "  game-profiles.txt: line not understood, skipped: $line" }
  }
  $script:list = $l; $script:listTime = $time
  return $l
}

# The name a game goes by in the list: its folder right under the games folder, or else its program name
function Get-GameKey([string]$trigger) {
  $path = $trigger -replace '^[^:]+: ', ''
  if ($trigger -like 'creative app: *') { return 'Adobe apps' }
  foreach ($r in $GameRoots) { if ($path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) { return (($path.Substring($r.Length) -split '\\')[0] -replace '\.exe$', '') } }
  return ((($path -split '\\')[-1]) -replace '\.exe$', '')
}

# The listed mode for a detected game, or $null when it is not on the list. A program name wins over a folder name.
function Get-GameProfile([string]$trigger) {
  $l = Get-ProfileList
  $exe = (($trigger -replace '^[^:]+: ', '') -split '\\')[-1] -replace '\.exe$', ''
  foreach ($name in $exe, (Get-GameKey $trigger)) {
    if ($name -and $l.Games.ContainsKey($name)) { $p = $l.Modes[$l.Games[$name]].Clone(); $p.Name = $name; $p.Mode = $l.Games[$name]; return $p }
  }
  return $null
}

# Tell the selector which game is running
function Set-CurrentGame([string]$trigger) {
  $p = Get-GameProfile $trigger
  try { Set-Content -LiteralPath $gameFile -Value $(if ($p) { $p.Name } else { Get-GameKey $trigger }) -Encoding UTF8 } catch {}
}

# Extra levels for now, while another program is busy: "game <tab> cpu <tab> gpu <tab> ..."
function Get-Lift([string]$name) {
  if (-not (Test-OnAC)) { return '' }
  try { $f = ([IO.File]::ReadAllText($liftFile)).Trim() -split "`t" } catch { return '' }
  if ($f.Count -ge 3 -and $f[0] -eq $name -and $f[1] -match '^(low|medium|high|boost)$' -and $f[2] -match '^(low|medium|high)$') { return "$($f[1])/$($f[2])" }
  return ''
}
function Add-Lift($p) {   # the higher of the game's own level and the extra one
  $l = Get-Lift $p.Name; $script:usedLift = $l; if (-not $l) { return $p }
  $order = 'low', 'medium', 'high', 'boost'; $c, $g = $l -split '/'; $q = $p.Clone()
  if ([array]::IndexOf($order, $c) -gt [array]::IndexOf($order, $q.Cpu)) { $q.Cpu = $c }; if ([array]::IndexOf($order, $g) -gt [array]::IndexOf($order, $q.Gpu)) { $q.Gpu = $g }
  return $q
}
# The extra levels came or went while playing: set only what changes, then check it like any other switch
function Set-Lift([string]$trigger) {
  $old = $script:gameProfile; $p = Get-GameProfile $trigger; if (-not $p -or $p.Kind -ne 'custom') { $script:usedLift = Get-Lift $old.Name; return }
  $new = Add-Lift $p; Write-Log "squeezed ($($p.Name)): CPU $($old.Cpu) -> $($new.Cpu), GPU $($old.Gpu) -> $($new.Gpu)$(if (-not $script:usedLift) { ' (quiet again)' })"
  $script:gameProfile = $new
  if ($new.Cpu -ne $old.Cpu) { Invoke-Bh set cpu $new.Cpu 2>&1 | Out-Null }; if ($new.Gpu -ne $old.Gpu) { Invoke-Bh set gpu $new.Gpu 2>&1 | Out-Null }
  Confirm-PerfState 'Custom'
}

function Get-ModeText($p) { if ($p) { "$($p.Kind)/$($p.Cpu)/$($p.Gpu)/$($p.Fans)" } else { '' } }

# A game started (or took over): apply its listed mode, or leave everything alone and ask
function Start-GameMode([string]$trigger, [string]$word) {
  $p = Get-GameProfile $trigger
  $script:gameProfile = $null
  $script:usedLine = Get-ModeText $p
  $ac = Test-OnAC
  if (-not $ac -and $p) { if ($p.Fans) { $p.Fans = 'auto' }; if ($p.Kind -ne 'silent') { Set-CpuCap $true } }
  $mode = Get-PerfMode
  if (-not $p) {
    Write-Log "$word ($trigger): not on the list, leaving mode $mode"
    $key = Get-GameKey $trigger
    if ($script:asked -notcontains $key) { $script:asked += $key; Show-Ask $key $mode }
    return
  }
  if ($p.Kind -eq 'custom') {
    Write-Log "$word ($trigger): $mode -> '$($p.Mode)': CPU $($p.Cpu), GPU $($p.Gpu), fans $($p.Fans)$(if (-not $ac) { ' (on battery: as far as it allows)' })"
    $script:gameProfile = Add-Lift $p; $script:owned = $true
    if ($mode -eq 'Custom') { Set-ProfileLevels } else { Set-PerfMode 'custom' }
    Confirm-PerfState 'Custom'
  } else {
    $want = if ($p.Kind -eq 'silent') { 'Silent' } else { 'Balanced' }
    if ($mode -eq $want) { Write-Log "$word ($trigger): listed as $want, already there"; return }
    Write-Log "$word ($trigger): $mode -> $want (listed)"
    if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
    $script:owned = $true; Set-PerfMode $want.ToLower(); Confirm-PerfState $want
  }
}

function Test-OnAC { [System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus -eq 'Online' }
function Test-BatteryGames { -not (Test-Path $batteryOff) }

# The battery CPU clock cap (Windows power plan, no admin needed). Lifted while a game runs on battery; the old values
# are kept in a file, so they also come back after a crash or restart.
function Set-CpuCap([bool]$lift) {
  if ($lift) {
    if (Test-Path $cpuCapFile) { return }
    $plan = [regex]::Match((powercfg /getactivescheme | Out-String), '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}').Value
    if (-not $plan) { Write-Log '  CPU cap: power plan not found, left alone'; return }
    $old = foreach ($n in 'PROCFREQMAX', 'PROCFREQMAX1') {
      $hex = [regex]::Match((powercfg /qh $plan SUB_PROCESSOR $n | Out-String), 'Current DC Power Setting Index:\s*0x([0-9a-fA-F]+)').Groups[1].Value
      if ($hex) { [Convert]::ToInt32($hex, 16) } else { -1 }
    }
    if ($old -contains -1) { Write-Log '  CPU cap: could not be read, left alone'; return }
    if (-not ($old | Where-Object { $_ -gt 0 })) { return }   # there is no cap
    Set-Content -LiteralPath $cpuCapFile -Value ("{0} {1} {2}" -f $plan, $old[0], $old[1]) -Encoding ASCII -ErrorAction Stop
    $new = 0, 0
  } else {
    if (-not (Test-Path $cpuCapFile)) { return }
    $m = [regex]::Match((Get-Content -LiteralPath $cpuCapFile -Raw), '^([0-9a-f-]{36}) (\d+) (\d+)\s*$')
    if (-not $m.Success) { Write-Log '  PROBLEM: cpu-cap-lifted.txt is not readable, battery CPU cap not put back'; return }
    $plan = $m.Groups[1].Value; $new = [int]$m.Groups[2].Value, [int]$m.Groups[3].Value
  }
  $bad = $false
  powercfg /setdcvalueindex $plan SUB_PROCESSOR PROCFREQMAX $new[0] 2>&1 | Out-Null; if ($LASTEXITCODE) { $bad = $true }
  powercfg /setdcvalueindex $plan SUB_PROCESSOR PROCFREQMAX1 $new[1] 2>&1 | Out-Null; if ($LASTEXITCODE) { $bad = $true }
  $now = [regex]::Match((powercfg /getactivescheme | Out-String), '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}').Value
  if ($now -eq $plan) { powercfg /setactive $plan }   # makes the new values count now; never switches to another plan
  if ($bad) { Write-Log ("  PROBLEM: battery CPU cap could not be {0}" -f $(if ($lift) { 'lifted' } else { 'put back' })); return }
  if ($lift) { Write-Log ("  battery CPU cap lifted (was {0}/{1} MHz)" -f $old[0], $old[1]) }
  else { Remove-Item -LiteralPath $cpuCapFile -Force; Write-Log ("  battery CPU cap back ({0}/{1} MHz)" -f $new[0], $new[1]) }
}

# The popup runs as its own process, so the watcher never waits for it. No console window, no focus taken.
function Show-Ask([string]$key, [string]$mode) {
  try {
    $i = New-Object System.Diagnostics.ProcessStartInfo $askApp, ('-ask "{0}" "{1}"' -f $key, $mode)
    $i.UseShellExecute = $false; $i.CreateNoWindow = $true
    [void][System.Diagnostics.Process]::Start($i); Write-Log "  asked which mode '$key' should use"
  } catch { Write-Log ("  popup failed: " + $_.Exception.Message) }
}

# Set the levels of $script:gameProfile (laptop must be in Custom). A failed command gets a second try;
# Confirm-PerfState then checks what the laptop really ended up with.
function Set-ProfileLevels {
  $fan = if ($script:gameProfile.Fans -eq 'max') { 'enable' } else { 'disable' }
  foreach ($c in @(@('cpu', $script:gameProfile.Cpu), @('gpu', $script:gameProfile.Gpu), @('fan', 'max', $fan))) {
    for ($try = 1; $try -le 2; $try++) {
      $out = Invoke-Bh set @c 2>&1 | Out-String
      if ($LASTEXITCODE -eq 0) { break }
      Write-Log ("  set {0} failed (try {1}): {2}" -f ($c -join ' '), $try, (($out -replace '[^\x20-\x7e]','' -replace '\s+',' ').Trim() -replace 'At [A-Z]:\\.*$',''))
      Start-Sleep -Milliseconds 400
    }
  }
}

function Set-PerfMode([string]$mode) {
  $out = Invoke-Bh set perf $mode 2>&1 | Out-String
  Write-Log ("set perf {0}: {1}" -f $mode, ($out -replace '[^\x20-\x7e]','' -replace '\s+',' ').Trim())
  # after "set perf custom" the laptop reports GPU High but caps the GPU at 110 W
  # (tested: 110 W -> 145 W after setting the levels again), so the levels always follow the switch.
  if ($mode -eq 'custom' -and $script:gameProfile) { Set-ProfileLevels }
}

function Show-Toast([string]$title, [string]$text) {
  if (Test-Path (Join-Path $here 'toasts-off')) { return }   # Notifications off in BladeTune
  try {
    [void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
    [void][Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
    $esc = { param($s) [Security.SecurityElement]::Escape($s) }
    $x = New-Object Windows.Data.Xml.Dom.XmlDocument
    $x.LoadXml("<toast><visual><binding template='ToastGeneric'><text>$(& $esc $title)</text><text>$(& $esc $text)</text></binding></visual></toast>")
    $app = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe'
    [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show((New-Object Windows.UI.Notifications.ToastNotification $x))
  } catch { Write-Log ("  (notification failed: " + $_.Exception.Message + ")") }
}

# The real state, not what the switch command claimed. Returns a list of problems (empty = all good).
#   Custom + GPU High or Medium -> the enforced GPU limit must be within 5 W of "gpuWatts" in config.json
#   Custom + a profile set by this script -> CPU level, GPU level and fans as the profile says
function Test-PerfState([string]$want) {
  $st = Invoke-Bh status 2>&1 | Out-String
  $mode = if ($st -match 'Performance:\s*(\w+)') { $Matches[1] } else { '?' }
  $cpu  = if ($st -match 'CPU Boost:\s*(\w+)') { $Matches[1] } else { '?' }
  $gpu  = if ($st -match 'GPU Boost:\s*(\w+)') { $Matches[1] } else { '?' }
  $fan  = if ($st -match 'Max Fan:\s*(\w+)') { $Matches[1] } else { '?' }
  $lim  = ((& nvidia-smi --query-gpu=enforced.power.limit --format=csv,noheader,nounits 2>$null) | Select-Object -First 1) -as [double]
  $p = @()
  if ($mode -ne $want) { $p += "mode is $mode, not $want" }
  if ($want -eq 'Custom') {
    $need = switch ($gpu) { 'High' { (Get-Watts 'high' 145) - 5 } 'Medium' { (Get-Watts 'medium' 130) - 5 } default { 0 } }
    if (-not (Test-OnAC)) { $need = 0 }   # on battery the laptop itself holds the GPU at about 45 W
    if ($need -and $lim -and $lim -lt $need) { $p += "GPU $gpu but its power limit is only $lim W (should be ${need}+)" }
    if ($script:gameProfile) {
      if ($cpu -ne $script:gameProfile.Cpu) { $p += "CPU is $cpu, not $($script:gameProfile.Cpu)" }
      if ($gpu -ne $script:gameProfile.Gpu) { $p += "GPU is $gpu, not $($script:gameProfile.Gpu)" }
      $wantFan = if ($script:gameProfile.Fans -eq 'max') { 'Enable' } else { 'Disable' }
      if ($fan -ne $wantFan) { $p += "max fans are $fan, not $wantFan" }
    }
  }
  $script:lastState = "mode $mode, CPU $cpu, GPU $gpu, max fans $fan, GPU limit $lim W"
  return ,$p
}

# Check, fix once, check again; notify if it's still wrong
function Confirm-PerfState([string]$want) {
  $p = Test-PerfState $want
  if (-not $p.Count) { Write-Log "  verified: $script:lastState"; return }
  Write-Log ("  not right (" + ($p -join '; ') + "), fixing")
  if ($want -eq 'Custom') {
    if (($p -join ' ') -match 'mode is') { Invoke-Bh set perf custom 2>&1 | Out-Null }
    if ($script:gameProfile) { Set-ProfileLevels }
    else {   # Custom was picked by hand: put its own levels back in effect, change nothing else
      $st = Invoke-Bh status 2>&1 | Out-String
      if ($st -match 'CPU Boost:\s*(\w+)') { Invoke-Bh set cpu $Matches[1].ToLower() 2>&1 | Out-Null }
      if ($st -match 'GPU Boost:\s*(\w+)') { Invoke-Bh set gpu $Matches[1].ToLower() 2>&1 | Out-Null }
    }
  } else { Invoke-Bh set perf ($want.ToLower()) 2>&1 | Out-Null }
  Start-Sleep -Seconds 2
  $p = Test-PerfState $want
  if (-not $p.Count) { Write-Log "  fixed and verified: $script:lastState"; return }
  Write-Log ("  PROBLEM, still not right after fixing: " + ($p -join '; ') + " ($script:lastState)")
  Show-Toast 'BladeTune: performance mode problem' (($p -join '; ') + '. Run Check.ps1 for details.')
}

# Charger plugged in or unplugged (also called once at start if on battery)
function Set-PowerSourceMode([bool]$ac) {
  if (Test-Path $hold) { Write-Log ("power: {0}, ON HOLD, not changing anything" -f $(if ($ac) { 'plugged in' } else { 'on battery' })); return }
  $mode = Get-PerfMode
  if ($ac) { Set-CpuCap $false }
  if (-not $ac) {
    if ($script:active -and (Test-BatteryGames) -and (Get-GameProfile $script:active)) {
      # unplugged in the middle of a game: treated as a new start, so it gets the battery version of its own mode
      Write-Log "on battery: game still running ($script:active), keeping its mode"; $script:active = $null; return
    }
    if ($mode -eq 'Silent') { Write-Log "on battery: already Silent, leaving it"; $script:batteryOwned = $false; return }
    if ($mode -eq 'Custom') {
      $fo = Invoke-Bh set fan max disable 2>&1 | Out-String
      Write-Log ("  max fans off: " + ($fo -replace '[^\x20-\x7e]','' -replace '\s+',' ').Trim())
    }
    Write-Log ("on battery: {0} -> Silent" -f $(if ($mode) { $mode } else { 'Razer battery mode' }))
    Set-PerfMode 'silent'; $script:batteryOwned = $true; $script:owned = $false
    Confirm-PerfState 'Silent'
  } else {
    # plugging in always applies the normal plugged-in setup, whatever the mode was
    $script:batteryOwned = $false
    if ($script:active) {
      # a game that is still running is treated as a new start, so it gets its own mode from the list
      Write-Log "plugged in: game still running ($script:active), applying the game setup"; $script:active = $null
    } elseif ($mode -eq 'Balanced') { Write-Log "plugged in: already Balanced"; Confirm-PerfState 'Balanced' }
    else {
      if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
      Write-Log ("plugged in: {0} -> Balanced" -f $(if ($mode) { $mode } else { 'unknown mode' })); Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced'
    }
  }
}

# Script started (sign-in) while already plugged in: if the charger went in while signed out,
# the laptop is still in Silent or the battery mode, so apply the normal plugged-in setup. Balanced and Custom are left alone.
function Set-StartMode {
  if (Test-Path $hold) { Write-Log "started plugged in: ON HOLD, not changing anything"; return }
  $mode = Get-PerfMode
  if (-not $mode) { Start-Sleep -Seconds 3; $mode = Get-PerfMode }   # a bad read right after sign-in gets a second try
  if ($mode -eq 'Custom' -and $script:leftover) {   # the watcher was stopped while a game ran: its mode is still on, so the normal end of a game deals with it
    Write-Log "started plugged in: still in the mode of $script:leftover"
    $script:active = $script:leftover; $script:owned = $true; $script:lastSeen = Get-Date
    try { Set-Content -Path $stateFile -Value $script:active -Encoding UTF8 } catch {}; return
  }
  if ($mode -eq 'Balanced' -or $mode -eq 'Custom') { Write-Log "started plugged in: already $mode, leaving it"; return }
  Write-Log ("started plugged in: still in {0}" -f $(if ($mode) { $mode } else { 'an unknown (battery) mode' }))
  Set-PowerSourceMode $true
}

function Test-GpuCapOff {
  # right after plugging in, the task may still be removing the cap: give it up to 20 s
  for ($i = 0; $i -lt 10 -and (Test-Path $gpuCapFlag); $i++) { Start-Sleep -Seconds 2 }
  if (Test-Path $gpuCapFlag) {
    $t = try { (Get-Content $gpuCapFlag -Raw).Trim() } catch { '' }
    Write-Log "  PROBLEM: on AC but the battery GPU clock cap is still on ($t)"
    Show-Toast 'BladeTune: GPU still capped' 'The battery GPU clock cap is still on while plugged in. Unplug and replug the charger, or run: nvidia-smi -rgc (admin).'
  }
}

# The folder list from the Settings page; read again whenever it changes.
function Update-GameRoots {
  $f = Get-Item -LiteralPath $folderFile -ErrorAction SilentlyContinue
  if (-not $f -or $f.LastWriteTimeUtc -eq $script:folderTime) { return }
  $script:folderTime = $f.LastWriteTimeUtc
  $l = @(Get-Content -LiteralPath $folderFile -Encoding UTF8 | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^[A-Za-z]:\\.+' } | ForEach-Object { $_.TrimEnd('\') + '\' })
  if ($l.Count) { $script:GameRoots = $l; Write-Log ("game folders: " + ($l -join '  ')) } else { Write-Log 'game-folders.txt has no folders in it, keeping the ones in use' }
}

function Find-Trigger {
  Update-GameRoots
  $fallback = $null   # a game-folder program without a window (prefer the one with a window, i.e. the game itself)
  $found = @()        # with two games open: the one in front, else the one already in use, else the first
  foreach ($p in [System.Diagnostics.Process]::GetProcesses()) {
    $name = $p.ProcessName
    if ($name -match $CreativeNames) { $t = "creative app: $name"; $known = Get-GameProfile $t; if ($known -and $known.Kind -eq 'ignore') { continue }; return $t }
    $path = [BladeTuneWatcher.Shell]::ImagePath($p.Id)
    if (-not $path) { continue }
    $ignored = $false
    foreach ($r in $IgnoreRoots) { if ($path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) { $ignored = $true; break } }
    if ($ignored -or $name -match $HelperNames) { continue }
    foreach ($r in $GameRoots) {
      if ($path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) {
        $known = Get-GameProfile "game: $path"; if ($known -and $known.Kind -eq 'ignore') { break }
        $ended = $false; try { $ended = $p.HasExited } catch {}   # Windows can keep listing a crashed game that has already ended
        if ($ended) { break }
        $win = $false; try { $win = $p.MainWindowHandle -ne [IntPtr]::Zero } catch {}
        if ($win) { $found += "game: $path"; break }
        $t = "game: $path"; $mine = $script:activeKey -and (Get-GameKey $t) -eq $script:activeKey   # of several, the game already in use
        if (-not $fallback -or ($mine -and (Get-GameKey $fallback) -ne $script:activeKey)) { $fallback = $t }
        break
      }
    }
  }
  if ($found.Count -gt 1) {
    $front = "game: $([BladeTuneWatcher.Shell]::ForegroundPath())"
    foreach ($t in $found) { if ($t -eq $front) { return $t } }
    foreach ($t in $found) { if ($script:activeKey -and (Get-GameKey $t) -eq $script:activeKey) { return $t } }
  }
  if ($found.Count) { return $found[0] }
  if ($fallback) { return $fallback }
  $state = 0
  if ([BladeTuneWatcher.Shell]::SHQueryUserNotificationState([ref]$state) -eq 0 -and $state -eq 3) {
    $path = [BladeTuneWatcher.Shell]::ForegroundPath()
    if ($path) { $t = "full-screen: $path"; $known = Get-GameProfile $t; if ($known -and $known.Kind -eq 'ignore') { return $null }; return $t }
  }
  return $null
}

# one copy only
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\BladeTuneWatcher', [ref]$created)
if (-not $created) { exit }

if (-not (Test-Path $bhelper)) { Write-Log "bhelper.exe missing, stopping"; exit 1 }
Write-Log "watcher started (pid $PID)"
Set-CpuCap $false   # only does something after a crash or restart in the middle of a game on battery
$leftover = try { ([IO.File]::ReadAllText($stateFile)).Trim([char]0xFEFF, "`r", "`n", ' ') } catch { '' }   # still there = stopped while a game ran
Remove-Item $stateFile, $gameFile, $applyFlag, $liftFile -ErrorAction SilentlyContinue

$owned = $false        # true when this script switched to Custom
$batteryOwned = $false # true when this script switched to Silent for battery
$lastOnAC = $null      # power source at the last scan
$active = $null        # current trigger description
$gameProfile = $null       # the Custom levels this script applied; null when the game is not listed or uses Balanced/Silent
$activeKey = $null     # the name of the game whose mode is in use
$asked = @()           # games already asked about since the last one closed
$usedLine = ''         # what the list said for this game when its mode was applied
$usedList = $null      # the list's timestamp when the mode was applied
$newName = $null; $newCount = 0   # a different game seen while a game runs (see below)
$lastSeen = [datetime]::MinValue
$usedLift = ''        # the extra levels in use (see Get-Lift)
$held = $false; $heldAC = $null; $owed = $false   # hold is on; power source when it went on; a game closed meanwhile

while ($true) {
  try {
    if (Test-Path $pause) { Start-Sleep -Seconds $PollSeconds; continue }
    $onAC = Test-OnAC
    if ($onAC -ne $lastOnAC) {
      # at start: battery setup if on battery, otherwise only leave Silent/battery mode; afterwards: every plug/unplug
      if ($null -eq $lastOnAC -and $onAC) { Set-StartMode } else { Set-PowerSourceMode $onAC }
      $lastOnAC = $onAC
    }
    $trigger = Find-Trigger
    # hold went off: catch up with what happened meanwhile (a game that still runs counts as a new start)
    if (Test-Path $hold) { if (-not $held) { $held = $true; $heldAC = $onAC } }
    elseif ($held) {
      $held = $false; Write-Log 'hold is off'
      if ($active -and $trigger) { $active = $null } elseif (-not $active -and ($owed -or $onAC -ne $heldAC)) { Set-PowerSourceMode $onAC }
      $owed = $false
    }

    if ($trigger) {
      $lastSeen = Get-Date
      if (-not $active) {
        $active = $trigger
        Set-CurrentGame $trigger; Remove-Item $applyFlag -ErrorAction SilentlyContinue
        try { Set-Content -Path $stateFile -Value $trigger -Encoding UTF8 } catch {}
        if (Test-Path $hold) {
          [void](Test-PerfState 'Custom'); Write-Log "start ($trigger): ON HOLD, not changing anything ($script:lastState)"
        } elseif ($onAC -or (Test-BatteryGames)) {
          if ($onAC) { Test-GpuCapOff }
          Start-GameMode $trigger 'start'
        } else { Write-Log "start ($trigger): on battery, staying on Silent (switched off)" }
        $activeKey = Get-GameKey $trigger; $usedList = $script:listTime; $newName = $null; $newCount = 0
      }
      elseif (($onAC -or (Test-BatteryGames)) -and -not (Test-Path $hold)) {
        $key = Get-GameKey $trigger
        if ($key -ne $activeKey) {
          # another game took over without a gap: use its mode once it has been the one seen for 3 scans in a row
          if ($key -eq $newName) { $newCount++ } else { $newName = $key; $newCount = 1 }
          if ($newCount -ge 3) { $activeKey = $key; $active = $trigger; $newName = $null; $newCount = 0; try { Set-Content -Path $stateFile -Value $trigger -Encoding UTF8 } catch {}; Set-CurrentGame $trigger; Start-GameMode $trigger 'now'; $usedList = $script:listTime }
        } else {
          $newName = $null; $newCount = 0
          [void](Get-ProfileList)
          $again = Test-Path $applyFlag
          if ($again) { Remove-Item $applyFlag -ErrorAction SilentlyContinue }
          if ($again -or $script:listTime -ne $usedList) {
            # the list changed while playing (popup answered, or edited): apply it only if this game's line changed
            $usedList = $script:listTime; $p = Get-GameProfile $trigger
            if ($p -and ($again -or (Get-ModeText $p) -ne $usedLine)) { Start-GameMode $trigger 'list changed' }
          }
          elseif ($gameProfile -and $onAC -and (Get-Lift $gameProfile.Name) -ne $usedLift) { Set-Lift $trigger }
        }
      }
    }
    elseif ($active -and ((Get-Date) - $lastSeen).TotalSeconds -ge $ReleaseSeconds) {
      # always back to Balanced + normal fans when the last game closes,
      # even if Custom/Boost/max fans were set by hand in Synapse
      $mode = Get-PerfMode
      if (Test-Path $hold) { Write-Log "end ($active): ON HOLD, leaving mode $mode as it is"; $owed = $owned -or $mode -eq 'Custom' }
      elseif (-not $onAC -and ($owned -or $mode -eq 'Custom')) {
        if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
        Write-Log "end ($active): on battery, $mode -> Silent"; if ($mode -ne 'Silent') { Set-PerfMode 'silent' }
        Confirm-PerfState 'Silent'
      }
      elseif ($mode -eq 'Custom' -or ($owned -and $onAC -and (-not $mode -or $mode -eq 'Silent'))) {   # no mode = it could not be read: then what this script set counts
        # max fan can only be switched off while still in Custom, so do it first
        # ("set fan auto" only works in Balanced, and switching to Balanced sets auto fans anyway)
        $fo = Invoke-Bh set fan max disable 2>&1 | Out-String
        Write-Log ("  max fans off: " + ($fo -replace '[^\x20-\x7e]','' -replace '\s+',' ').Trim())
        Write-Log ("end ($active): {0} -> Balanced" -f $(if ($mode) { $mode } else { 'unknown mode' })); Set-PerfMode 'balanced'
        Confirm-PerfState 'Balanced'
      } else { Write-Log "end ($active): mode is $mode, leaving it" }
      Set-CpuCap $false
      $active = $null; $activeKey = $null; $asked = @(); $owned = $false; $gameProfile = $null; $usedLift = ''
      Remove-Item $stateFile, $gameFile, $applyFlag, $liftFile -ErrorAction SilentlyContinue
    }
  } catch { Write-Log ("error: " + $_.Exception.Message) }
  Start-Sleep -Seconds $PollSeconds
}
