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
#  - Heavy work: with no game running, plugged in and on Balanced, a program that keeps the processor or the graphics at its power
#    limit for 2 minutes gets more (Windows Defender's scans don't count): that part goes to High (normal fans), and back after 2 quiet minutes. It goes by the load, not by the
#    program. A mode picked by hand is never touched. Benchmarks get one fixed mode for the whole run (processor: Boost, graphics:
#    Full; a line in the list wins). An empty file named "work-off" switches both off (Settings page).
#  - After a PC restart or a new sign-in: Balanced plugged in, Silent on battery, never the mode Synapse saved. A game that already runs
#    gets its own mode. It looks again 30, 60 and 120 s after it started, because Synapse and games start around the same time.
#  - Synapse: closing it resets the laptop, starting it or opening its window sets Synapse's own mode (measured). The mode from before is put
#    back each time. A mode picked in BladeTune always counts; one picked in Synapse counts once Synapse has settled (about a minute).
#  - Movies: with no game running and plugged in, Silent for as long as VLC has a video open. An empty file named "movie-off" = off.
#  - Quiet mode (quiet.txt, written by BladeTune): everything stays on Silent with max fans off, games too, until the chosen moment. If the time
#    runs out during a game, it waits until the game closes. Only "until I change it" survives a PC restart. With panelhz.exe there (built
#    from src\panelhz.cpp), the laptop's own screen runs at 60 Hz meanwhile; an empty file named "quiet-60hz-off" = the screen keeps its rate.
#  - Recorder: if it stopped, it is started again, at most 3 times an hour.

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
$workFile  = Join-Path $here 'working.txt'          # the extra levels for heavy work while they are on; read by BladeTune
$workOff   = Join-Path $here 'work-off'             # present = no extra power for heavy work, no fixed mode for benchmarks
$pickFile  = Join-Path $here 'picked-now'           # written by BladeTune when a mode is picked while no game runs
$SynapseTitle = 'Razer Synapse'; $SynapseSeconds = 45; $SynapseStart = 30; $SynapseSettle = 90   # see Step-Synapse
$movieOff  = Join-Path $here 'movie-off'            # present = no Silent for movies
$MoviePlayers = @('vlc'); $MovieIdleTitle = 'VLC media player'   # program names without .exe; the title of a player with nothing open
$panelExe  = Join-Path $here 'panelhz.exe'; $panelBack = Join-Path $here 'panelhz-before.txt'; $panelOffFile = Join-Path $here 'quiet-60hz-off'   # see Step-Panel
$quietFile = Join-Path $here 'quiet.txt'            # quiet mode: "kind <tab> until <tab> since", see Quiet.cs
$recStart  = Join-Path $here 'Recorder.ps1'         # see Step-Recorder
$recMutex  = 'Local\BladeTuneRecorder'             # there as long as the recorder runs
$cpuCapFile = Join-Path $here 'cpu-cap-lifted.txt'   # the power plan and its battery CPU caps, while they are lifted for a game
$gpuCapFlag = Join-Path $env:ProgramFiles 'BladeTune\live\gpu-capped.txt'   # written by the battery task while the GPU clock cap is on
$PollSeconds    = 2     # one scan takes ~20 ms
$ReleaseSeconds = 0     # switch back as soon as the last game/app is gone

$config = try { Get-Content -LiteralPath (Join-Path $here 'config.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json } catch { $null }
function Get-Watts([string]$level) { $w = $config.gpuWatts.$level -as [double]; if ($w -gt 0) { $w } else { 0 } }   # 0 = not measured yet

# Anything running from these folders counts as a game: every Steam library, the usual store folders, and "gameFolders" in config.json...
$steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath
if (-not $steam) { $steam = 'C:\Program Files (x86)\Steam' }
$SteamCommon = @(try { [regex]::Matches((Get-Content -LiteralPath (Join-Path $steam 'steamapps\libraryfolders.vdf') -Raw -ErrorAction Stop), '"path"\s+"([^"]+)"') | ForEach-Object { $_.Groups[1].Value.Replace('\\', '\').TrimEnd('\') + '\steamapps\common\' } } catch { })
$GameRoots = @($SteamCommon) + @('C:\XboxGames\', 'C:\Program Files\Epic Games\', 'C:\Program Files (x86)\GOG Galaxy\Games\', 'C:\Games\') +
  @($config.gameFolders | Where-Object { $_ } | ForEach-Object { "$_".TrimEnd('\') + '\' })
if (-not (Test-Path -LiteralPath $folderFile)) { try { Set-Content -LiteralPath $folderFile -Encoding UTF8 -Value (@('# Anything running from these folders counts as a game. One folder per line.') + $GameRoots) } catch {} }
# ...except these helpers (regex on the program name, without .exe)...
$HelperNames = '^(UnityCrashHandler(32|64)?|CrashReport(er|Client)?|crashpad_handler|.*CrashHandler.*|.*ErrorReporter.*|REDprelauncher|EasyAntiCheat.*|BEService.*|vc_?redist.*|dxsetup|DXSETUP|.*[Uu]ninstall.*|.*[Ss]etup.*|ModOrganizer|nxmhandler|QtWebEngineProcess|wallpaper(32|64)|webwallpaper(32|64)|ui32|steamwebhelper|cefsharp.*|CefSharp.*)$'
# ...programming tools that a game project keeps in its own folder...
$ToolPaths = '\\(\.?venv|node_modules|CMakeFiles)\\|\\(cmake|ninja)\.exe$'
# ...and these folders: Wallpaper Engine runs all the time, and Steam's shared installers (C++ runtimes, .NET, DirectX) run before a game's first launch.
$IgnoreRoots = @($SteamCommon | ForEach-Object { "${_}wallpaper_engine\"; "${_}Steamworks Shared\" }) + @($config.ignoreFolders | Where-Object { $_ } | ForEach-Object { "$_".TrimEnd('\') + '\' })

# Adobe creative apps (program names without .exe). Acrobat is deliberately not here.
$CreativeNames = '^(Photoshop|Adobe Premiere Pro|Adobe Media Encoder|Illustrator|Dreamweaver|AfterFX|InDesign|Adobe Audition|Animate|Adobe Character Animator|Lightroom|Adobe Substance 3D .*)$'

# Benchmarks: one fixed mode for the whole run, so scores can be compared. Processor benchmarks get Boost if the list has that mode, all others Full.
$CpuBenchmarks = '^(cinebench.*|geekbench.*|corona.*benchmark.*|y-cruncher.*)$'
$Benchmarks    = '^(3dmark.*|pcmark.*|superposition.*|furmark.*|gravitymark.*|octanebench.*|vray-?benchmark.*|benchmark-launcher.*|.*kombustor.*|performancetest\d*)$'   # and everything in a "Unigine" folder

# Heavy work: when does a part count as held back by its power limit, and when is it quiet again?
$WorkCpuWatts    = if (($config.workCpuWatts -as [double]) -gt 0) { [double]$config.workCpuWatts } else { [double]::MaxValue }   # "workCpuWatts" in config.json, just below what Balanced lets the processor use. Not measured = never held back
$WorkGpuRoom     = 8     # graphics within this many watts of the limit nvidia-smi reports
$WorkCpuQuiet    = $WorkCpuWatts    # the processor's work is done once it is below this for more than half of the time (on High, everyday use often jumps above it)
$WorkGpuQuiet    = if ((Get-Watts 'medium') -gt 0) { [math]::Round((Get-Watts 'medium') * 0.7) } else { 60 }   # the same for the graphics (Balanced gives about what medium gives)
$WorkUpSeconds   = 120
$WorkIgnore      = 'MsMpEng', 'MpDefenderCoreService', 'NisSrv'    # Windows Defender: a scan in the background needs no extra power
$WorkDownSeconds = 120

Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices;
namespace BladeTuneWatcher { public static class Load {
  [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int what, IntPtr buf, int size, out int need);
  // the processor's power in watts, the average since the last call; -1 = not known
  static PerformanceCounter pkg; static int misses;
  public static double CpuWatts() {
    if (misses >= 3 && ++misses % 300 != 0) return -1;      // no such reading on this PC: look again only now and then
    try {
      if (pkg != null) { double w = pkg.NextValue() / 1000.0; misses = 0; return w; }
      foreach (string n in new PerformanceCounterCategory("Energy Meter").GetInstanceNames()) if (n.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)) { pkg = new PerformanceCounter("Energy Meter", "Power", n, true); pkg.NextValue(); return -1; }
    } catch { pkg = null; }
    misses++; return -1; }
  // which program used the most processor time since Mark()
  static Dictionary<int, long> marked = new Dictionary<int, long>(); static int size = 1 << 20;
  static Dictionary<int, long> Times(Dictionary<int, string> names) {
    Dictionary<int, long> r = new Dictionary<int, long>(); IntPtr b = IntPtr.Zero;
    try { int need, e; do { b = Marshal.AllocHGlobal(size); e = NtQuerySystemInformation(5, b, size, out need); if (e == unchecked((int)0xC0000004)) { Marshal.FreeHGlobal(b); b = IntPtr.Zero; size = need + (1 << 18); } else if (e != 0) return r; } while (e != 0);
      for (long p = b.ToInt64(); ; ) { IntPtr q = new IntPtr(p); int id = (int)Marshal.ReadInt64(q, 80), len = Marshal.ReadInt16(q, 56); IntPtr s = Marshal.ReadIntPtr(q, 64);
        if (id != 0) { r[id] = Marshal.ReadInt64(q, 40) + Marshal.ReadInt64(q, 48); if (names != null) names[id] = s == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(s, len / 2); }
        int next = Marshal.ReadInt32(q, 0); if (next == 0) break; p += next; }
    } finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); }
    return r; }
  public static void Mark() { try { marked = Times(null); } catch { } }
  public static string Busiest() {
    try { Dictionary<int, string> names = new Dictionary<int, string>(); Dictionary<string, long> by = new Dictionary<string, long>(); long all = 0, most = 0; string top = "";
      foreach (KeyValuePair<int, long> k in Times(names)) { long w; if (!marked.TryGetValue(k.Key, out w) || w > k.Value) w = 0; long d = k.Value - w, x; string n = names[k.Key]; if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4); by.TryGetValue(n, out x); by[n] = x + d; all += d; if (x + d > most) { most = x + d; top = n; } }
      return all > 0 && most >= all * 0.3 ? top : ""; } catch { return ""; } }
  // how busy the NVIDIA chip is (its busiest engine, in percent, since the last call), without waking it up; -1 = not known
  static string chip; static Dictionary<string, long> was; static long wasAt; public static string GpuTop = "";
  static string Chip() { if (chip != null) return chip; chip = ""; try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX")) foreach (string n in k.GetSubKeyNames()) using (Microsoft.Win32.RegistryKey a = k.OpenSubKey(n)) { object v = a.GetValue("VendorId"), l = a.GetValue("AdapterLuid"); if (v != null && l != null && Convert.ToInt64(v) == 0x10DE) { long x = Convert.ToInt64(l); chip = string.Format("luid_0x{0:x8}_0x{1:x8}_", (int)(x >> 32), (uint)(x & 0xffffffff)); } } } catch { } return chip; }
  public static double GpuBusy() {
    try { if (Chip() == "") return -1; Dictionary<string, long> now = new Dictionary<string, long>(); long at = Stopwatch.GetTimestamp(); InstanceDataCollection c = new PerformanceCounterCategory("GPU Engine").ReadCategory()["Running Time"]; if (c == null) return -1;
      foreach (string n in c.Keys) { string s = n.ToLowerInvariant(); if (s.IndexOf(chip, StringComparison.Ordinal) >= 0 && (s.IndexOf("engtype_3d", StringComparison.Ordinal) >= 0 || s.IndexOf("engtype_compute", StringComparison.Ordinal) >= 0 || s.IndexOf("engtype_cuda", StringComparison.Ordinal) >= 0 || s.IndexOf("engtype_graphics", StringComparison.Ordinal) >= 0)) now[s] = c[n].RawValue; }
      Dictionary<string, long> old = was; double span = (at - wasAt) * 1e7 / Stopwatch.Frequency; was = now; wasAt = at; if (now.Count == 0) { chip = null; was = null; return 0; } if (old == null || span <= 0) return 0;
      Dictionary<string, double> by = new Dictionary<string, double>(); double top = 0, most = 0; int id = 0;
      foreach (KeyValuePair<string, long> k in now) { long w; if (!old.TryGetValue(k.Key, out w)) w = 0; double x = 100.0 * Math.Max(0, k.Value - w) / span, y; int cut = k.Key.IndexOf("_luid_", StringComparison.Ordinal); string eng = k.Key.Substring(cut); by.TryGetValue(eng, out y); by[eng] = y + x; if (y + x > top) top = y + x; if (x > most) { most = x; id = int.Parse(k.Key.Substring(4, cut - 4)); } }
      GpuTop = ""; if (id != 0) try { GpuTop = Process.GetProcessById(id).ProcessName; } catch { }
      return Math.Min(100, top); } catch { return -1; } }
} }
'@
Add-Type -Namespace BladeTuneWatcher -Name Shell -MemberDefinition @'
[DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
[DllImport("kernel32.dll", SetLastError=true)] static extern System.IntPtr OpenProcess(int access, bool inherit, int pid);
[DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(System.IntPtr h, int flags, System.Text.StringBuilder sb, ref int size);
[DllImport("kernel32.dll")] static extern bool CloseHandle(System.IntPtr h);
[DllImport("user32.dll")] static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern System.IntPtr FindWindowW(string cls, string title);
[DllImport("user32.dll")] static extern bool IsWindowVisible(System.IntPtr w);
public static bool Shown(string title) { System.IntPtr w = FindWindowW(null, title); return w != System.IntPtr.Zero && IsWindowVisible(w); }
[DllImport("user32.dll")] static extern int GetWindowThreadProcessId(System.IntPtr w, out int pid);
// Every program with a real window: visible, and minimized or at least 200x100. Windows puts tiny visible helper windows into programs
// ("UAC Input Indicator"), and Process.MainWindowHandle takes those for the program's own window, also long after that one is closed.
delegate bool WinProc(System.IntPtr w, System.IntPtr l);
[StructLayout(LayoutKind.Sequential)] struct WinRect { public int L, T, R, B; }
[DllImport("user32.dll")] static extern bool EnumWindows(WinProc p, System.IntPtr l);
[DllImport("user32.dll")] static extern bool IsIconic(System.IntPtr w);
[DllImport("user32.dll")] static extern bool GetWindowRect(System.IntPtr w, out WinRect r);
public static System.Collections.Generic.HashSet<int> WithWindow() {
  var s = new System.Collections.Generic.HashSet<int>();
  EnumWindows(delegate(System.IntPtr w, System.IntPtr l) { WinRect r; int id;
    if (IsWindowVisible(w) && (IsIconic(w) || GetWindowRect(w, out r) && r.R - r.L >= 200 && r.B - r.T >= 100)) { GetWindowThreadProcessId(w, out id); s.Add(id); } return true; }, System.IntPtr.Zero);
  return s; }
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
$fansHeld = Join-Path $here 'fans-held'   # exists while BladeTune runs the fans
$script:noteMode = ''; $script:noteCpu = ''; $script:noteGpu = ''; $script:noteFan = ''
function Add-SetNote([string]$what, [string]$to) {
  $to = (Get-Culture).TextInfo.ToTitleCase($to.ToLower())
  if ($what -eq 'perf') { $script:noteMode = $to; $script:noteCpu = ''; $script:noteGpu = ''; $script:noteFan = '' }
  elseif ($what -eq 'cpu') { $script:noteMode = 'Custom'; $script:noteCpu = $to } elseif ($what -eq 'gpu') { $script:noteMode = 'Custom'; $script:noteGpu = $to } elseif ($what -eq 'fan') { $script:noteFan = $to }
}
function Get-SetNote {
  if (-not $script:noteMode) { return $null }; if ($script:noteMode -ne 'Custom') { return "$($script:noteMode)///" }
  if ($script:noteCpu -and $script:noteGpu -and $script:noteFan) { return "Custom/$($script:noteCpu)/$($script:noteGpu)/$($script:noteFan)" }; return $null
}
function Use-Mode([string]$mode) { if ($mode -and $mode -ne 'Custom') { Add-SetNote 'perf' $mode } else { $script:noteMode = '' }; $script:synSets = -1 }   # this mode counts from now on, although nothing had to be set
# The fans back to the laptop's own curve (see Fans.cs). Call it with $bhLock in hand.
function Restore-Fans {
  try { $p = Start-Process -FilePath (Join-Path $here 'BladeTune.exe') -ArgumentList '-fans-back' -PassThru -ErrorAction Stop; $null = $p.Handle; if (-not $p.WaitForExit(6000)) { $p.Kill(); [void]$p.WaitForExit(2000); return $false }; return $p.ExitCode -eq 0 } catch { return $false }
}
# BladeTune renews fans-held every few seconds. Not renewed for 45 s at two looks 10 s apart = it was closed the hard way or hangs, so nobody runs the fans any more.
$script:fansNext = [datetime]::MinValue; $script:fansOld = 0
function Step-Fans {
  if ((Get-Date) -lt $script:fansNext) { return }; $script:fansNext = (Get-Date).AddSeconds(10)
  $f = Get-Item -LiteralPath $fansHeld -ErrorAction SilentlyContinue
  if (-not $f -or ((Get-Date).ToUniversalTime() - $f.LastWriteTimeUtc).TotalSeconds -lt 45) { $script:fansOld = 0; return }
  if (++$script:fansOld -lt 2) { return }; $script:fansOld = 0
  $own = $false
  try {
    try { $own = $bhLock.WaitOne(5000) } catch [System.Threading.AbandonedMutexException] { $own = $true }
    if ($own) { $ok = Restore-Fans; Write-Log "BladeTune no longer runs the fans: $(if ($ok) { 'back on the laptop''s own curve' } else { 'could not give them back, trying again' })" }
  } finally { if ($own) { $bhLock.ReleaseMutex() } }
}
function Invoke-Bh {
  if ("$($args[0])" -eq 'set') { $script:sets++; Add-SetNote "$($args[1])" "$($args[-1])" }   # see Step-Synapse
  $own = $false
  try {
    try { $own = $bhLock.WaitOne(5000) } catch [System.Threading.AbandonedMutexException] { $own = $true }
    # while BladeTune's Fans page has the fans in hand, bhelper refuses to set the levels: give them back first, BladeTune takes them again a few seconds later
    if ($own -and "$($args[0])" -eq 'set' -and "$($args[1])" -in 'cpu', 'gpu', 'fan' -and (Test-Path -LiteralPath $fansHeld)) { $null = Restore-Fans }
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
  if ($trigger -like 'benchmark: *') {
    $m = if ($exe -match $CpuBenchmarks -and $l.Modes.ContainsKey('Boost')) { 'Boost' } else { 'Full' }
    $p = if ($l.Modes.ContainsKey($m)) { $l.Modes[$m].Clone() } else { @{ Kind = 'custom'; Cpu = 'high'; Gpu = 'high'; Fans = 'max' } }
    $p.Name = Get-GameKey $trigger; $p.Mode = $m; return $p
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
    if ($mode -eq $want) { Write-Log "$word ($trigger): listed as $want, already there"; Use-Mode $want; return }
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
  # after "set perf custom" the laptop can report GPU High but still hold the GPU at its Low limit
  # (seen on a Blade 16 with an RTX 4090), so the levels always follow the switch.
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
#   Custom + GPU High or Medium -> the enforced GPU limit must be within 5 W of "gpuWatts" in config.json (not checked until that is measured)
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
    $need = switch ($gpu) { 'High' { [math]::Max(0, (Get-Watts 'high') - 5) } 'Medium' { [math]::Max(0, (Get-Watts 'medium') - 5) } default { 0 } }
    if (-not (Test-OnAC)) { $need = 0 }   # on battery the laptop itself holds the GPU much lower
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
  if ($script:synGuard) { Write-Log ("  still not right, Synapse is just starting or closing: " + ($p -join '; ') + '. Put back in a moment'); return }
  Write-Log ("  PROBLEM, still not right after fixing: " + ($p -join '; ') + " ($script:lastState)")
  Show-Toast 'BladeTune: performance mode problem' (($p -join '; ') + '. Run Check.ps1 for details.')
}

# Charger plugged in or unplugged (also called once at start if on battery)
function Set-PowerSourceMode([bool]$ac) {
  if (Test-Path $hold) { Write-Log ("power: {0}, ON HOLD, not changing anything" -f $(if ($ac) { 'plugged in' } else { 'on battery' })); return }
  if ($script:quietOn) { Set-CpuCap $false; $script:batteryOwned = $false; Set-Quiet $(if ($ac) { 'plugged in' } else { 'on battery' }); return }
  Clear-Work; Clear-Movie
  $mode = Get-PerfMode
  if ($ac) { Set-CpuCap $false }
  if (-not $ac) {
    if ($script:active -and (Test-BatteryGames) -and (Get-GameProfile $script:active)) {
      # unplugged in the middle of a game: treated as a new start, so it gets the battery version of its own mode
      Write-Log "on battery: game still running ($script:active), keeping its mode"; $script:active = $null; return
    }
    if ($mode -eq 'Silent') { Write-Log "on battery: already Silent, leaving it"; Use-Mode 'Silent'; $script:batteryOwned = $false; return }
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
    } elseif ($mode -eq 'Balanced') { Write-Log "plugged in: already Balanced"; Use-Mode 'Balanced'; Confirm-PerfState 'Balanced' }
    else {
      if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
      Write-Log ("plugged in: {0} -> Balanced" -f $(if ($mode) { $mode } else { 'unknown mode' })); Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced'
    }
  }
}

# Script started (sign-in) while already plugged in: if the charger went in while signed out,
# the laptop is still in Silent or the battery mode, so apply the normal plugged-in setup. Balanced and Custom are left alone.
# except after a new sign-in or a PC restart. A Custom mode is then Synapse's own saved one, not a pick, so it always starts on Balanced.
function Test-NewSignIn {      # Windows gives every sign-in its own number; the last one seen is kept in signed-in.txt
  try {
    $id = "$(& "$env:SystemRoot\System32\whoami.exe" /logonid 2>$null)".Trim(); if ($id -notmatch '^S-1-5-5-\d+-\d+$') { return $false }
    $id += ' ' + (Get-CimInstance Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime.ToString('yyyy-MM-ddTHH:mm')
    $f = Join-Path $here 'signed-in.txt'; $old = if (Test-Path $f) { "$(Get-Content $f -TotalCount 1)".Trim() } else { '' }
    if ($old -ne $id) { Set-Content -Path $f -Value $id -Encoding ASCII -ErrorAction Stop }
    if ($old -eq '' -or $old -eq $id) { return $false }
    $o = $old -split ' '; $n = $id -split ' '      # a clock correction can shift the boot time a little: same sign-in
    try { if ($o[0] -eq $n[0] -and [math]::Abs(([datetime]$n[1] - [datetime]$o[1]).TotalMinutes) -le 5) { return $false } } catch {}
    return $true
  } catch { return $false }
}
function Set-StartMode {
  if (Test-Path $hold) { Write-Log "started plugged in: ON HOLD, not changing anything"; if ($script:workLeft -or $script:newSignIn) { $script:owed = $true }; return }
  if ($script:quietOn) { return }   # Step-Quiet has just set Silent
  $mode = Get-PerfMode
  if (-not $mode) { Start-Sleep -Seconds 3; $mode = Get-PerfMode }   # a bad read right after sign-in gets a second try
  if ($mode -eq 'Custom' -and $script:workLeft -and -not $script:leftover) {   # stopped during heavy work: start over from Balanced, unless a mode was picked by hand since
    $script:workOn = @{ Cpu = $script:workLeft[0]; Gpu = $script:workLeft[1] }
    if (Test-WorkMode) { Write-Log 'started plugged in: still on the extra power for heavy work -> Balanced'; Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced'; $script:workOn = $null; return }
    $script:workOn = $null
  }
  if ($mode -eq 'Custom' -and $script:leftover) {   # the watcher was stopped while a game ran: its mode is still on, so the normal end of a game deals with it
    Write-Log "started plugged in: still in the mode of $script:leftover"
    $script:active = $script:leftover; $script:owned = $true; $script:lastSeen = Get-Date
    try { Set-Content -Path $stateFile -Value $script:active -Encoding UTF8 } catch {}; return
  }
  if ($script:newSignIn) {      # a game that already runs was looked for before this (see the main loop)
    if ($mode -eq 'Balanced') { Write-Log 'signed in: already Balanced'; Use-Mode 'Balanced'; return }      # and it stays Balanced when Synapse starts a moment later
    Write-Log "signed in: it was $(if ($mode) { $mode } else { 'an unknown mode' }), BladeTune starts on Balanced"; Set-PowerSourceMode $true; return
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

# A game that hangs while it closes stays in the process list without a window (Dark Souls II, 2026-12-29: over an hour, one core busy). So a
# program without a window only counts for this long after its start or its last window, unless it is the one in front.
$NoWindowSeconds = 60
$script:winSeen = @{}
function Find-Trigger {
  Update-GameRoots
  $fallback = $null   # a game-folder program without a window (prefer the one with a window, i.e. the game itself)
  $bench = -not (Test-Path $workOff)
  $seenNow = @{}; $now = Get-Date; $front = $null; $open = [BladeTuneWatcher.Shell]::WithWindow()
  $found = @()        # with two games open: the one in front, else the one already in use, else the first
  foreach ($p in [System.Diagnostics.Process]::GetProcesses()) {
    $name = $p.ProcessName
    if ($name -match $CreativeNames) { $t = "creative app: $name"; $known = Get-GameProfile $t; if ($known -and $known.Kind -eq 'ignore') { continue }; return $t }
    $path = [BladeTuneWatcher.Shell]::ImagePath($p.Id)
    if (-not $path) { continue }
    $ignored = $false
    foreach ($r in $IgnoreRoots) { if ($path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) { $ignored = $true; break } }
    if ($ignored -or $name -match $HelperNames -or $path -match $ToolPaths) { continue }
    $t = $null
    if ($bench -and ($name -match $CpuBenchmarks -or $name -match $Benchmarks -or $path -like '*\Unigine\*')) { $t = "benchmark: $path" }
    else { foreach ($r in $GameRoots) { if ($path.StartsWith($r, [StringComparison]::OrdinalIgnoreCase)) { $t = "game: $path"; break } } }
    if (-not $t) { continue }
    $known = Get-GameProfile $t; if ($known -and $known.Kind -eq 'ignore') { continue }
    $ended = $false; try { $ended = $p.HasExited } catch {}   # Windows can keep listing a crashed game that has already ended
    if ($ended) { continue }
    $win = $open.Contains($p.Id)
    $k = "$($p.Id) $name"
    if ($win) { $seenNow[$k] = $now; $found += $t; continue }
    $last = $script:winSeen[$k]; if (-not $last) { $last = $now; try { $last = $p.StartTime } catch {} }
    $seenNow[$k] = $last
    if ($t -notlike 'benchmark: *' -and ($now - $last).TotalSeconds -gt $NoWindowSeconds) {   # some benchmarks run in a terminal, without a window of their own
      if ($null -eq $front) { $front = [string][BladeTuneWatcher.Shell]::ForegroundPath() }
      if ($path -ne $front) { if ($script:active -eq $t -and $script:stuckTold -ne $k) { $script:stuckTold = $k; Write-Log "$name has no window but is still running: counts as closed" }; continue }
    }
    $mine = $script:activeKey -and (Get-GameKey $t) -eq $script:activeKey   # of several, the game already in use
    if (-not $fallback -or ($mine -and (Get-GameKey $fallback) -ne $script:activeKey)) { $fallback = $t }
  }
  $script:winSeen = $seenNow
  if ($found.Count -gt 1) {
    $front = [BladeTuneWatcher.Shell]::ForegroundPath()
    foreach ($t in $found) { if (($t -replace '^[^:]+: ', '') -eq $front) { return $t } }
    foreach ($t in $found) { if ($script:activeKey -and (Get-GameKey $t) -eq $script:activeKey) { return $t } }
  }
  if ($found.Count) { return $found[0] }
  if ($fallback) { return $fallback }
  $state = 0
  if ([BladeTuneWatcher.Shell]::SHQueryUserNotificationState([ref]$state) -eq 0 -and $state -eq 3) {
    $path = [BladeTuneWatcher.Shell]::ForegroundPath()
    if ($path -and $MoviePlayers -contains [IO.Path]::GetFileNameWithoutExtension($path)) { return $null }   # a movie is not a game
    if ($path) { $t = "full-screen: $path"; $known = Get-GameProfile $t; if ($known -and $known.Kind -eq 'ignore') { return $null }; return $t }
  }
  return $null
}

# ---- heavy work without a game: more power for as long as it lasts ----
function Get-CpuWatts { [BladeTuneWatcher.Load]::CpuWatts() }
function Get-Busiest { [BladeTuneWatcher.Load]::Busiest() }
function Get-GpuLoad {   # watts and limit; nvidia-smi would wake up a sleeping chip, so it is only asked while the chip is busy
  if ([BladeTuneWatcher.Load]::GpuBusy() -lt 50) { return 0, 0 }
  $v = ((& nvidia-smi --query-gpu=power.draw,enforced.power.limit --format=csv,noheader,nounits 2>$null) | Select-Object -First 1) -split ',\s*'
  return ($v[0] -as [double]), ($v[1] -as [double])
}
function Reset-Work {
  $script:workCpu = New-Object 'Collections.Generic.List[object]'; $script:workGpu = New-Object 'Collections.Generic.List[object]'
  $script:workScan = 0; [void](Get-CpuWatts); $script:workLast = Get-Date
}
function Add-WorkSample($list, [bool]$held, [bool]$busy) {
  $list.Add([pscustomobject]@{ T = Get-Date; Held = $held; Busy = $busy })
  while ($list.Count -and ((Get-Date) - $list[0].T).TotalSeconds -gt $WorkDownSeconds + 30) { $list.RemoveAt(0) }
}
function Test-WorkHeld($list, [int]$seconds) {   # at the limit, nearly all the time, with at least one reading per so many seconds
  $from = (Get-Date).AddSeconds(-$WorkUpSeconds); if (-not $list.Count -or $list[0].T -gt $from) { return $false }
  $r = @($list | Where-Object { $_.T -gt $from }); return $r.Count -ge [math]::Floor($WorkUpSeconds / $seconds) -and @($r | Where-Object { $_.Held }).Count -ge $r.Count * 0.8
}
function Test-WorkQuiet($list, [double]$share = 0.1) {   # a short burst doesn't count as work
  $from = (Get-Date).AddSeconds(-$WorkDownSeconds); if (-not $list.Count -or $list[0].T -gt $from) { return $false }
  $r = @($list | Where-Object { $_.T -gt $from }); return @($r | Where-Object { $_.Busy }).Count -le $r.Count * $share
}
function Clear-Work { $script:workOn = $null; Remove-Item $workFile -ErrorAction SilentlyContinue }
# Is the laptop still in the state this script left it in? $null = could not be read
# The mode that is on, as "Custom/High/Low/Enable"; $null when it can't be read
function Get-Levels {
  $st = Invoke-Bh status 2>&1 | Out-String; if ($st -notmatch 'Performance:\s*(\w+)') { return $null }; $r = @($Matches[1])
  foreach ($k in 'CPU Boost', 'GPU Boost', 'Max Fan') { $r += if ($r[0] -eq 'Custom' -and $st -match "${k}:\s*(\w+)") { $Matches[1] } else { '' } }
  return $r -join '/'
}
# On battery Synapse can put Razer's own battery mode on (2027-01-01, opening its window did), which bhelper can't name: everything else is there, only the mode is
# missing. Three reads in a row must say so. Only for noticing what Synapse did: it never counts as the mode that was picked.
function Get-SynapseLevels {
  $is = Get-Levels; if ($is -or (Test-OnAC)) { return $is }
  for ($i = 0; $i -lt 2; $i++) { Start-Sleep -Milliseconds 300; $st = Invoke-Bh status 2>&1 | Out-String; if ($st -match 'Performance:\s*\w' -or $st -match 'error' -or $st -notmatch 'Max Fan:\s*\w') { return $null } }
  return 'Battery///'
}
function Set-Levels([string]$levels) {
  $v = $levels -split '/'
  if ($v[0] -ne 'Custom') { Invoke-Bh set perf $v[0].ToLower() 2>&1 | Out-Null; return }
  Invoke-Bh set perf custom 2>&1 | Out-Null; Invoke-Bh set cpu $v[1].ToLower() 2>&1 | Out-Null; Invoke-Bh set gpu $v[2].ToLower() 2>&1 | Out-Null
  Invoke-Bh set fan max $(if ($v[3] -eq 'Enable') { 'enable' } else { 'disable' }) 2>&1 | Out-Null
}
function Get-LevelText([string]$levels) { $v = $levels -split '/'; if ($v[0] -eq 'Custom') { "CPU $($v[1].ToLower()), GPU $($v[2].ToLower())" } else { $v[0] } }
# Know the mode before Synapse touches it: read right after every change made here or in BladeTune. Any other change (picked in Synapse)
# counts once it has been there for 10 seconds, because Synapse also changes the mode by itself just before it closes.
function Read-Synapse {
  $note = $null
  if ((Test-Path $pickFile) -and (Get-Item $pickFile).LastWriteTime -gt $script:synRead) { $note = "$(Get-Content $pickFile -TotalCount 1 -ErrorAction SilentlyContinue)".Trim(); if ($note -notmatch '^\w+/\w*/\w*/\w*$') { $note = $null } }
  elseif ($script:synSets -ne $script:sets) { $note = Get-SetNote }
  if ($note) {      # what was asked for counts; if the laptop says something else and that stays for 10 s, that counts
    $script:synRead = Get-Date; $script:synSets = $script:sets; $script:synPend = $null; $script:synWas = $note
    if (-not $script:synGuard) { $is = Get-Levels; if ($is -and $is -ne $note) { $script:synPend = $is; $script:synPendAt = Get-Date } }; return
  }
  $script:synRead = Get-Date; $script:synSets = $script:sets; $script:synPend = $null; $script:synWas = $null
  for ($i = 0; $i -lt 3 -and -not $script:synWas; $i++) { if ($i) { Start-Sleep -Milliseconds 300 }; $script:synWas = Get-Levels }
}
function Test-SynapseStale { $script:synSets -ne $script:sets -or ((Test-Path $pickFile) -and (Get-Item $pickFile).LastWriteTime -gt $script:synRead) }
function Step-SynapsePick {
  $script:synRead = Get-Date; $is = Get-Levels; if (-not $is) { return }
  if (-not $script:synWas) { $script:synWas = $is }
  if ($is -eq $script:synWas) { $script:synPend = $null }
  elseif ($is -ne $script:synPend) { $script:synPend = $is; $script:synPendAt = Get-Date }
  elseif (((Get-Date) - $script:synPendAt).TotalSeconds -ge 10) { $script:synWas = $is; $script:synPend = $null }
}
function Set-SynapseBack { Set-Levels $script:synWas; $script:synSets = $script:sets; Start-Sleep -Milliseconds 700; return (Get-Levels) }   # not a new mode, so nothing to read again
# When did Synapse start? MinValue = it isn't running
function Get-SynapseStart {
  $t = [datetime]::MinValue
  foreach ($p in @(Get-Process -Name RazerAppEngine -ErrorAction SilentlyContinue)) { try { if ($t -eq [datetime]::MinValue -or $p.StartTime -lt $t) { $t = $p.StartTime } } catch {} }
  return $t
}
function Start-SynapseGuard { $script:synGuard = Get-Date; $script:synFixes = 0; $script:synFrom = ''; $script:synLast = $null; $script:synPend = $null; $script:synUntil = [datetime]::MinValue }
# Synapse closed, started or restarted. Closing it resets the laptop; starting it runs through all the modes and then
# sets its own, about 15 s in. So for 30 s every change is put back, and up to 90 s while its window is not open (nobody can have picked there).
function Step-SynapseGuard([bool]$shown) {
  $script:synBusy = $false; $age = ((Get-Date) - $script:synGuard).TotalSeconds
  if (Test-SynapseStale) { Read-Synapse; $script:synLast = $null; $script:synFixes = 0; return }      # a new mode from here or from BladeTune: that one counts now
  if (-not $script:synWas) { if (((Get-Date) - $script:synApp).TotalSeconds -ge 20) { Read-Synapse }; if (-not $script:synWas -and $age -ge $SynapseSettle) { $script:synGuard = $null; $script:synShown = $shown }; return }      # nothing known yet (sign-in): wait until Synapse is done
  $is = Get-SynapseLevels
  if ($age -ge $SynapseSettle -or ($age -ge $SynapseStart -and $shown)) {
    if (-not $is -and $age -lt $SynapseSettle + 20) { return }
    $script:synGuard = $null; $script:synShown = $shown -and ((Get-Date) - $script:synWin).TotalSeconds -ge 10; $what = if ($script:synApp -eq [datetime]::MinValue) { 'closed' } else { 'started' }
    if ($script:synFixes -and $is -eq $script:synWas) { Write-Log "Synapse $what and changed the mode: $($script:synWas) -> $($script:synFrom). Put back" }
    elseif ($script:synFixes -and -not ($shown -and -not $script:synShown)) {      # its window just opened: the rule for that takes over
      Write-Log "  PROBLEM: Synapse $what and changed the mode: $($script:synWas) -> $($script:synFrom). Putting it back did not work, it is $is"
      Show-Toast 'Synapse changed the performance mode' "BladeTune could not put $(Get-LevelText $script:synWas) back. Pick the mode again."
    }
    return
  }
  if (-not $is) { return }                                                        # Synapse is talking to the laptop: next time
  if ($is -eq $script:synWas) { $script:synLast = $null; return }
  if (Test-Path $hold) { Write-Log "Synapse changed the mode: $($script:synWas) -> $is. ON HOLD, leaving it"; $script:synGuard = $null; $script:synShown = $shown; return }
  $script:synBusy = $true
  if ($is -ne $script:synLast) { $script:synLast = $is; return }                  # still changing: wait until it stays the same for a moment
  if (-not $script:synFixes) { $script:synFrom = $is }
  $script:synFixes++; $script:synLast = $null; [void](Set-SynapseBack)
}
# Since 2027-01-01: also put the mode back when Synapse turns Razer's battery mode on by itself, with its window closed. Looks every 30 s on battery.
# Seen while its window was open and its first 45 s were over = picked there: that stays. After 3 times in 5 minutes it stays too.
function Step-SynapseBattery([bool]$shown) {
  if (Test-OnAC) { $script:synBat = ''; return }
  if (((Get-Date) - $script:synBatAt).TotalSeconds -lt $(if ($shown) { 4 } else { 30 })) { return }; $script:synBatAt = Get-Date
  if ((Get-SynapseLevels) -ne 'Battery///') { $script:synBat = ''; return }
  if ($shown) { $script:synBat = 'picked'; return }
  if ($script:synBat -or -not $script:synWas -or (Test-Path $hold)) { return }
  $script:synBatBack = @($script:synBatBack | Where-Object { ((Get-Date) - $_).TotalMinutes -lt 5 })
  if ($script:synBatBack.Count -ge 3) { $script:synBat = 'left'; Write-Log "  PROBLEM: Razer's battery mode came back 3 times in 5 minutes, leaving it"; return }
  $script:synBatBack += Get-Date; $now = Set-SynapseBack
  if ($now -eq $script:synWas) { Write-Log "Synapse turned Razer's battery mode on by itself: $($script:synWas) put back" } else { Write-Log "  PROBLEM: Synapse turned Razer's battery mode on by itself. Putting $($script:synWas) back did not work, it is $now" }
}
function Step-Synapse {
  $shown = [BladeTuneWatcher.Shell]::Shown($SynapseTitle); $app = Get-SynapseStart
  if (-not $shown) { $script:synWin = $null } elseif (-not $script:synWin) { $script:synWin = Get-Date }
  if ($app -ne $script:synApp) { $script:synApp = $app; Start-SynapseGuard }
  if ($script:synGuard) { Step-SynapseGuard $shown; return }
  $script:synBusy = $false
  if (Test-SynapseStale) { Read-Synapse; if (-not $shown) { $script:synShown = $false; return } }
  if (-not $shown) {
    Step-SynapseBattery $false
    if ($script:synShown -or $script:synPend -or ((-not $script:active -or -not $script:synWas) -and ((Get-Date) - $script:synRead).TotalSeconds -ge 30)) { Step-SynapsePick }
    $script:synShown = $false; return
  }
  # its window just opened: that can change the mode too, once
  if (-not $script:synShown) {
    $script:synShown = $true; $script:synUntil = (Get-Date).AddSeconds($SynapseSeconds); $script:synTries = 0
    if ($script:synPend -and ((Get-Date) - $script:synPendAt).TotalSeconds -ge 4) { $script:synWas = $script:synPend }; $script:synPend = $null      # picked in Synapse just before its window was closed
  }
  if ((Get-Date) -gt $script:synUntil) { Step-SynapseBattery $true; if ($script:synPend -or ((Get-Date) - $script:synRead).TotalSeconds -ge 4) { Step-SynapsePick }; return }
  if (-not $script:synWas) { Read-Synapse; return }
  $is = Get-SynapseLevels; $was = $script:synWas; if (-not $is -or $is -eq $was) { return }
  if (Test-Path $hold) { $script:synUntil = [datetime]::MinValue; Write-Log "Synapse opened and changed the mode: $was -> $is. ON HOLD, leaving it"; return }
  $script:synTries++; $now = Set-SynapseBack
  if ($now -eq $was) {
    $script:synUntil = [datetime]::MinValue; Write-Log "Synapse opened and changed the mode: $was -> $is. Put back"
    Show-Toast 'Synapse changed the performance mode' "Opening it switched to $(Get-LevelText $is). BladeTune put $(Get-LevelText $was) back."
  } elseif ($script:synTries -ge 5) {
    $script:synUntil = [datetime]::MinValue; Write-Log "  PROBLEM: Synapse opened and changed the mode: $was -> $is. Putting it back did not work, it is $now"
    Show-Toast 'Synapse changed the performance mode' "Opening it switched to $(Get-LevelText $is), and BladeTune could not switch back. Close Synapse and pick the mode again."
  }
}

# Backup looks after this script started: is the laptop really in the mode it should be in? A game: its own mode. No game after
# a new sign-in: Balanced, or Silent on battery. Quiet mode: Silent. Left alone: a mode picked in BladeTune, and everything once Synapse's window was open.
# The same after the charger went in or out: Synapse then puts its own saved mode on, sometimes just after this script set the right one.
$StartChecks = @(30, 60, 120); $PlugChecks = @(4, 10, 25)      # seconds
function Start-PlugCheck($at) { $script:startedAt = $at; $script:startLeft = $PlugChecks; $script:startHand = $false; $script:plugCheck = $true }
function Step-StartCheck([bool]$ac) {
  if (-not $script:startLeft.Count) { return }
  if ($script:synWin -and -not ($script:plugCheck -and $script:startLeft[0] -le 10 -and $script:synWin -le $script:startedAt)) { $script:startHand = $true }      # a window that was open before says little within seconds of plugging in
  if (((Get-Date) - $script:startedAt).TotalSeconds -lt $script:startLeft[0] -or $script:synBusy) { return }
  $at = $script:startLeft[0]; $script:startLeft = @($script:startLeft | Select-Object -Skip 1)
  if ($script:startHand -or (Test-Path $hold) -or $script:movieWas -or $script:workOn -or $script:workBlock) { return }
  $p = if ($script:active) { Get-GameProfile $script:active } else { $null }
  $want = if ($script:quietOn -or (-not $ac -and -not ($p -and (Test-BatteryGames)))) { 'Silent' } elseif ($p) { switch ($p.Kind) { 'custom' { 'Custom' } 'silent' { 'Silent' } default { 'Balanced' } } } else { 'Balanced' }
  if ($want -eq 'Custom' -and -not $script:gameProfile) { return }
  if (-not $p -and -not $script:quietOn) {
    if (-not $script:newSignIn -and (-not $script:plugCheck -or $script:active)) { return }      # a game that is not on the list keeps what it has
    if ((Test-Path $pickFile) -and (Get-Item $pickFile).LastWriteTime -gt $script:startedAt) { return }
  }
  $bad = Test-PerfState $want; $bad = @($bad | Where-Object { $_ -notmatch 'power limit' })
  if (-not $bad.Count) { if ($want -ne 'Custom') { Use-Mode $want }; Write-Log "check after $at s$(if ($script:plugCheck) { ' on the new power source' }): right ($script:lastState)"; return }
  Write-Log "check after $at s$(if ($script:plugCheck) { ' on the new power source' }): should be $want$(if ($p) { ' for the game' })"
  if ($want -ne 'Custom' -and $script:lastState -match '^mode Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
  Confirm-PerfState $want
}

function Test-WorkMode {
  $st = Invoke-Bh status 2>&1 | Out-String; if ($st -notmatch 'Performance:\s*(\w+)') { return $null }; $mode = $Matches[1]
  if (-not $script:workOn) { return $mode -eq 'Balanced' }
  $c = if ($st -match 'CPU Boost:\s*(\w+)') { $Matches[1] }; $g = if ($st -match 'GPU Boost:\s*(\w+)') { $Matches[1] }; $f = if ($st -match 'Max Fan:\s*(\w+)') { $Matches[1] }
  return $mode -eq 'Custom' -and $c -eq $script:workOn.Cpu -and $g -eq $script:workOn.Gpu -and $f -ne 'Enable'
}
function Test-WorkByHand {   # $true = someone picked another mode: leave it alone until the work is done
  $ok = Test-WorkMode; if ($null -eq $ok) { return $null }; if ($ok) { $script:workHand = $null; return $false }
  if (-not $script:workHand -or ((Get-Date) - $script:workHand).TotalSeconds -gt 40) { $script:workHand = Get-Date }; if (((Get-Date) - $script:workHand).TotalSeconds -lt 8) { return $null }; $script:workHand = $null
  Write-Log "heavy work: the mode was picked by hand, leaving it"; $script:workBlock = $true; Clear-Work; return $true
}
# medium/medium is what Balanced gives, so that means: back to Balanced
function Set-Work([string]$cpu, [string]$gpu) {
  if ((Test-WorkByHand) -ne $false) { return }
  $on = $script:workOn
  if ($cpu -eq 'medium' -and $gpu -eq 'medium') { Write-Log 'heavy work is over: Custom -> Balanced'; Clear-Work; Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced'; return }
  $whoC = if ($cpu -ne 'high') { '' } elseif ($on -and $on.Cpu -eq 'high') { $on.WhoCpu } else { Get-Busiest }
  $whoG = if ($gpu -ne 'high') { '' } elseif ($on -and $on.Gpu -eq 'high') { $on.WhoGpu } else { [BladeTuneWatcher.Load]::GpuTop }
  Write-Log "heavy work: CPU $cpu$(if ($whoC) { " ($whoC)" }), GPU $gpu$(if ($whoG) { " ($whoG)" }), normal fans"
  $script:workOn = @{ Cpu = $cpu; Gpu = $gpu; WhoCpu = $whoC; WhoGpu = $whoG }
  try { [IO.File]::WriteAllText($workFile, "$cpu`t$gpu`t$whoC`t$whoG") } catch {}
  $script:gameProfile = @{ Kind = 'custom'; Cpu = $cpu; Gpu = $gpu; Fans = 'auto' }   # Set-ProfileLevels and the check below read it
  try { if ($on) { Set-ProfileLevels } else { Set-PerfMode 'custom' }; Confirm-PerfState 'Custom' } finally { $script:gameProfile = $null }
}
function Step-Work {   # every scan while no game runs, plugged in, not on hold
  if (Test-Path $workOff) { if ($script:workOn) { Set-Work 'medium' 'medium' }; $script:workBlock = $false; $script:workLast = [datetime]::MinValue; return }
  if (((Get-Date) - $script:workLast).TotalSeconds -gt 20) { Reset-Work; return }   # back from a game, the battery, a hold or sleep: start over
  $w = Get-CpuWatts; $held = $w -ge $WorkCpuWatts
  if ($held -and -not ($script:workCpu.Count -and $script:workCpu[$script:workCpu.Count - 1].Held)) { [BladeTuneWatcher.Load]::Mark() }
  Add-WorkSample $script:workCpu $held ($w -ge $WorkCpuQuiet)
  if ($script:workScan % 3 -eq 0) { $gw, $gl = Get-GpuLoad; Add-WorkSample $script:workGpu ($gl -ge 60 -and $gw -ge $gl - $WorkGpuRoom) ($gw -ge $WorkGpuQuiet) }
  $script:workScan++; $script:workLast = Get-Date
  $on = $script:workOn; $quietC = Test-WorkQuiet $script:workCpu 0.5; $quietG = Test-WorkQuiet $script:workGpu
  if ($script:workBlock) { if ($quietC -and $quietG) { $script:workBlock = $false }; return }
  if ($on -and ($script:workScan % 5 -eq 0 -or $script:workHand) -and (Test-WorkByHand)) { return }
  $cpu = if ($on) { $on.Cpu } else { 'medium' }; $gpu = if ($on) { $on.Gpu } else { 'medium' }; $old = "$cpu/$gpu"
  if ($cpu -ne 'high') { if (Test-WorkHeld $script:workCpu 3) { if ((Get-Busiest) -in $WorkIgnore) { $script:workCpu.Clear(); [BladeTuneWatcher.Load]::Mark() } else { $cpu = 'high' } } } elseif ($quietC) { $cpu = 'medium' }
  if ($gpu -ne 'high') { if (Test-WorkHeld $script:workGpu 8) { $gpu = 'high' } } elseif ($quietG) { $gpu = 'medium' }
  if ("$cpu/$gpu" -ne $old) { Set-Work $cpu $gpu; $script:workLast = Get-Date }
}

# ---- a movie: Silent for as long as it plays and no game runs (see the Movies rule at the top) ----
function Test-Movie {
  foreach ($n in $MoviePlayers) { foreach ($p in [System.Diagnostics.Process]::GetProcessesByName($n)) {
    $ended = $false; $title = ''; try { $ended = $p.HasExited; $title = $p.MainWindowTitle } catch {}
    if (-not $ended -and $title -ne $MovieIdleTitle) { return $true }
  } }
  return $false
}
function Clear-Movie { $script:movieWas = ''; $script:movieCount = 0 }
function Step-Movie {   # every scan while no game runs, plugged in, not on hold
  $is = -not (Test-Path $movieOff) -and (Test-Movie)
  if ($is -eq [bool]$script:movieWas) { $script:movieCount = 0; return }
  $script:movieCount++; if ($script:movieCount -lt $(if ($is) { 2 } else { 4 })) { return }   # the next video in a playlist is not the end
  $script:movieCount = 0
  if ($is) {
    $was = if ($script:workOn -and (Test-WorkMode)) { 'Balanced///' } else { Get-Levels }
    if (-not $was) { return }                                                                 # could not be read: again at the next scans
    Clear-Work; $script:movieWas = $was
    if ($was -like 'Silent/*') { Write-Log 'movie: already Silent, leaving it'; return }
    if ($was -like 'Custom/*') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
    Write-Log "movie: $(Get-LevelText $was) -> Silent"; Set-PerfMode 'silent'; Confirm-PerfState 'Silent'
    return
  }
  $was = $script:movieWas; Clear-Movie
  if ($was -like 'Silent/*') { Write-Log 'movie is over: it was Silent before, leaving it'; return }
  $now = Get-PerfMode
  if ($now -and $now -ne 'Silent' -and -not ($script:synGuard -and $script:synWas -like 'Silent/*')) { Write-Log "movie is over: $now was picked by hand, leaving it"; return }
  Write-Log "movie is over: Silent -> $(Get-LevelText $was)"; Set-Levels $was; Confirm-PerfState ($was -split '/')[0]
}
# A game takes over from a movie. It gets its own mode; one without a mode must not be stuck in Silent, now or after it closes.
function Stop-Movie([string]$trigger, [bool]$ac) {
  $was = $script:movieWas; Clear-Movie
  if ($was -like 'Silent/*' -or -not $ac) { return }
  $p = Get-GameProfile $trigger
  if ((Test-Path $hold) -or ($p -and $p.Kind -eq 'silent')) { $script:owned = $true; return }      # Balanced again when the game closes
  if (-not $p -and (($script:synGuard -and $script:synWas -like 'Silent/*') -or (Get-PerfMode) -eq 'Silent')) { Write-Log "movie: a game without a mode started, Silent -> $(Get-LevelText $was)"; Set-Levels $was; Confirm-PerfState ($was -split '/')[0] }
}

# ---- quiet mode: Silent for everything until it is over (see the Quiet rule at the top) ----
function Set-Quiet([string]$why) {
  $mode = Get-PerfMode
  if ($mode -eq 'Silent') { Write-Log "${why}: quiet mode, already Silent"; Use-Mode 'Silent'; return }
  if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }   # only possible while still in Custom
  Write-Log ("{0}: quiet mode, {1} -> Silent" -f $why, $(if ($mode) { $mode } else { 'unknown mode' })); Set-PerfMode 'silent'; Confirm-PerfState 'Silent'
}
# Was the PC turned off or restarted since then? Windows notes every start: 0 = full, 1 = fast startup (a normal "Shut down"), 2 = back from hibernation, which doesn't count
function Test-PowerCycle([datetime]$since) {
  try { return @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Boot'; Id = 27; StartTime = $since } -ErrorAction Stop | Where-Object { @(0, 1) -contains [int]$_.Properties[0].Value }).Count -gt 0 }
  catch { if ("$($_.FullyQualifiedErrorId)" -like 'NoMatchingEventsFound*') { return $false } }
  try { return (Get-CimInstance Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime -gt $since } catch { return $false }
}
function Read-Quiet([string]$text) {
  $f = $text -split "`t"; $c = [Globalization.CultureInfo]::InvariantCulture; if ($f.Count -ne 3) { return $null }
  try {
    $q = @{ Kind = $f[0]; Since = [datetime]::ParseExact($f[2], 'yyyy-MM-ddTHH:mm:ss', $c); Until = [datetime]::MaxValue }
    if ($q.Kind -eq 'time') { $q.Until = [datetime]::ParseExact($f[1], 'yyyy-MM-ddTHH:mm:ss', $c) } elseif (@('power', 'manual') -notcontains $q.Kind) { return $null }
    return $q
  } catch { return $null }
}
function Step-Quiet {   # every scan, before everything else
  $text = ''
  if (Test-Path -LiteralPath $quietFile) { try { $text = [IO.File]::ReadAllText($quietFile).Trim([char]0xFEFF, "`r", "`n", ' ') } catch { return } }   # being written right now: at the next scan
  $new = $text -ne $script:quietText; $script:quietText = $text
  $q = if ($text) { Read-Quiet $text } else { $null }
  if ($text -and -not $q -and $new) { Write-Log 'quiet.txt is not understood, so there is no quiet mode' }
  $over = $q -and ((Get-Date) -ge $q.Until -or ($q.Kind -ne 'manual' -and $new -and (Test-PowerCycle $q.Since)))   # a power cycle ends this script too, so one look at a file it has not seen yet is enough
  if ($q -and -not $over) {
    if (-not $script:quietOn) {
      $script:quietOn = $true; $script:quietWait = $false; Write-Log ("quiet mode is on" + $(if ($q.Kind -eq 'time') { ' until {0:MM-dd HH:mm}' -f $q.Until } elseif ($q.Kind -eq 'power') { ' until the PC is powered on again' }))
      Clear-Work; Clear-Movie; Set-CpuCap $false; $script:gameProfile = $null; $script:usedLift = ''; $script:batteryOwned = $false; Remove-Item $liftFile -ErrorAction SilentlyContinue
      if (Test-Path $hold) { Write-Log '  ON HOLD, not changing anything'; $script:owed = $true } else { Set-Quiet 'now' }
    }
    return
  }
  if ($over) {
    if ($script:quietOn -and $script:active) { if (-not $script:quietWait) { $script:quietWait = $true; Write-Log 'quiet mode: the time is up, it ends when the game closes' }; return }
    Remove-Item -LiteralPath $quietFile -Force -ErrorAction SilentlyContinue; if (Test-Path -LiteralPath $quietFile) { return }; $script:quietText = ''
  }
  if (-not $script:quietOn) { if ($over) { Write-Log $(if ($q.Kind -eq 'power' -or (Get-Date) -lt $q.Until) { 'quiet mode is over: the PC was powered on again' } else { 'quiet mode is over: its time ran out while the PC was off' }) }; return }   # just started: the normal start-up takes it from here
  $script:quietOn = $false; $script:quietWait = $false; Write-Log 'quiet mode is over'
  if (Test-Path $hold) { $script:owed = $true; return }
  if ($script:active) { $script:active = $null; return }             # turned off while playing: counts as a new start, so the game gets its own mode
  $now = Get-PerfMode
  if (Test-OnAC) { if ($now -eq 'Silent' -or -not $now -or ($script:synGuard -and $script:synWas -like 'Silent/*')) { Write-Log '  Silent -> Balanced'; Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced' } else { Write-Log "  $now was picked by hand, leaving it"; Use-Mode '' } }
  if ($over) { Show-Toast 'Quiet mode is over' 'The time is up. Games get their own mode and fans again.' }
}

# ---- quiet mode: the laptop screen at 60 Hz ----
$PanelSeconds = 30         # seconds between tries while the laptop screen is off, and between looks whether it still is on
$PanelSettle = 8           # seconds after plugging in or out: Synapse switches the screen then too (60 Hz on battery, the old rate when plugged in), so look after it is done
function Show-Rate([string]$text) { $script:rateText = $text }      # shown at the end of the scan, by Step-Popup
function Step-Panel([bool]$game, [bool]$ac) {   # every scan, once it is known whether a game runs
  if ($null -ne $script:panelAC -and $ac -ne $script:panelAC) { $script:panelNow = $null; $script:panelFix = $true; $script:panelNext = (Get-Date).AddSeconds($PanelSettle) }
  $script:panelAC = $ac
  if (-not (Test-Path -LiteralPath $panelExe) -or (Test-Path $hold) -or (Get-Date) -lt $script:panelNext) { return }
  $want = if ($script:quietOn -and -not (Test-Path -LiteralPath $panelOffFile)) { '60' } else { '' }
  if ($null -eq $script:panelNow -and -not $want -and -not (Test-Path -LiteralPath $panelBack)) { $script:panelNow = '' }   # nothing to undo
  if ($game -and -not ($script:panelFix -and $want)) { return }
  if (-not $want -and -not $ac -and (Test-Path -LiteralPath $panelBack)) { return }   # quiet mode ended on battery: Synapse keeps 60 Hz there, so the old rate waits for the charger
  if ($want -eq $script:panelNow) {
    if (-not $want -or (Get-Date) -lt $script:panelLook) { return }
    $script:panelLook = (Get-Date).AddSeconds($PanelSeconds); & $panelExe read 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 3) { $script:panelNow = $null }          # screen off (docked): it comes back at its normal rate, so set it again then. A rate picked by hand is left alone.
    return
  }
  $out = (& $panelExe $(if ($want) { @('on', $want) } else { 'off' }) 2>&1 | Out-String).Trim(); $code = $LASTEXITCODE
  if ($code -eq 0) { if ($out -match '-> (\d+ Hz)') { Show-Rate $Matches[1] }; $script:panelNow = $want; $script:panelFix = $false; $script:panelTries = 0; $script:panelLook = (Get-Date).AddSeconds($PanelSeconds); Write-Log $(if ($want) { "quiet mode: laptop screen at 60 Hz ($out)" } else { "laptop screen: normal rate again ($out)" }); return }
  $script:panelNext = (Get-Date).AddSeconds($PanelSeconds)
  if ($code -ne 3) { $script:panelTries++; if ($script:panelTries -ge 5) { $script:panelNext = (Get-Date).AddMinutes(10) }; if ($script:panelTries -le 5) { Write-Log "PROBLEM with the screen rate, trying again: $out" } }
}

# ---- a small popup whenever the mode changes ----
# It follows the mode that counts (see Read-Synapse), so putting back what Synapse changed shows nothing. A mode picked in Synapse shows nothing
# either: Synapse has its own message. An empty file named "popup-off" or "toasts-off" = no popups.
function Show-Popup([string]$first, [string]$big, [string]$more) {
  if ((Test-Path (Join-Path $here 'popup-off')) -or (Test-Path (Join-Path $here 'toasts-off')) -or -not (Test-Path -LiteralPath $askApp)) { return }
  try { Start-Process -FilePath $askApp -ArgumentList ('-said "{0}" "{1}" "{2}"' -f ($first -replace '"'), ($big -replace '"'), ($more -replace '"')) } catch { Write-Log ("  (popup failed: " + $_.Exception.Message + ')') }
}
function Get-PopupText([string]$levels) {      # the mode's name, and what it does
  $v = $levels -split '/'; if ($v[0] -ne 'Custom') { return @($v[0], '') }
  $c = "$($v[1])".ToLower(); $g = "$($v[2])".ToLower(); $f = if ($v[3] -eq 'Enable') { 'max' } else { 'auto' }; $text = "CPU $c, GPU $g$(if ($f -eq 'max') { ', max fans' })"
  if ($script:workOn -or ($script:active -and $script:usedLift)) { return @('Extra power', $text) }
  $p = if ($script:active) { Get-GameProfile $script:active } else { $null }
  if ($p -and $p.Kind -eq 'custom' -and (($p.Cpu -eq $c -and $p.Gpu -eq $g -and $p.Fans -eq $f) -or -not (Test-OnAC))) { return @($p.Mode, $text) }
  $modes = (Get-ProfileList).Modes
  foreach ($name in $modes.Keys) { $m = $modes[$name]; if ($m.Kind -eq 'custom' -and $m.Cpu -eq $c -and $m.Gpu -eq $g -and $m.Fans -eq $f) { return @($name, $text) } }
  return @('Custom', $text)
}
function Step-Popup([bool]$ac) {      # at the end of every scan
  $rate = $script:rateText; $script:rateText = ''; $is = $script:synWas; $say = $false
  if ($is -and -not $script:synBusy -and -not (Test-SynapseStale)) {
    $label = if ($is -like 'Custom/*') { $is } else { ($is -split '/')[0] }
    $game = ''; if ($script:active) { $p = Get-GameProfile $script:active; $game = if ($p) { $p.Name } else { Get-GameKey $script:active } }
    $was = $script:popWas; $now = @{ Label = $label; Game = $game; Quiet = $script:quietOn; Movie = [bool]$script:movieWas; Work = [bool]$script:workOn; AC = $ac }
    $mine = $script:sets -ne $script:popSets -or ((Test-Path $pickFile) -and (Get-Item $pickFile).LastWriteTime -gt $script:popAt)
    $script:popWas = $now; $script:popSets = $script:sets; $script:popAt = Get-Date
    $say = if ($was) { $mine -and $label -ne $was.Label } else { $script:newSignIn -or $script:sets -gt 0 }      # the first look: only news after a new sign-in, or when a mode was just set
  }
  if (-not $say) { if ($rate) { Show-Popup 'Screen Refresh Rate' $rate '' }; return }
  if (-not $was) { $was = @{ Game = ''; Quiet = $false; Movie = $false; Work = $false; AC = -not $ac } }
  $power = if ($ac) { 'Plugged in' } else { 'On battery' }
  $first = if ($now.Quiet) { if ($was.Quiet) { 'Quiet mode' } else { 'Quiet mode is on' } } elseif ($game) { $game } elseif ($now.Movie) { 'Movie playing' } elseif ($now.Work) { 'Heavy work' } `
    elseif ($was.Quiet) { 'Quiet mode is over' } elseif ($was.AC -ne $ac) { $power } elseif ($was.Game) { "$($was.Game) closed" } elseif ($was.Movie) { 'Movie is over' } elseif ($was.Work) { 'Heavy work is over' } else { 'Mode changed' }
  $big, $more = Get-PopupText $is
  if ($rate) { $more = if ($more) { "$more, laptop screen at $rate" } else { "Laptop screen at $rate" } }
  Show-Popup $first $big $more
}

# ---- the recorder: start it again if it is gone (it has no one else; see the Recorder rule at the top) ----
function Test-Recorder { $m = $null; try { $on = [Threading.Mutex]::TryOpenExisting($recMutex, [ref]$m) } catch { $on = $true }; if ($m) { $m.Dispose() }; return $on }
function Step-Recorder {
  $now = Get-Date
  if ($now -lt $script:recNext) { return }
  $script:recNext = $now.AddSeconds(10)
  if ((Test-Recorder) -or -not (Test-Path -LiteralPath $recStart)) { $script:recMiss = 0; return }
  $script:recMiss++; if ($script:recMiss -lt 2) { return }             # gone at two looks in a row
  $script:recMiss = 0
  $script:recTries = @($script:recTries | Where-Object { ($now - $_).TotalMinutes -lt 60 })
  if ($script:recTries.Count -ge 3) {
    if (-not $script:recGaveUp) { $script:recGaveUp = $true; Write-Log 'PROBLEM: the recorder keeps stopping (3 restarts in an hour), leaving it off for now'
      Show-Toast 'BladeTune: recorder keeps stopping' 'Games still get their mode, but nothing is recorded or learned for now. BladeTune tries again within an hour.' }
    return
  }
  $script:recGaveUp = $false; $script:recTries += $now; $script:recNext = $now.AddSeconds(60)   # it needs a while to get going
  Write-Log "the recorder had stopped, starting it again ($($script:recTries.Count) of 3 this hour)"
  Start-Process -FilePath 'powershell.exe' -WindowStyle Hidden -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}"' -f $recStart)
}

# one copy only
$created = $false
$mutex = New-Object System.Threading.Mutex($true, 'Local\BladeTuneWatcher', [ref]$created)
if (-not $created) { exit }

if (-not (Test-Path $bhelper)) { Write-Log "bhelper.exe missing, stopping"; exit 1 }
Write-Log "watcher started (pid $PID)"
Set-CpuCap $false   # only does something after a crash or restart in the middle of a game on battery
$leftover = try { ([IO.File]::ReadAllText($stateFile)).Trim([char]0xFEFF, "`r", "`n", ' ') } catch { '' }   # still there = stopped while a game ran
$workLeft = try { ([IO.File]::ReadAllText($workFile)) -split "`t" } catch { $null }                              # still there = stopped during heavy work
Remove-Item $stateFile, $gameFile, $applyFlag, $liftFile, $workFile -ErrorAction SilentlyContinue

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
$synBat = ''; $synBatAt = [datetime]::MinValue; $synBatBack = @(); $sets = 0; $synSets = 0; $synWas = $null; $synRead = (Get-Date).AddSeconds(-25); $synUntil = [datetime]::MinValue; $synShown = [BladeTuneWatcher.Shell]::Shown($SynapseTitle)   # see Step-Synapse
$newSignIn = Test-NewSignIn; if ($newSignIn) { $leftover = ''; $workLeft = $null }; $startedAt = Get-Date; $startLeft = $StartChecks; $startHand = $false; $plugCheck = $false; $synWin = $null; $workHand = $null; $synApp = Get-SynapseStart; $synGuard = $null; $synBusy = $false; $synPend = $null; $synPendAt = $null; $synLast = $null; $synFixes = 0; $synFrom = ''; $synTries = 0
if (((Get-Date) - $synApp).TotalSeconds -lt $SynapseSettle) { Start-SynapseGuard }   # both start at sign-in
$workOn = $null        # the extra levels for heavy work in use (see Step-Work)
$workBlock = $false    # a mode was picked by hand during heavy work
$workLast = [datetime]::MinValue; $workScan = 0; $workCpu = $null; $workGpu = $null
$movieWas = ''; $movieCount = 0   # the mode from before the movie (see Step-Movie); '' = no movie
$quietOn = $false; $quietWait = $false; $quietText = ''   # see Step-Quiet
$panelNow = $null; $panelNext = [datetime]::MinValue; $panelLook = [datetime]::MinValue; $panelTries = 0; $panelAC = $null; $panelFix = $false   # see Step-Panel
$held = $false; $heldAC = $null; $owed = $false   # hold is on; power source when it went on; a game closed meanwhile
$rateText = ''; $popWas = $null; $popSets = 0; $popAt = Get-Date   # see Step-Popup
$recNext = (Get-Date).AddSeconds(90); $recMiss = 0; $recTries = @(); $recGaveUp = $false   # see Step-Recorder; at sign-in the recorder is still starting

while ($true) {
  try {
    Step-Fans
    if (Test-Path $pause) { Start-Sleep -Seconds $PollSeconds; continue }
    Step-Quiet
    $onAC = Test-OnAC
    if ($onAC -ne $lastOnAC) {
      $plugAt = Get-Date
      # at start: battery setup if on battery, otherwise only leave Silent/battery mode; afterwards: every plug/unplug
      $first = if ($null -eq $lastOnAC -and $newSignIn -and -not $quietOn -and -not (Test-Path $hold) -and ($onAC -or (Test-BatteryGames))) { Find-Trigger }
      if ($first -and (Get-GameProfile $first)) { Write-Log "signed in: a game already runs, so it gets its own mode"; if ($onAC) { Set-CpuCap $false } }
      elseif ($null -eq $lastOnAC -and $onAC) { Set-StartMode } else { Set-PowerSourceMode $onAC }
      if ($null -ne $lastOnAC) { Start-PlugCheck $plugAt }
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

    Step-Panel ([bool]$trigger) $onAC
    Step-Synapse
    Step-Recorder
    if ($trigger -and $workOn) {
      # a game takes over from heavy work: it gets its own mode below. One without a mode must not inherit the extra power.
      if ($onAC -and -not (Test-Path $hold) -and -not (Get-GameProfile $trigger)) { if (Test-WorkMode) { Write-Log 'heavy work: a game without a mode started, Custom -> Balanced'; Set-PerfMode 'balanced'; Confirm-PerfState 'Balanced' } elseif ($synGuard) { Use-Mode 'Balanced' } }
      Clear-Work
    }
    if ($trigger -and $movieWas) { Stop-Movie $trigger $onAC }
    if ($trigger) {
      $lastSeen = Get-Date
      if (-not $active) {
        $active = $trigger
        Set-CurrentGame $trigger; Remove-Item $applyFlag -ErrorAction SilentlyContinue
        try { Set-Content -Path $stateFile -Value $trigger -Encoding UTF8 } catch {}
        if (Test-Path $hold) {
          [void](Test-PerfState 'Custom'); Write-Log "start ($trigger): ON HOLD, not changing anything ($script:lastState)"
        } elseif ($quietOn) { Set-Quiet "start ($trigger)"
        } elseif ($onAC -or (Test-BatteryGames)) {
          if ($onAC) { Test-GpuCapOff }
          Start-GameMode $trigger 'start'
        } else { Write-Log "start ($trigger): on battery, staying on Silent (switched off)" }
        $activeKey = Get-GameKey $trigger; $usedList = $script:listTime; $newName = $null; $newCount = 0
      }
      elseif (($onAC -or (Test-BatteryGames)) -and -not (Test-Path $hold) -and -not $quietOn) {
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
      elseif ($quietOn) { Set-Quiet "end ($active)" }
      elseif (-not $onAC -and ($owned -or $mode -eq 'Custom')) {
        if ($mode -eq 'Custom') { Invoke-Bh set fan max disable 2>&1 | Out-Null }
        Write-Log "end ($active): on battery, $mode -> Silent"; if ($mode -ne 'Silent') { Set-PerfMode 'silent' } else { Use-Mode 'Silent' }
        Confirm-PerfState 'Silent'
      }
      elseif ($mode -eq 'Custom' -or ($owned -and $onAC -and (-not $mode -or $mode -eq 'Silent'))) {   # no mode = it could not be read: then what this script set counts
        # max fan can only be switched off while still in Custom, so do it first
        # ("set fan auto" only works in Balanced, and switching to Balanced sets auto fans anyway)
        $fo = Invoke-Bh set fan max disable 2>&1 | Out-String
        Write-Log ("  max fans off: " + ($fo -replace '[^\x20-\x7e]','' -replace '\s+',' ').Trim())
        Write-Log ("end ($active): {0} -> Balanced" -f $(if ($mode) { $mode } else { 'unknown mode' })); Set-PerfMode 'balanced'
        Confirm-PerfState 'Balanced'
      } else { Write-Log "end ($active): mode is $mode, leaving it"; if (-not $script:synGuard) { Use-Mode $mode } elseif ($script:synWas -like 'Custom/*') { Use-Mode 'Balanced' } }
      Set-CpuCap $false
      $active = $null; $activeKey = $null; $asked = @(); $owned = $false; $gameProfile = $null; $usedLift = ''
      Remove-Item $stateFile, $gameFile, $applyFlag, $liftFile -ErrorAction SilentlyContinue
    }
    elseif (-not $active -and $onAC -and -not $synBusy -and -not (Test-Path $hold) -and -not $quietOn -and -not ($plugCheck -and $startLeft.Count -gt 1)) { Step-Movie; if (-not $movieWas) { Step-Work } }
    if ($synSets -ne $sets) { Read-Synapse }
    try { Step-Popup $onAC } catch { Write-Log ('  (popup failed: ' + $_.Exception.Message + ')') }
    Step-StartCheck $onAC
  } catch { Write-Log ("error: " + $_.Exception.Message) }
  Start-Sleep -Seconds $PollSeconds
}
