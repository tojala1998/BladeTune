// PadSleep.cs  -  part of BladeTune.exe: puts the laptop to sleep when a button combination is held on a PlayStation controller.
//   pad-sleep.txt: which combination (fn-back, fn-mute or sticks). No file = off. Picked on the Settings page.
//   The controller is only listened to, shared with games and Steam, about 12 times a second. Nothing is sent to it and nothing is kept.
//   Over Bluetooth a controller first uses a short format without the Fn, back and mute buttons. Steam or a game switches it to the full one; until then only "sticks" works.
//   Sleep: a laptop with Modern Standby sleeps when its screen is turned off (Windows refuses the normal sleep call there); others get the normal call.
using System; using System.IO; using System.Runtime.InteropServices; using System.Text.RegularExpressions; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Interop;

static partial class GameMode {
  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int n, ref Guid g, string id, int f);
  [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, char[] b, int n, int f);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFileW(string p, uint a, int s, IntPtr x, int d, int f, IntPtr t);
  [DllImport("kernel32.dll")] static extern bool ReadFile(IntPtr h, byte[] b, int n, out int got, IntPtr o);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  [DllImport("hid.dll")] static extern bool HidD_FlushQueue(IntPtr h);
  [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
  [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
  [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, short[] c);
  [DllImport("powrprof.dll")] static extern bool GetPwrCapabilities(byte[] c);
  [DllImport("powrprof.dll", SetLastError = true)] static extern bool SetSuspendState(bool hibernate, bool force, bool noWake);
  [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, int m, IntPtr w, IntPtr l);

  static readonly string[][] PadCombos = { new string[] { "fn-back", "Both Fn and both back buttons (Edge)" }, new string[] { "fn-mute", "Both Fn and the mute button (Edge)" }, new string[] { "sticks", "Create, Options and both sticks pressed in" } };
  static string PadCombo() { string s = ReadOr(F("pad-sleep.txt"), ""); return Array.Exists(PadCombos, delegate(string[] x) { return x[0] == s; }) ? s : ""; }

  // is the combination down in this report? null = a report without these buttons
  static bool? PadHeld(byte[] r, int got, bool ds4, bool wireless, string combo) {
    int b; bool full = true; if (got < 10) return null;
    if (r[0] == 0x31 && !ds4) b = 9; else if (r[0] == 0x11 && ds4) b = 7; else if (r[0] == 1 && (ds4 || wireless)) { b = 5; full = false; } else if (r[0] == 1) b = 8; else return null;
    if (got < b + 3) return null; if (combo == "sticks") return (r[b + 1] & 0xF0) == 0xF0; if (ds4 || !full) return null;
    return combo == "fn-back" ? (r[b + 2] & 0xF0) == 0xF0 : combo == "fn-mute" ? (r[b + 2] & 0x34) == 0x34 : false;
  }
  // 1 = say "keep holding" (0.7 s), 2 = sleep (held 2.5 s, then let go, or 3 s later); once per press
  class PadHold { long from = -1, last = -1; int step; bool wait;
    public int Feed(long ms, bool held) {
      if (last >= 0 && ms - last > 1000) { from = -1; step = 0; wait = held; } last = ms;          // a gap (it slept, or the controller was away): start over
      if (wait) { if (!held) wait = false; return 0; }
      if (!held) { bool go = step == 2; from = -1; step = 0; return go ? 2 : 0; }
      if (from < 0) from = ms; long t = ms - from; if (step == 0 && t >= 700) { step = 1; return 1; } if (step == 1 && t >= 2500) step = 2; if (step == 2 && t >= 5500) { from = -1; step = 0; wait = true; return 2; } return 0; } }

  static Action<int> padDo = delegate(int what) { if (what == 1) { WatchLog("controller: sleep buttons held"); System.Diagnostics.Process.Start(System.Reflection.Assembly.GetExecutingAssembly().Location, "-said \"Controller\" \"Keep holding to sleep\" \"Let go to cancel\"").Dispose(); } else GoToSleep(); };
  static bool ModernStandby() { byte[] c = new byte[128]; return GetPwrCapabilities(c) && c[20] != 0; }
  static void GoToSleep() {
    bool modern = ModernStandby(); WatchLog("controller: going to sleep" + (modern ? "" : " (normal sleep)")); Thread.Sleep(400);
    if (!modern) { if (!SetSuspendState(false, false, false)) WatchLog("sleep was refused, error " + Marshal.GetLastWin32Error()); return; }
    using (HwndSource w = new HwndSource(new HwndSourceParameters("BladeTuneSleep") { ParentWindow = new IntPtr(-3) })) DefWindowProcW(w.Handle, 0x112, new IntPtr(0xF170), new IntPtr(2));      // turn the screen off
  }
  static volatile int padId; static Thread padRun;
  static void PadWatch() { int id = ++padId; if (PadCombo() == "") return; padRun = new Thread(delegate() { while (id == padId) { try { string p = FindPad(); if (p != null) ListenPad(p, id); } catch (Exception e) { Log(e); } for (int i = 0; i < 25 && id == padId; i++) Thread.Sleep(200); } }); padRun.IsBackground = true; padRun.SetApartmentState(ApartmentState.STA); padRun.Start(); }
  static string FindPad() {
    Guid g = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030"); int n; if (CM_Get_Device_Interface_List_SizeW(out n, ref g, null, 0) != 0 || n < 2) return null; char[] b = new char[n]; if (CM_Get_Device_Interface_ListW(ref g, null, b, n, 0) != 0) return null;
    foreach (string p in new string(b).Split((char)0)) if (Regex.IsMatch(p, "vid[_&](0002)?054c.pid[_&](0ce6|0df2|05c4|09cc)", RegexOptions.IgnoreCase) && !Regex.IsMatch(p, "mi_0[0-2]", RegexOptions.IgnoreCase)) return p; return null; }
  static void ListenPad(string path, int id) {
    IntPtr h = CreateFileW(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); if (h == new IntPtr(-1)) return;
    try { IntPtr d; short[] caps = new short[32]; if (!HidD_GetPreparsedData(h, out d)) return; HidP_GetCaps(d, caps); HidD_FreePreparsedData(d); byte[] r = new byte[Math.Max((int)caps[2], 64)]; int got; string combo = PadCombo(); PadHold hold = new PadHold();
      bool ds4 = Regex.IsMatch(path, "05c4|09cc", RegexOptions.IgnoreCase), wireless = path.IndexOf("00001124", StringComparison.Ordinal) >= 0; System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
      while (id == padId && ReadFile(h, r, r.Length, out got, IntPtr.Zero)) { bool? held = PadHeld(r, got, ds4, wireless, combo); if (held != null) { int what = hold.Feed(clock.ElapsedMilliseconds, held.Value); if (what != 0) try { padDo(what); } catch (Exception e) { Log(e); } } Thread.Sleep(80); HidD_FlushQueue(h); }
    } finally { CloseHandle(h); }
  }
  static UIElement PadCard() {
    string now = PadCombo(); System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>(); foreach (string[] c in PadCombos) names.Add(c[1]);
    ComboBox pick = Pick(names, now == "" ? names[0] : Array.Find(PadCombos, delegate(string[] x) { return x[0] == now; })[1], delegate(string s) { File.WriteAllText(F("pad-sleep.txt"), PadCombos[names.IndexOf(s)][0]); PadWatch(); }); pick.IsEnabled = now != ""; System.Windows.Automation.AutomationProperties.SetName(pick, "Buttons to hold");
    return Card(Stack(12, T("Controller", 15.5, Text1, true), Switch("Sleep with the controller", "For PlayStation controllers. Hold the buttons for 2.5 seconds, then let go.", delegate { return PadCombo() != ""; }, delegate(bool on) { if (on) File.WriteAllText(F("pad-sleep.txt"), PadCombos[Math.Max(0, names.IndexOf((string)pick.SelectedItem))][0]); else File.Delete(F("pad-sleep.txt")); pick.IsEnabled = on; PadWatch(); }), pick, T("The Fn, back and mute buttons need Steam running, or a game that supports the controller.", 13, Text3))); }
}
