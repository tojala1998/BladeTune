# Recorder.ps1  -  records how a game runs, once a second. Runs hidden at sign-in (Start-BladeTune.vbs).
#
# Automatic: whenever Watcher.ps1 sees a game or creative app, this logs one row per second to
#   recordings\sessions\<date time> <game> (<label>).csv
# and, when it closes, adds one line of averages/maximums to  recordings\sessions-summary.csv.
#
# Undervolting or overclocking? Put e.g.  stock  or  uv -50mV  in  recordings\label.txt  before playing. It goes into the file
# names and every row, so steps can be compared. Autotune only runs while the label is empty or "stock".
#
# Manual session (for a test that isn't a game, e.g. Cinebench):
#   powershell -File Recorder.ps1 -Now -Seconds 600 -Label "cinebench stock"
#
# Each second:
#   CPU  : utilisation, average / fastest-core / effective clock, package / cores / iGPU power (from Windows, else HWiNFO),
#          "% Performance Limit" + flags, and from HWiNFO: package and hottest-core temperature, highest
#          core VID and Vcore (the voltages an undervolt lowers), PL1/PL2, and which throttles are active
#   GPU  : temperature, hot spot, memory junction, core voltage, clocks, power vs limit, utilisation, VRAM,
#          P-state, and WHY it is held back (power cap, thermal, hardware slowdown...)
#   FPS  : from PresentMon: average FPS and the worst frame time in that second. Only programs in the game's own folder count
#   Play : seconds since a controller, keyboard or mouse was last used (tells playing from movies; never which key or button)
#   Board: the ACPI thermal zones; Razer: performance mode and CPU/GPU boost levels
#   Stability: WHEA hardware errors (IDs 1, 17, 18, 19, 20, 47) since the session began.
#              Any of these during an undervolt test means the undervolt is too deep.
# HWiNFO and PresentMon need admin, so they are started/stopped by scheduled tasks made once by setup\Setup-Sensors-Admin.ps1.
# Without those tasks their columns stay empty: no FPS, so no autotune.
# While a game runs, BladeTune.exe -live tunes its mode from these readings; -learn finishes up when it closes (src\GameLearn.cs).
# Everything stays on this PC.

param([switch]$Now, [int]$Seconds = 0, [string]$Label)

$ErrorActionPreference = 'Continue'
$here      = Split-Path -Parent $MyInvocation.MyCommand.Path
$root      = Join-Path $here 'recordings'
$sessDir   = Join-Path $root 'sessions'
$summary   = Join-Path $root 'sessions-summary.csv'
$labelFile = Join-Path $root 'label.txt'
$pmCsv     = Join-Path $env:ProgramFiles 'BladeTune\live\presentmon-live.csv'   # written by the admin task, read-only for everyone else
$stateFile = Join-Path $here 'active.txt'
$bhelper   = Join-Path $here 'bhelper.exe'
$keyFile   = Join-Path $here 'current-game.txt'     # the running game's name in the mode list
$listFile  = Join-Path $here 'game-profiles.txt'
$liftFile  = Join-Path $here 'squeezed.txt'   # there while a game gets extra power because another program is busy
$learnApp  = Join-Path $here 'BladeTune.exe'
$config    = try { Get-Content -LiteralPath (Join-Path $here 'config.json') -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json } catch { $null }
$inv       = [Globalization.CultureInfo]::InvariantCulture
New-Item -ItemType Directory -Force $sessDir | Out-Null

$counters = @(
  '\Processor Information(_Total)\% Processor Utility',
  '\Processor Information(_Total)\Actual Frequency',
  '\Processor Information(*)\Actual Frequency',
  '\Processor Information(_Total)\% Performance Limit',
  '\Processor Information(_Total)\Performance Limit Flags',
  '\Energy Meter(*)\Power',
  '\Thermal Zone Information(*)\High Precision Temperature'
)
$gpuFields = 'temperature.gpu,clocks.gr,clocks.mem,power.draw,enforced.power.limit,utilization.gpu,memory.used,pstate,clocks_event_reasons.active,' +
             'clocks_event_reasons.sw_power_cap,clocks_event_reasons.hw_slowdown,clocks_event_reasons.hw_thermal_slowdown,clocks_event_reasons.hw_power_brake_slowdown,clocks_event_reasons.sw_thermal_slowdown'
$wheaIds = 1, 17, 18, 19, 20, 47

# ---- HWiNFO shared memory reader (read-only) ----
Add-Type -TypeDefinition @'
using System; using System.Text; using System.Collections.Generic; using System.IO.MemoryMappedFiles;
namespace BladeTuneRec {
  public class HwReading { public string Sensor; public string Label; public int Type; public double Value; }
  public static class HwInfo {
    static MemoryMappedFile mmf; static MemoryMappedViewAccessor acc;
    public static void Close() { if (acc != null) acc.Dispose(); if (mmf != null) mmf.Dispose(); acc = null; mmf = null; }
    static bool Open() {
      Close();
      foreach (string n in new string[] { "Global\\HWiNFO_SENS_SM2", "HWiNFO_SENS_SM2" }) {
        try { mmf = MemoryMappedFile.OpenExisting(n, MemoryMappedFileRights.Read);
              acc = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read); return true; } catch { Close(); }
      }
      return false;
    }
    static string Str(long off, int len) {
      byte[] b = new byte[len]; acc.ReadArray(off, b, 0, len);
      int z = Array.IndexOf(b, (byte)0); if (z < 0) z = len; return Encoding.Default.GetString(b, 0, z);
    }
    // returns every reading; empty list if HWiNFO isn't running / shared memory is off
    public static List<HwReading> ReadAll() {
      List<HwReading> list = new List<HwReading>();
      if (acc == null && !Open()) return list;
      try {
        if (acc.ReadUInt32(0) != 0x53695748) { Close(); return list; }     // "HWiS"; "DEAD" when HWiNFO stops
        uint sOff = acc.ReadUInt32(20), sSize = acc.ReadUInt32(24), sNum = acc.ReadUInt32(28);
        uint rOff = acc.ReadUInt32(32), rSize = acc.ReadUInt32(36), rNum = acc.ReadUInt32(40);
        string[] names = new string[sNum];
        for (uint i = 0; i < sNum; i++) names[i] = Str(sOff + (long)i * sSize + 8, 128);
        for (uint i = 0; i < rNum; i++) {
          long o = rOff + (long)i * rSize; uint si = acc.ReadUInt32(o + 4);
          HwReading r = new HwReading();
          r.Type = (int)acc.ReadUInt32(o); r.Sensor = si < sNum ? names[si] : "";
          r.Label = Str(o + 12, 128); r.Value = acc.ReadDouble(o + 284);
          list.Add(r);
        }
      } catch { Close(); }
      return list;
    }
  }
}
'@

Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
namespace BladeTuneRec { public static class Win {
  [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int a, bool i, int p);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder s, ref int n);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr w, out int p);
  [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w, int f);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr m, byte[] i);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string d, int m, byte[] o);
  public static string Path(int pid) { IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return ""; try { StringBuilder s = new StringBuilder(1024); int n = 1024; return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : ""; } finally { CloseHandle(h); } }
  [DllImport("user32.dll")] static extern bool GetLastInputInfo(int[] i);
  [DllImport("xinput1_4.dll")] static extern int XInputGetState(int n, byte[] s);
  // Not joyGetPosEx (winmm): it goes through dinput.dll, which corrupted this program's memory twice. Xbox pads come from XInput, PlayStation pads from Pad below.
  static int lastPad = Environment.TickCount - 86400000;
  public static double InputAge() {
    int now = Environment.TickCount;
    try { for (int n = 0; n < 4; n++) { byte[] s = new byte[16]; if (XInputGetState(n, s) != 0) continue;
      if (s[4] != 0 || s[5] != 0 || s[6] > 30 || s[7] > 30) lastPad = now; for (int k = 8; k < 16; k += 2) if (Math.Abs((int)BitConverter.ToInt16(s, k)) > 9000) lastPad = now; } } catch { }
    Pad.Want(); if (Pad.Last > lastPad) lastPad = Pad.Last;
    int[] l = { 8, 0 }; int age = GetLastInputInfo(l) ? now - l[1] : int.MaxValue; return Math.Max(0, Math.Min(age, now - lastPad)) / 1000.0; }
  public static double PadAge() { return Math.Max(0, Environment.TickCount - lastPad) / 1000.0; }   // the controller alone, as InputAge last saw it
  public static int Front() { int p; GetWindowThreadProcessId(GetForegroundWindow(), out p); return p; }
  public static string Screen() {   // the screen the front window is on, e.g. 2560x1440@120
    byte[] i = new byte[104]; i[0] = 104; if (!GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), 2), i)) return "";
    string dev = Encoding.Unicode.GetString(i, 40, 64); int z = dev.IndexOf((char)0); if (z >= 0) dev = dev.Substring(0, z);
    byte[] m = new byte[220]; m[68] = 220; if (!EnumDisplaySettingsW(dev, -1, m)) return "";
    return BitConverter.ToInt32(m, 172) + "x" + BitConverter.ToInt32(m, 176) + "@" + BitConverter.ToInt32(m, 184); }}
  // Processor and graphics use per program since the last call, in % (as in Task Manager). Reads the same lists Task Manager does, needs no admin rights
  // and opens no program, so it works for every game.
  public static class Procs {
    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int what, IntPtr buf, int size, out int need);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    public class Use { public double Game, Other, TopPct; public string Top = ""; }
    static System.Collections.Generic.Dictionary<int, long> was = new System.Collections.Generic.Dictionary<int, long>(); static System.Collections.Generic.Dictionary<int, string> names = new System.Collections.Generic.Dictionary<int, string>(); static long wasBusy, wasAll; static int size = 1 << 20;
    static void Best(System.Collections.Generic.Dictionary<string, double> by, Use u) { foreach (System.Collections.Generic.KeyValuePair<string, double> k in by) if (k.Value > u.TopPct) { u.TopPct = k.Value; u.Top = k.Key; } }
    public static Use Cpu(int[] game) {
      long i, k, u; if (!GetSystemTimes(out i, out k, out u)) return null; long all = k + u, busy = all - i, dAll = all - wasAll, dBusy = busy - wasBusy; bool first = wasAll == 0;
      System.Collections.Generic.Dictionary<int, long> now = new System.Collections.Generic.Dictionary<int, long>(); System.Collections.Generic.Dictionary<string, double> by = new System.Collections.Generic.Dictionary<string, double>(); long mine = 0; bool known = false; names.Clear(); IntPtr b = IntPtr.Zero;
      try { int need, r; do { b = Marshal.AllocHGlobal(size); r = NtQuerySystemInformation(5, b, size, out need); if (r == unchecked((int)0xC0000004)) { Marshal.FreeHGlobal(b); b = IntPtr.Zero; size = need + (1 << 18); } else if (r != 0) return null; } while (r != 0);
        for (long p = b.ToInt64(); ; ) { IntPtr q = new IntPtr(p); int id = (int)Marshal.ReadInt64(q, 80); long t = Marshal.ReadInt64(q, 40) + Marshal.ReadInt64(q, 48), w; int len = Marshal.ReadInt16(q, 56); IntPtr s = Marshal.ReadIntPtr(q, 64);
          if (id != 0) { string n = s == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(s, len / 2); if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4); names[id] = n; now[id] = t; bool had = was.TryGetValue(id, out w); long d = had && t >= w ? t - w : had ? 0 : t;
            if (Array.IndexOf(game, id) >= 0) { mine += d; if (had) known = true; } else if (dAll > 0) { double x; by.TryGetValue(n, out x); by[n] = x + 100.0 * d / dAll; } }
          int next = Marshal.ReadInt32(q, 0); if (next == 0) break; p += next; }
      } finally { if (b != IntPtr.Zero) Marshal.FreeHGlobal(b); }
      was = now; wasAll = all; wasBusy = busy; if (first || !known || dAll <= 0) return null;
      Use o = new Use(); o.Game = 100.0 * mine / dAll; o.Other = Math.Max(0, 100.0 * dBusy / dAll - o.Game); Best(by, o); return o; }
    // the graphics chip that is not Intel's: found once in the list Windows keeps of them
    static string chip; static System.Collections.Generic.Dictionary<string, long> gpuWas; static long gpuAt;
    static string Chip() { if (chip != null) return chip; chip = ""; try { using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX")) foreach (string n in k.GetSubKeyNames()) using (Microsoft.Win32.RegistryKey a = k.OpenSubKey(n)) { object v = a.GetValue("VendorId"), l = a.GetValue("AdapterLuid"); if (v != null && l != null && Convert.ToInt64(v) == 0x10DE) { long x = Convert.ToInt64(l); chip = string.Format("luid_0x{0:x8}_0x{1:x8}_", (int)(x >> 32), (uint)(x & 0xffffffff)); } } } catch { } return chip; }
    public static Use Gpu(int[] game) {      // call Cpu first: it knows the names
      if (Chip() == "") return null; System.Collections.Generic.Dictionary<string, long> now = new System.Collections.Generic.Dictionary<string, long>(); long at = System.Diagnostics.Stopwatch.GetTimestamp();
      System.Diagnostics.InstanceDataCollection c = new System.Diagnostics.PerformanceCounterCategory("GPU Engine").ReadCategory()["Running Time"]; if (c == null) return null;
      foreach (string n in c.Keys) { string s = n.ToLowerInvariant(); if (s.IndexOf(chip, StringComparison.Ordinal) >= 0 && System.Text.RegularExpressions.Regex.IsMatch(s, "engtype_(3d|compute|cuda|graphics)")) now[s] = c[n].RawValue; }
      if (now.Count == 0) { chip = null; gpuWas = null; return null; }      // the chip got a new number (a driver update): look it up again next time
      System.Collections.Generic.Dictionary<string, long> old = gpuWas; double span = (at - gpuAt) * 1e7 / System.Diagnostics.Stopwatch.Frequency; gpuWas = now; gpuAt = at; if (old == null || span <= 0) return null;
      System.Collections.Generic.Dictionary<string, double> mine = new System.Collections.Generic.Dictionary<string, double>(), rest = new System.Collections.Generic.Dictionary<string, double>(), by = new System.Collections.Generic.Dictionary<string, double>();
      foreach (System.Collections.Generic.KeyValuePair<string, long> k in now) { long w; if (!old.TryGetValue(k.Key, out w)) w = 0; double x = 100.0 * Math.Max(0, k.Value - w) / span, y; if (x <= 0) continue; int id = int.Parse(System.Text.RegularExpressions.Regex.Match(k.Key, @"pid_(\d+)").Groups[1].Value); string nm, eng = k.Key.Substring(k.Key.IndexOf("_eng_")); if (!names.TryGetValue(id, out nm)) nm = "?";
        if (Array.IndexOf(game, id) >= 0) { mine.TryGetValue(eng, out y); mine[eng] = y + x; } else if (nm != "dwm" && nm != "csrss" && nm != "System") { rest.TryGetValue(eng, out y); rest[eng] = y + x; by.TryGetValue(nm, out y); by[nm] = Math.Max(y, x); } }      // dwm draws the game's picture on the screen
      Use o = new Use(); foreach (double d in mine.Values) o.Game = Math.Max(o.Game, Math.Min(100, d)); foreach (double d in rest.Values) o.Other = Math.Max(o.Other, Math.Min(100, d)); Best(by, o); return o; }
  }
  // PlayStation pads (DualShock 4, DualSense, DualSense Edge). Once Steam or a game switches them to Sony's own data format, XInput and winmm
  // see nothing, so their reports are read directly. Only WHEN something was pressed is kept, never what. Runs while a game is recorded.
  public static class Pad {
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int n, ref Guid g, string id, int f);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] b, int n, int f);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFileW(string p, uint a, int s, IntPtr x, int d, int f, IntPtr t);
    [DllImport("kernel32.dll")] static extern bool ReadFile(IntPtr h, byte[] b, int n, out int got, IntPtr o);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("hid.dll")] static extern bool HidD_FlushQueue(IntPtr h);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, short[] c);
    public static volatile int Last = Environment.TickCount - 86400000; public static volatile int Reports; static volatile int wanted; static System.Threading.Thread run;
    public static void Want() { wanted = Environment.TickCount; if (run != null && run.IsAlive) return; run = new System.Threading.Thread(Loop); run.IsBackground = true; run.Start(); }
    static bool Wanted { get { return Environment.TickCount - wanted < 15000; } }
    static string Find() {
      Guid g = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030"); int n; if (CM_Get_Device_Interface_List_SizeW(out n, ref g, null, 0) != 0 || n < 2) return null; char[] b = new char[n]; if (CM_Get_Device_Interface_ListW(ref g, null, b, n, 0) != 0) return null;
      foreach (string p in new string(b).Split((char)0)) if (System.Text.RegularExpressions.Regex.IsMatch(p, "vid[_&](0002)?054c.pid[_&](0ce6|0df2|05c4|09cc)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(p, "mi_0[0-2]", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return p; return null; }
    static void Loop() {
      while (Wanted) { try { string p = Find(); if (p != null) Read(p); } catch { } System.Threading.Thread.Sleep(3000); } }
    static void Read(string path) {
      IntPtr h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return;
      try { IntPtr d; short[] caps = new short[32]; if (!HidD_GetPreparsedData(h, out d)) return; HidP_GetCaps(d, caps); HidD_FreePreparsedData(d); byte[] r = new byte[Math.Max((int)caps[2], 64)]; int got;
        bool ds4 = System.Text.RegularExpressions.Regex.IsMatch(path, "05c4|09cc", System.Text.RegularExpressions.RegexOptions.IgnoreCase), wireless = path.IndexOf("00001124", StringComparison.Ordinal) >= 0;
        while (Wanted && ReadFile(h, r, r.Length, out got, IntPtr.Zero)) {                  // the pad sends hundreds of reports a second: look at about 50
          int s = -1, l2 = 0, b = 0;                                                        // where the sticks, the triggers and the buttons are
          if (r[0] == 0x31 && !ds4) { s = 2; l2 = 6; b = 9; } else if (r[0] == 0x11 && ds4) { s = 3; l2 = 10; b = 7; }
          else if (r[0] == 1 && (ds4 || wireless)) { s = 1; l2 = 8; b = 5; } else if (r[0] == 1) { s = 1; l2 = 5; b = 8; }
          if (s > 0) { Reports++; bool on = r[l2] > 30 || r[l2 + 1] > 30 || (r[b] & 15) < 8 || (r[b] >> 4) != 0 || r[b + 1] != 0; for (int k = 0; k < 4; k++) if (Math.Abs(r[s + k] - 128) > 35) on = true; if (on) Last = Environment.TickCount; }
          System.Threading.Thread.Sleep(20); HidD_FlushQueue(h); }
      } finally { CloseHandle(h); } }
  }
}
'@

# (HWiNFO names some of them differently on AMD: both names are here)
# readings we want: name -> (type, label regex, sensor regex, how to combine)   types: 1 temp, 2 volt, 3 fan, 5 power, 6 clock, 8 other
$hwWanted = [ordered]@{
  cpu_pkg_temp   = @(1, '^(CPU Package|CPU \(Tctl/Tdie\))$',            '^CPU',  'first')
  cpu_core_max   = @(1, '^(Core Max|CPU CCD1 \(Tdie\))$',               '^CPU',  'first')
  cpu_vid_max    = @(2, '^([PE]-core|Core) \d+ VID$',                      '^CPU',  'max')
  cpu_vcore      = @(2, '^(Vcore|VR VCC Voltage.*|IA Cores? Voltage.*|CPU Core Voltage.*)$', '.', 'first')
  cpu_eff_mhz    = @(6, '^Average Effective Clock$','^CPU',  'first')
  cpu_pkg_w      = @(5, '^CPU Package Power$',      '^CPU',  'first')
  cpu_pl1        = @(5, '^PL1 Power Limit',         '^CPU',  'first')
  cpu_pl2        = @(5, '^PL2 Power Limit',         '^CPU',  'first')
  gpu_hotspot    = @(1, '^GPU Hot ?Spot Temperature$', 'GPU', 'first')
  gpu_memjunc    = @(1, '^GPU Memory Junction Temperature$', 'GPU', 'first')
  gpu_core_v     = @(2, '^GPU Core Voltage$',       'GPU',   'first')
  fans_rpm       = @(3, '.',                        '.',     'list')
}
$throttleRx = 'Thermal Throttling|PROCHOT|Power Limit Exceeded|Critical Temperature|Thermal Event'
$pptRx = '^(CPU|APU) (PPT SLOW|STAPM) Limit$'   # AMD: how much of the lasting power limits is in use, in percent
$script:hwMap = $null

function Get-HwValues {
  $all = [BladeTuneRec.HwInfo]::ReadAll()
  $out = @{}
  if ($all.Count -eq 0) { $script:hwMap = $null; return $out }
  if (-not $script:hwMap -or $script:hwMap.total -ne $all.Count) {    # build the index list once per HWiNFO start
    $m = @{ total = $all.Count; thr = @() }
    foreach ($k in $hwWanted.Keys) {
      $t, $lrx, $srx, $how = $hwWanted[$k]
      $m[$k] = @(for ($i = 0; $i -lt $all.Count; $i++) { $r = $all[$i]; if ($r.Type -eq $t -and $r.Label -match $lrx -and $r.Sensor -match $srx) { $i } })
      if ($how -eq 'first' -and $m[$k].Count) { $m[$k] = @($m[$k][0]) }
    }
    $m.thr = @(for ($i = 0; $i -lt $all.Count; $i++) { $r = $all[$i]; if ($r.Label -match $throttleRx -and $r.Sensor -notmatch 'GPU') { $i } })
    $m.ppt = @(for ($i = 0; $i -lt $all.Count; $i++) { $r = $all[$i]; if ($r.Type -in 7, 8 -and $r.Label -match $pptRx -and $r.Sensor -match '^CPU') { $i } })
    $script:hwMap = $m
  }
  foreach ($k in $hwWanted.Keys) {
    $idx = $script:hwMap[$k]; if (-not $idx.Count) { continue }
    switch ($hwWanted[$k][3]) {
      'max'  { $out[$k] = ($idx | ForEach-Object { $all[$_].Value } | Measure-Object -Maximum).Maximum }
      'list' { $out[$k] = (($idx | ForEach-Object { [math]::Round($all[$_].Value) }) -join '/') }
      default { $out[$k] = $all[$idx[0]].Value }
    }
  }
  $out.cpu_throttle = (($script:hwMap.thr | Where-Object { $all[$_].Value -gt 0 } | ForEach-Object { $all[$_].Label -replace 'Thermal Throttling','thermal' -replace 'Power Limit Exceeded','power-limit' -replace '\s+','' } | Select-Object -Unique) -join '|')
  if (@($script:hwMap.ppt | Where-Object { $all[$_].Value -ge 99 }).Count) { $out.cpu_throttle = (@($out.cpu_throttle, 'Package/PPTpower-limit') | Where-Object { $_ }) -join '|' }
  return $out
}

# ---- PresentMon CSV tail reader ----
function Reset-Pm([switch]$Full) {   # a restarted PresentMon file keeps the frame times already collected; -Full clears them (new session)
  $keep = New-Object 'Collections.Generic.List[double]'   # (an if-expression would unroll the list)
  if (-not $Full -and $script:pm -and $script:pm.all) { $keep = $script:pm.all }
  $script:pm = @{ pos = 0L; rest = ''; enc = $null; iApp = -1; iFt = -1; iPid = -1; all = $keep; mine = @{} } }

# Is this process the game (or part of it)? Yes if it runs from the detected program's folder or from the listed game's folder.
# Same file name, other folder: that is a second copy (test copies of a build ran while the game was played and were counted as the game),
# unless Windows shows the game itself under another path than the watcher does (a link) or doesn't show it at all (anti-cheat).
function Test-GameProcess([int]$id, [string]$name, [string]$exe) {
  $p = [BladeTuneRec.Win]::Path($id); $same = $exe -and $name -ieq $exe; if (-not $p) { return $same }
  if ($p -match '\\(\.?venv|node_modules|CMakeFiles)\\|\\(cmake|ninja)\.exe$') { return $false }   # build tools inside the game's folder
  if ($script:gameDir -and $p.StartsWith($script:gameDir, [StringComparison]::OrdinalIgnoreCase)) { return $true }
  if ($script:gameKey -and $p.IndexOf("\$($script:gameKey)\", [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $true }
  return ($same -and -not (Test-GamePathShown $exe))
}
function Test-GamePathShown([string]$exe) {
  if (-not $script:gameDir) { return $false }; if ($script:pathShown -eq $script:gameDir) { return $true }
  foreach ($q in [Diagnostics.Process]::GetProcessesByName(($exe -replace '\.exe$', ''))) { if ([BladeTuneRec.Win]::Path($q.Id) -ieq ($script:gameDir + $exe)) { $script:pathShown = $script:gameDir }; $q.Dispose() }
  return $script:pathShown -eq $script:gameDir
}
# Another program's window is in front: many games slow themselves down then (Jump King: 47 instead of 59 FPS), so it doesn't count as play.
function Test-OtherInFront([string]$exe) { $f = [BladeTuneRec.Win]::Front(); if (-not [BladeTuneRec.Win]::Path($f)) { return $false }; -not (Test-GameProcess $f '' $exe) }
# Seconds since the game was last played. While another window is in front, the keyboard and mouse belong to that window, but a controller still
# reaches the game.
function Get-PlayedAge([string]$exe) {
  $age = [BladeTuneRec.Win]::InputAge()
  if ($exe -and $age -lt 999 -and (Test-OtherInFront $exe)) { $age = [math]::Min(999, [BladeTuneRec.Win]::PadAge()) }
  return $age
}
function Get-GameKeyNow { try { return ([IO.File]::ReadAllText($keyFile)).Trim([char]0xFEFF, "`r", "`n", ' ') } catch { return '' } }
function Show-Toast([string]$title, [string]$text) {
  if (Test-Path (Join-Path $here 'toasts-off')) { return }   # Notifications off in BladeTune
  try {
    [void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
    [void][Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime]
    $x = New-Object Windows.Data.Xml.Dom.XmlDocument
    $x.LoadXml("<toast><visual><binding template='ToastGeneric'><text>$([Security.SecurityElement]::Escape($title))</text><text>$([Security.SecurityElement]::Escape($text))</text></binding></visual></toast>")
    [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe').Show((New-Object Windows.UI.Notifications.ToastNotification $x))
  } catch { Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} notification failed: {1}" -f (Get-Date), $_) }
}
# Windows and older games sometimes pick the processor's own graphics (Intel or AMD) while the NVIDIA chip sits idle. Checked once per session
# ("fixGraphicsChip": false in config.json turns it off). If the game draws only there, Windows is told to use the NVIDIA chip for that program from the next start (Settings > Display >
# Graphics shows the same choice). A choice that is already there is never changed.
function Test-WrongGpu([string]$game) {
  if ($config.fixGraphicsChip -eq $false) { return }
  try {
    $chip = @{}; foreach ($k in Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\DirectX' -ErrorAction Stop) { $v = Get-ItemProperty $k.PSPath; if ($v.AdapterLuid -and $v.VendorId -in 32902, 4098, 4318) { $chip[('0x{0:x8}_0x{1:x8}' -f ([long]$v.AdapterLuid -shr 32), ([long]$v.AdapterLuid -band 0xFFFFFFFFL))] = [int]$v.VendorId } }
    if (@($chip.Values | Select-Object -Unique).Count -lt 2) { return }                  # only one chip in use (discrete-only mode)
    $s = (Get-Counter '\GPU Engine(*engtype_3D)\Utilization Percentage' -SampleInterval 2 -MaxSamples 1 -ErrorAction SilentlyContinue).CounterSamples
    foreach ($id in @($script:pm.mine.Keys | Where-Object { $script:pm.mine[$_] })) {
      $own = 0.0; $nv = 0.0; foreach ($c in $s) { if ($c.InstanceName -match "^pid_${id}_luid_(0x\w+?_0x\w+?)_") { if ($chip[$Matches[1]] -in 32902, 4098) { $own += $c.CookedValue } elseif ($chip[$Matches[1]] -eq 4318) { $nv += $c.CookedValue } } }
      if ($own -lt 60 -or $nv -ge 3) { continue }   # only when that chip is really working hard: a light game (Jump King, 16%) runs fine there and saves battery
      $path = [BladeTuneRec.Win]::Path([int]$id); if (-not $path) { continue }
      $key = 'HKCU:\Software\Microsoft\DirectX\UserGpuPreferences'; if (-not (Test-Path $key)) { [void](New-Item $key -Force) }
      $old = (Get-Item $key).GetValue($path); if ("$old" -match 'GpuPreference=[12]') { return }
      Set-ItemProperty $key -Name $path -Value ("$old" + 'GpuPreference=2;')
      Add-Content (Join-Path $root 'recorder.log') ("{0:yyyy-MM-dd HH:mm:ss} {1} ran on the processor's own graphics ({2:F0}%): set to use the NVIDIA chip from the next start ({3})" -f (Get-Date), $game, $own, $path)
      Show-Toast "BladeTune: $game is on the slow graphics chip" 'It started on the graphics inside the processor. Close it and start it again: from now on it uses the NVIDIA graphics.'; return
    }
  } catch { Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} graphics chip check failed: {1}" -f (Get-Date), $_) }
}
function Read-Pm([string]$exe) {
  $res = @{ fps = $null; ftmax = $null; app = '' }
  if (-not (Test-Path -LiteralPath $pmCsv)) { return $res }
  try {
    $fs = [IO.File]::Open($pmCsv, 'Open', 'Read', 'ReadWrite, Delete')
    $len = $fs.Length
    if ($len -lt $script:pm.pos) { Reset-Pm }
    if (-not $script:pm.enc) {                       # PresentMon's redirected output is UTF-16; detect once from the start of the file
      if ($len -lt 4) { $fs.Close(); return $res }
      $bom = New-Object byte[] 3; [void]$fs.Read($bom, 0, 3)
      if ($bom[0] -eq 0xFF -and $bom[1] -eq 0xFE) { $script:pm.enc = [Text.Encoding]::Unicode; $script:pm.pos = 2 }
      elseif ($bom[0] -eq 0xEF -and $bom[1] -eq 0xBB -and $bom[2] -eq 0xBF) { $script:pm.enc = New-Object Text.UTF8Encoding($false); $script:pm.pos = 3 }
      elseif ($bom[1] -eq 0) { $script:pm.enc = [Text.Encoding]::Unicode; $script:pm.pos = 0 }
      else { $script:pm.enc = New-Object Text.UTF8Encoding($false); $script:pm.pos = 0 }
    }
    $count = $len - $script:pm.pos
    if ($script:pm.enc -is [Text.UnicodeEncoding]) { $count -= $count % 2 }   # never split a UTF-16 character
    $buf = New-Object byte[] ([int][math]::Max(0, $count))
    [void]$fs.Seek($script:pm.pos, 'Begin'); $got = 0
    while ($got -lt $count) { $k = $fs.Read($buf, $got, $count - $got); if ($k -le 0) { break }; $got += $k }
    $fs.Close()
    $txt = $script:pm.enc.GetString($buf, 0, $got); $script:pm.pos += $got
  } catch { try { $fs.Close() } catch {}; return $res }
  $lines = ($script:pm.rest + $txt) -split "`r?`n"
  $script:pm.rest = $lines[-1]
  $byApp = @{}
  for ($j = 0; $j -lt $lines.Count - 1; $j++) {
    $f = $lines[$j].Split(',')
    if ($f[0] -eq 'Application') {
      $script:pm.iApp = 0
      $script:pm.iFt = -1; $script:pm.iPid = -1
      for ($c = 0; $c -lt $f.Count; $c++) { if ($f[$c] -ieq 'ProcessID') { $script:pm.iPid = $c } }
      foreach ($name in 'MsBetweenPresents', 'FrameTime', 'MsBetweenAppStart') { for ($c = 0; $c -lt $f.Count -and $script:pm.iFt -lt 0; $c++) { if ($f[$c] -ieq $name) { $script:pm.iFt = $c } } }
      continue
    }
    if ($script:pm.iFt -lt 0 -or $f.Count -le $script:pm.iFt) { continue }
    $ft = $f[$script:pm.iFt] -as [double]
    if ($ft -gt 0) { $a = $f[0]
      if ($script:gameOnly -and $script:pm.iPid -ge 0) {   # skip frames of anything that is not the game
        $id = $f[$script:pm.iPid]; if (-not $script:pm.mine.ContainsKey($id)) { $script:pm.mine[$id] = Test-GameProcess ([int]$id) $a $exe }
        if (-not $script:pm.mine[$id]) { continue }
      }
      if (-not $byApp.ContainsKey($a)) { $byApp[$a] = New-Object 'Collections.Generic.List[double]' }; $byApp[$a].Add($ft) }
  }
  if (-not $byApp.Count) { return $res }
  $pick = if ($exe -and $byApp.ContainsKey($exe)) { $exe } else { ($byApp.GetEnumerator() | Sort-Object { $_.Value.Count } -Descending | Select-Object -First 1).Key }
  $ft = $byApp[$pick]; $sum = 0.0; $max = 0.0
  foreach ($x in $ft) { $sum += $x; if ($x -gt $max) { $max = $x } }
  $script:pm.all.AddRange($ft)
  $res.fps = $ft.Count * 1000.0 / $sum; $res.ftmax = $max; $res.app = $pick
  return $res
}

# The overlay keeps HWiNFO running between games. A HWiNFO that was only just closed often does not start again for a minute, so one
# that works is taken over at the start and handed back at the end. The file "overlay-sensors" says it runs for the overlay; its time is when it started.
$overlayOn = Join-Path $here 'overlay-on'; $overlayHas = Join-Path $here 'overlay-sensors'
function Test-HwAlive([datetime]$since) { ((Get-Date) - $since).TotalHours -lt 6 -and [BladeTuneRec.HwInfo]::ReadAll().Count -gt 0 }      # the free HWiNFO shares its readings for 12 hours
function Invoke-Sensors([string]$what) {   # Start / Stop the admin tasks (silently does nothing if not set up)
  & schtasks.exe /Run /TN "\BladeTune\$what Sensors" *> $null
}

function F($v, [int]$d = 1) { if ($null -eq $v -or "$v" -eq '') { return '' }; try { return ([double]$v).ToString("F$d", $inv) } catch { return "$v" } }
function Csv([object[]]$vals) { ($vals | ForEach-Object { $s = "$_"; if ($s -match '[",]') { '"' + $s.Replace('"','""') + '"' } else { $s } }) -join ',' }

Add-Type -Namespace BladeTuneRec -Name Power -MemberDefinition @'
public struct S { public byte Ac, Flag, Pct, Saver; public int Life, Full; }
[DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out S s);
public static bool OnBattery() { S s; return GetSystemPowerStatus(out s) && s.Ac == 0; }
'@

# One program at a time talks to the laptop: watcher, recorder and app share this lock (two at once gave "Device error").
$bhLock = New-Object System.Threading.Mutex($false, 'Local\BladeTuneDevice')
function Invoke-Bh {
  $own = $false
  try {
    try { $own = $bhLock.WaitOne(5000) } catch [System.Threading.AbandonedMutexException] { $own = $true }
    & $bhelper @args 2>&1
  } finally { if ($own) { $bhLock.ReleaseMutex() } }
}
function Get-RazerMode {
  for ($try = 1; $try -le 3; $try++) { $out = Invoke-Bh status 2>&1 | Out-String; if ($out -notmatch 'error') { break }; Start-Sleep -Milliseconds 400 }
  $m = if ($out -match 'Performance:\s*(\w+)') { $Matches[1] } else { '?' }
  if ($out -match 'CPU Boost:\s*(\w+)') { $m += " CPU $($Matches[1])" }
  if ($out -match 'GPU Boost:\s*(\w+)') { $m += " GPU $($Matches[1])" }
  return $m
}

# Use the driver's own named flags (fields 9-13) instead of decoding the hex bit mask:
# decoding it by hand labelled bit 0x80 "power-brake", which may not mean that on this driver.
function Get-GpuReasonsNamed([string[]]$g) {
  if ($g.Count -lt 14) { return Get-GpuReasons $g[8] }
  $names = 'power-cap', 'hw-slowdown', 'hw-thermal', 'power-brake', 'sw-thermal'
  $r = for ($i = 0; $i -lt 5; $i++) { if ($g[9 + $i] -match '^Active') { $names[$i] } }
  if ($r) { return ($r -join '|') }
  $hex = Get-GpuReasons $g[8]
  if ($hex -eq 'idle') { return 'idle' }
  if ($hex) { return "other($($g[8].Trim()))" }   # a bit with no named field (e.g. a newer driver's board limit)
  return ''
}
function Get-GpuReasons([string]$hex) {
  try { $v = [Convert]::ToUInt64(($hex -replace '^0x',''), 16) } catch { return '' }
  $names = [ordered]@{ 0x4 = 'power-cap'; 0x8 = 'hw-slowdown'; 0x20 = 'sw-thermal'; 0x40 = 'hw-thermal'; 0x80 = 'power-brake'; 0x2 = 'app-clocks'; 0x100 = 'display-clock' }
  $r = foreach ($k in $names.Keys) { if ($v -band $k) { $names[$k] } }
  if (-not $r -and ($v -band 1)) { return 'idle' }
  return ($r -join '|')
}

function Get-WheaCount([datetime]$since) {
  @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-WHEA-Logger'; Id = $wheaIds; StartTime = $since } -ErrorAction SilentlyContinue).Count
}

# A game is on as long as the watcher says so AND the watcher is there: stopped or paused in the middle of a game, it can't say the game closed.
function Test-GameOn {
  if (-not (Test-Path $stateFile) -or (Test-Path (Join-Path $here 'pause'))) { return $false }
  $m = $null; $on = $false; try { $on = [Threading.Mutex]::TryOpenExisting('Local\BladeTuneWatcher', [ref]$m) } catch { $on = $true }; if ($m) { $m.Dispose() }; return $on
}
# Every process that belongs to the game: also a helper, server or launcher of its own that draws nothing. Each process is looked at once.
function Get-GameIds([string]$exe) {
  $ids = @{}; foreach ($k in $script:pm.mine.Keys) { if ($script:pm.mine[$k]) { $ids[[int]$k] = 1 } }
  $seen = @{}; foreach ($p in [Diagnostics.Process]::GetProcesses()) {
    $i = $p.Id; $seen[$i] = if ($script:idSeen.ContainsKey($i)) { $script:idSeen[$i] } else { Test-GameProcess $i $p.ProcessName $exe }; $p.Dispose(); if ($seen[$i]) { $ids[$i] = 1 } }
  $script:idSeen = $seen; return ,[int[]]@($ids.Keys)
}

function Get-Label { if ($Label) { return $Label }; if (Test-Path $labelFile) { return ((Get-Content $labelFile -TotalCount 1) -as [string]).Trim() }; return '' }

$header = 'time,game,label,razer_mode,fps,frametime_max_ms,fps_app,' +
  'cpu_util_pct,cpu_avg_mhz,cpu_max_core_mhz,cpu_eff_mhz,cpu_perf_limit_pct,cpu_limit_flags,cpu_throttle,cpu_pkg_w,cpu_cores_w,igpu_w,cpu_pl1_w,cpu_pl2_w,' +
  'cpu_pkg_temp_c,cpu_core_max_c,cpu_vid_max_v,cpu_vcore_v,' +
  'gpu_temp_c,gpu_hotspot_c,gpu_memjunc_c,gpu_core_v,gpu_clock_mhz,gpu_mem_mhz,gpu_power_w,gpu_power_limit_w,gpu_util_pct,gpu_vram_mib,gpu_pstate,gpu_limited_by,' +
  'fans_rpm,board_temp1_c,board_temp2_c,whea_errors,game_key,screen,input_age_s,game_cpu_pct,other_cpu_pct,top_other_cpu,game_gpu_pct,other_gpu_pct,top_other_gpu'

function Start-Session([string]$game, [string]$exe, [scriptblock]$keepGoing, [string]$path) {
  $label = Get-Label
  $start = Get-Date
  $script:gameOnly = [bool]$exe; $script:gameDir = if ($path -match '^[A-Za-z]:\\.+\\') { $Matches[0] } else { '' }; $script:gameKey = if ($exe) { Get-GameKeyNow } else { '' }; $script:idSeen = @{}
  $keys = @{}; $screen = ''; $fpsRows = 0; $busyRows = 0; $warned = $false; $modeDue = 0; $chipDone = $false
  $listTime = (Get-Item -LiteralPath $listFile -ErrorAction SilentlyContinue).LastWriteTimeUtc; $liftTime = $null
  $since = try { (Get-Item -LiteralPath $overlayHas -ErrorAction Stop).LastWriteTime } catch { [datetime]::MinValue }
  & schtasks.exe /Query /TN '\BladeTune\Restart PresentMon' *> $null; $pmTask = ($LASTEXITCODE -eq 0)
  if ($pmTask -and (Test-HwAlive $since)) { $hwSince = $since; & schtasks.exe /Run /TN '\BladeTune\Restart PresentMon' *> $null } else { $hwSince = Get-Date; Invoke-Sensors 'Start' }
  Reset-Pm -Full; $script:hwMap = $null
  $safe  = (("{0:yyyy-MM-dd HHmm} {1}" -f $start, $game) + $(if ($label) { " ($label)" } else { '' })) -replace '[\\/:*?"<>|]', '_'
  $file  = Join-Path $sessDir "$safe.csv"
  $w = New-Object IO.StreamWriter($file, $false, (New-Object Text.UTF8Encoding($false)))
  $w.WriteLine($header); $w.Flush()
  $mode = Get-RazerMode; $whea = 0; $n = 0; $hwRetry = 0
  $pmLastLen = -2; $pmStale = 0; $pmRestarts = 0
  $acc = @{}   # running sums / maxima / counts for the summary
  foreach ($k in 'util','mhz','maxmhz','pkg','gpuT','gpuClk','gpuW','cpuT','coreT','vid','hot') { $acc["s$k"] = 0.0; $acc["m$k"] = 0.0; $acc["n$k"] = 0 }
  $acc.cpuLimited = 0; $acc.cpuThrottle = 0; $acc.gpuPower = 0; $acc.gpuThermal = 0; $acc.mBoard = 0.0

  try {
    while (& $keepGoing) {
      $cs = (Get-Counter $counters -SampleInterval 1 -MaxSamples 1 -ErrorAction SilentlyContinue).CounterSamples
      $now = Get-Date
      $g = (& nvidia-smi "--query-gpu=$gpuFields" --format=csv,noheader,nounits 2>$null | Select-Object -First 1) -split ',\s*'
      $hw = Get-HwValues
      if ($exe) { $k = Get-GameKeyNow; if ($k -and $k -ne $script:gameKey) { $script:gameKey = $k; $script:pm.mine = @{}; $script:idSeen = @{}   # another game took over
        $t = Get-Trigger; if ($t) { $exe = Split-Path $t -Leaf; $script:gameDir = if ($t -match '^[A-Za-z]:\\.+\\') { $Matches[0] } else { '' } } } }
      if ($script:gameKey) { $keys[$script:gameKey] = 1 }
      $pmr = Read-Pm $exe
      # what every program uses, as in Task Manager: the game's own share and everything else's (processor and RTX)
      $load = '', '', '', '', '', ''; if ($exe) { try { $ids = Get-GameIds $exe; $l = [BladeTuneRec.Procs]::Cpu($ids); $gl = [BladeTuneRec.Procs]::Gpu($ids)
        if ($l) { $load[0] = F $l.Game; $load[1] = F $l.Other; if ($l.TopPct -ge 2) { $load[2] = '{0} {1:0}%' -f $l.Top, $l.TopPct }; if ($gl) { $load[3] = F $gl.Game; $load[4] = F $gl.Other; if ($gl.TopPct -ge 2) { $load[5] = '{0} {1:0}%' -f $gl.Top, $gl.TopPct } } } } catch { } }
      if (($n % 5) -eq 0 -and (-not $screen -or -not $exe -or (Test-GameProcess ([BladeTuneRec.Win]::Front()) '' $exe))) { $s = [BladeTuneRec.Win]::Screen(); if ($s) { $screen = $s } }
      $v = @{}; $coreMax = 0.0; $zones = @()
      foreach ($c in $cs) {
        $p = $c.Path.ToLower()
        if ($p -match 'processor information\(_total\)\\% processor utility') { $v.util = $c.CookedValue }
        elseif ($p -match 'processor information\(_total\)\\actual frequency') { $v.mhz = $c.CookedValue }
        elseif ($p -match 'processor information\(\d+,\d+\)\\actual frequency') { if ($c.CookedValue -gt $coreMax) { $coreMax = $c.CookedValue } }
        elseif ($p -match '% performance limit') { $v.limit = $c.CookedValue }
        elseif ($p -match 'performance limit flags') { $v.flags = $c.CookedValue }
        elseif ($p -match '_pkg\)\\power') { $v.pkg = $c.CookedValue / 1000 }
        elseif ($p -match 'rapl_package0_pp0\)\\power') { $v.pp0 = $c.CookedValue / 1000 }
        elseif ($p -match 'rapl_package0_pp1\)\\power') { $v.pp1 = $c.CookedValue / 1000 }
        elseif ($p -match 'high precision temperature') { $zones += ($c.CookedValue / 10 - 273.15) }
      }
      $reasons = if ($g.Count -ge 9) { Get-GpuReasonsNamed $g } else { '' }
      $n++
      if ($n % 30 -eq 0) { $whea = Get-WheaCount $start }
      # PresentMon watchdog (it can stop writing mid-session while still running).
      # No new frame data for 10 s WHILE THE GPU IS BUSY (>= 40%) -> restart PresentMon. Menus and loading
      # screens often present no frames at all, so idle stretches don't count (that misfired on 3DMark's menu).
      $pmLen = try { (Get-Item -LiteralPath $pmCsv -ErrorAction Stop).Length } catch { -1 }
      if ($pmLen -ne $pmLastLen) { $pmLastLen = $pmLen; $pmStale = 0 }
      elseif (($g[5] -as [double]) -ge 40) { $pmStale++ } else { $pmStale = 0 }
      if ($n -ge 20 -and $pmStale -ge 10 -and $pmRestarts -lt $(if ($pmTask) { 5 } else { 2 })) {
        $pmRestarts++; $pmStale = 0
        Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} PresentMon gave no data for 10 s in '{1}', restarting it ({2}/5)" -f (Get-Date), $game, $pmRestarts)
        if ($pmTask) { & schtasks.exe /Run /TN '\BladeTune\Restart PresentMon' *> $null } else { Invoke-Sensors 'Start' }
      }
      # still no FPS after a minute and a half of real load: say so once 
      if ($pmr.fps) { $fpsRows++ }; if (($g[5] -as [double]) -ge 40) { $busyRows++ }
      if ($exe -and -not $chipDone -and $fpsRows -ge 25) { $chipDone = $true; Test-WrongGpu $game }
      if ($exe -and -not $warned -and $fpsRows -eq 0 -and $busyRows -ge 90) { $warned = $true
        Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} NO FPS recorded in '{1}'" -f (Get-Date), $game)
        Show-Toast 'BladeTune: no FPS recorded' "Temperatures and power are being recorded for $game, but its FPS is not." }
      # HWiNFO didn't come up (e.g. the game restarted itself and stop/start overlapped): start it again, up to 3 times
      if ($n -ge 25 -and $n % 30 -eq 25 -and $hwRetry -lt 3 -and $hw.Count -eq 0 -and -not (Get-Process HWiNFO64 -ErrorAction SilentlyContinue)) { $hwRetry++; $hwSince = Get-Date; Invoke-Sensors 'Start' }
      $lt = (Get-Item -LiteralPath $listFile -ErrorAction SilentlyContinue).LastWriteTimeUtc
      if ($lt -ne $listTime) { $listTime = $lt; $modeDue = $n + 5 }                 # a mode was picked: read the new one shortly after
      $lt = (Get-Item -LiteralPath $liftFile -ErrorAction SilentlyContinue).LastWriteTimeUtc; if ($lt -ne $liftTime) { $liftTime = $lt; $modeDue = $n + 5 }
      if ($n % 60 -eq 0 -or $n -eq 8 -or ($modeDue -and ($n -eq $modeDue -or $n -eq $modeDue + 6))) { $mode = Get-RazerMode }

      if ($null -eq $v.pkg -and $null -ne $hw.cpu_pkg_w) { $v.pkg = $hw.cpu_pkg_w }   # Windows gave no processor power, HWiNFO did
      $played = Get-PlayedAge $exe
      $w.WriteLine((Csv @(
        $now.ToString('yyyy-MM-dd HH:mm:ss'), $game, $label, ($mode + $(if ([BladeTuneRec.Power]::OnBattery()) { ' (battery)' })), (F $pmr.fps), (F $pmr.ftmax), $pmr.app,
        (F $v.util), (F $v.mhz 0), (F $coreMax 0), (F $hw.cpu_eff_mhz 0), (F $v.limit), (F $v.flags 0), $hw.cpu_throttle, (F $v.pkg), (F $v.pp0), (F $v.pp1), (F $hw.cpu_pl1 0), (F $hw.cpu_pl2 0),
        (F $hw.cpu_pkg_temp), (F $hw.cpu_core_max), (F $hw.cpu_vid_max 3), (F $hw.cpu_vcore 3),
        $g[0], (F $hw.gpu_hotspot), (F $hw.gpu_memjunc), (F $hw.gpu_core_v 3), $g[1], $g[2], $g[3], $g[4], $g[5], $g[6], $g[7], $reasons,
        $hw.fans_rpm, (F $zones[0]), (F $zones[1]), $whea, $script:gameKey, $screen, (F $played), $load[0], $load[1], $load[2], $load[3], $load[4], $load[5])))
      $w.Flush()

      # live tuning (GameLearn.cs): looks at the last minutes and may try another mode for this game
      if ($exe -and $script:gameKey -and $n -ge 60 -and $n % 12 -eq 0) { try { $i = New-Object Diagnostics.ProcessStartInfo $learnApp, ('-live "{0}" "{1}"' -f $file, $script:gameKey); $i.UseShellExecute = $false; $i.CreateNoWindow = $true; [Diagnostics.Process]::Start($i).Dispose() } catch { } }

      # summary accumulators (only values that were actually read)
      $vals = @{ util = $v.util; mhz = $v.mhz; maxmhz = $coreMax; pkg = $v.pkg; gpuT = ($g[0] -as [double]); gpuClk = ($g[1] -as [double]); gpuW = ($g[3] -as [double])
                 cpuT = $hw.cpu_pkg_temp; coreT = $hw.cpu_core_max; vid = $hw.cpu_vid_max; hot = $hw.gpu_hotspot }
      foreach ($k in $vals.Keys) { if ($null -eq $vals[$k]) { continue }; $x = [double]$vals[$k]; $acc["s$k"] += $x; $acc["n$k"]++; if ($x -gt $acc["m$k"]) { $acc["m$k"] = $x } }
      if (($v.limit -as [double]) -lt 99.5 -or ($v.flags -as [double]) -gt 0) { $acc.cpuLimited++ }
      if ($hw.cpu_throttle) { $acc.cpuThrottle++ }
      if ($reasons -match 'power-cap|power-brake') { $acc.gpuPower++ }
      if ($reasons -match 'thermal|hw-slowdown') { $acc.gpuThermal++ }
      foreach ($z in $zones) { if ($z -gt $acc.mBoard) { $acc.mBoard = $z } }
    }
  } finally {
    $w.Close()
    if ($pmTask -and (Test-Path $overlayOn) -and (Get-Process BladeTune -ErrorAction SilentlyContinue) -and (Test-HwAlive $hwSince)) {
      & schtasks.exe /Run /TN '\BladeTune\Restart PresentMon' *> $null; try { Set-Content $overlayHas ''; (Get-Item -LiteralPath $overlayHas).LastWriteTime = $hwSince } catch { }
    } else { Invoke-Sensors 'Stop'; Remove-Item $overlayHas -ErrorAction SilentlyContinue }
    [BladeTuneRec.HwInfo]::Close()
  }
  $whea = Get-WheaCount $start

  if ($n -lt 10) { Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue; return }   # too short to be useful
  $end = Get-Date
  function Avg($k, [int]$d = 1) { if ($acc["n$k"]) { F ($acc["s$k"] / $acc["n$k"]) $d } else { '' } }
  function Mx($k, [int]$d = 1)  { if ($acc["n$k"]) { F $acc["m$k"] $d } else { '' } }
  $fpsAvg = ''; $fpsLow = ''
  $ft = $script:pm.all
  if ($ft.Count -ge 100) {
    $sum = 0.0; foreach ($x in $ft) { $sum += $x }; $fpsAvg = F ($ft.Count * 1000.0 / $sum)
    $arr = $ft.ToArray(); [array]::Sort($arr); $fpsLow = F (1000.0 / $arr[[int][math]::Floor($arr.Length * 0.99)])
  }
  $sumHeader = 'start,end,minutes,game,label,razer_mode,fps_avg,fps_1pct_low,cpu_util_avg,cpu_mhz_avg,cpu_max_core_mhz_avg,cpu_max_core_mhz_peak,cpu_pkg_w_avg,cpu_pkg_w_max,cpu_pkg_temp_avg,cpu_pkg_temp_max,cpu_core_temp_max,cpu_vid_max_avg,cpu_vid_max_peak,cpu_limited_pct,cpu_throttle_pct,gpu_temp_avg,gpu_temp_max,gpu_hotspot_max,gpu_clock_avg,gpu_power_w_avg,gpu_power_w_max,gpu_power_capped_pct,gpu_thermal_limited_pct,board_temp_max,whea_errors,file'
  if (-not (Test-Path $summary)) { Set-Content $summary -Encoding UTF8 -Value $sumHeader }
  elseif ((Get-Content $summary -TotalCount 1) -ne $sumHeader) {           # older column layout: start a new file, keep the old one
    Rename-Item $summary ("sessions-summary (old columns {0:yyyy-MM-dd HHmm}).csv" -f (Get-Date)); Set-Content $summary -Encoding UTF8 -Value $sumHeader }
  Add-Content $summary -Encoding UTF8 -Value (Csv @(
    $start.ToString('yyyy-MM-dd HH:mm:ss'), $end.ToString('yyyy-MM-dd HH:mm:ss'), (F (($end - $start).TotalMinutes)), $game, $label, $mode, $fpsAvg, $fpsLow,
    (Avg util), (Avg mhz 0), (Avg maxmhz 0), (Mx maxmhz 0), (Avg pkg), (Mx pkg), (Avg cpuT), (Mx cpuT 0), (Mx coreT 0), (Avg vid 3), (Mx vid 3),
    (F (100 * $acc.cpuLimited / $n)), (F (100 * $acc.cpuThrottle / $n)), (Avg gpuT), (Mx gpuT 0), (Mx hot 0), (Avg gpuClk 0), (Avg gpuW), (Mx gpuW),
    (F (100 * $acc.gpuPower / $n)), (F (100 * $acc.gpuThermal / $n)), (F $acc.mBoard), $whea, (Split-Path $file -Leaf)))
  if (-not $exe) { return }
  foreach ($k in $keys.Keys) {   # learn from it (GameLearn.cs); a line of text back means it changed that game's mode
    try {
      $i = New-Object Diagnostics.ProcessStartInfo $learnApp, ('-learn "{0}" "{1}"' -f $file, $k)
      $i.UseShellExecute = $false; $i.CreateNoWindow = $true; $i.RedirectStandardOutput = $true; $i.StandardOutputEncoding = [Text.Encoding]::UTF8
      $p = [Diagnostics.Process]::Start($i); $out = $p.StandardOutput.ReadToEnd(); [void]$p.WaitForExit(15000)
      if ($out.Trim()) { $a, $b = $out.Trim() -split "`n", 2; Show-Toast $a $b }
    } catch { Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} learning failed: {1}" -f (Get-Date), $_) }
  }
}

# ---------------- main ----------------
if ($Now) {
  $until = if ($Seconds -gt 0) { (Get-Date).AddSeconds($Seconds) } else { [datetime]::MaxValue }
  Write-Host "Logging to $sessDir until $(if ($Seconds) { $until.ToString('HH:mm:ss') } else { 'Ctrl+C' }) ..."
  Start-Session 'manual' '' { (Get-Date) -lt $until }
  Write-Host "Done. Summary: $summary"
  exit
}

# what the watcher found, without its first words ("game: ", "full-screen: "); a creative app comes without .exe
function Get-Trigger {
  $t = ((Get-Content $stateFile -TotalCount 1 -ErrorAction SilentlyContinue) -as [string]); $name = $t -replace '^[^:]+:\s+', ''
  if ($t -like 'creative app: *') { "$name.exe" } else { $name }
}
$created = $false
$mutex = New-Object Threading.Mutex($true, 'Local\BladeTuneRecorder', [ref]$created)
if (-not $created) { exit }
while ($true) {
  if (Test-GameOn) {
    $trigger = Get-Trigger
    $exe  = Split-Path $trigger -Leaf
    $game = Get-GameKeyNow; if (-not $game) { $game = if ($exe) { [IO.Path]::GetFileNameWithoutExtension($exe) } else { 'game' } }   # the name in the mode list, not the launcher's
    try { Start-Session $game $exe { Test-GameOn } $trigger } catch { Add-Content (Join-Path $root 'recorder-errors.log') ("{0:u} {1}" -f (Get-Date), $_) }
  }
  Start-Sleep -Seconds 2
}
