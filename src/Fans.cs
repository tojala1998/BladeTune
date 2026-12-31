// Fans.cs  -  part of BladeTune.exe: the Fans page, and the loop that runs the fans when something other than "System curve" is picked there.
//   fans.txt        use = system, curve, custom or max; curve = the curve's name; fan1, fan2 = the speeds for "custom". No file, or anything odd in it = system.
//   fans-battery.txt  the same for running on battery. Not there = fans.txt counts there too.
//   fan-curves.txt  one saved curve per line: name = points of fan 1 | points of fan 2, each point temperature:RPM
//   fans-held       exists while the fans are in this program's hands, renewed every few seconds. Then, and only then, they are given back to the laptop:
//                   by this program, or by the switcher (BladeTune.exe -fans-back) when it is no longer renewed.
//   fan-log.csv     while the system curve runs: a line about every 6 seconds (speeds and temperatures, only read). The page draws the laptop's own curve from it,
//                   because Razer does not publish one. It stops at 5 MB; a file named fan-log-off stops it too.
//   System curve: nothing is ever sent to the laptop. Otherwise the fans go back to the laptop's own curve in quiet mode, while the screen is off, when the app
//   closes, and when the temperatures can't be read. A game mode with max fans keeps its max fans. When it gets hot, both fans go to full speed whatever was picked.
//   Temperatures: the hottest of the graphics chip, the laptop's sensor near the processor, and the processor itself, averaged over some 10 seconds because it
//   jumps. The first two come from the laptop and don't wake the graphics chip. The processor's own is only there while the recorder or the overlay reads it,
//   so in games; otherwise it is estimated from how busy it is (the sensor near it stays at 60 to 70 degrees even when every core works).
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Text.RegularExpressions; using System.Threading;
using System.Windows; using System.Windows.Controls; using System.Windows.Input; using System.Windows.Media; using System.Windows.Threading;

static partial class GameMode {
  // ---------------- what was picked ----------------
  class FanPick { public string Use = "system", Curve = "Medium"; public int One = 3000, Two = 3000; public bool Battery; }
  class Curve { public string Name; public List<Point>[] P = new List<Point>[2]; public Curve Copy(string name) { return new Curve { Name = name, P = new List<Point>[] { new List<Point>(P[0]), new List<Point>(P[1]) } }; } }
  const int FanLow = Ec.Low, FanHigh = Ec.High; const string Draft = "Custom"; static readonly object fanFiles = new object();
  // Next to the laptop's own curve (about 2,000 RPM below 62 degrees, 2,300 to 2,500 at 65 to 70, 4,100 to 4,600 in games, with the processor at 85 to 95): Light runs under it, Medium over it, Aggressive far over it.
  static readonly string[] BuiltIn = { "Light = 45:2000 60:2000 70:2100 80:2900 88:3700 95:4300", "Medium = 45:2300 55:2600 65:3000 75:3700 85:4700 90:5000", "Aggressive = 45:3200 55:3700 63:4200 70:4700 76:5000 90:5000" };
  static bool IsBuiltIn(string name) { return Array.Exists(BuiltIn, delegate(string s) { return Same(s.Substring(0, s.IndexOf(" =")), name); }); }
  static int Rpm100(double v) { return (int)Math.Round(Math.Max(FanLow, Math.Min(FanHigh, v)) / 100) * 100; }
  static FanPick ReadPick() { return ReadPick(!OnAC); }
  static FanPick ReadPick(bool battery) {
    FanPick p = new FanPick { Battery = battery }; string s, file = battery && Has("fans-battery.txt") ? "fans-battery.txt" : "fans.txt"; lock (fanFiles) s = Has(file) ? ReadOr(F(file), "") : "";
    foreach (string line in s.Split('\n')) { Match m = Regex.Match(line, @"^\s*(\w+)\s*=\s*(.*?)\s*$"); if (!m.Success) continue; string k = m.Groups[1].Value.ToLower(), v = m.Groups[2].Value; int n;
      if (k == "use" && Array.IndexOf(new string[] { "system", "curve", "custom", "max" }, v.ToLower()) >= 0) p.Use = v.ToLower(); else if (k == "curve" && v != "") p.Curve = v; else if ((k == "fan1" || k == "fan2") && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out n)) { if (k == "fan1") p.One = Rpm100(n); else p.Two = Rpm100(n); } }
    return p;
  }
  static void SavePick(FanPick p) { lock (fanFiles) File.WriteAllText(F(p.Battery ? "fans-battery.txt" : "fans.txt"), "use = " + p.Use + "\r\ncurve = " + p.Curve + "\r\nfan1 = " + p.One + "\r\nfan2 = " + p.Two + "\r\n", new UTF8Encoding(false)); fanPicked = true; fanKick.Set(); }
  static List<Point> ReadPoints(string s) {
    List<Point> r = new List<Point>(); foreach (string x in s.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) { Match m = Regex.Match(x, @"^(\d{2,3}):(\d{4})$"); if (!m.Success) return null; int t = int.Parse(m.Groups[1].Value), v = int.Parse(m.Groups[2].Value); if (t < 30 || t > 100 || v < FanLow || v > FanHigh || r.Count > 0 && (t <= r[r.Count - 1].X || v < r[r.Count - 1].Y)) return null; r.Add(new Point(t, v)); }
    return r.Count >= 2 && r.Count <= 10 ? r : null;
  }
  static Curve ReadCurve(string line) { int i = line.IndexOf('='); if (i < 1 || line.TrimStart().StartsWith("#")) return null; string[] f = line.Substring(i + 1).Split('|'); if (f.Length > 2) return null; List<Point> a = ReadPoints(f[0]), b = ReadPoints(f[f.Length - 1]); string n = line.Substring(0, i).Trim(); return a == null || b == null || n == "" ? null : new Curve { Name = n, P = new List<Point>[] { a, b } }; }
  static string WriteCurve(Curve c) { string[] f = new string[2]; for (int k = 0; k < 2; k++) { StringBuilder b = new StringBuilder(); foreach (Point p in c.P[k]) b.Append(b.Length > 0 ? " " : "").Append((int)p.X).Append(':').Append((int)p.Y); f[k] = b.ToString(); } return c.Name + " = " + f[0] + " | " + f[1]; }
  static List<Curve> Curves() {      // the built-in ones, then the saved ones; "Custom" (not saved under a name yet) comes last
    List<Curve> r = new List<Curve>(); foreach (string s in BuiltIn) r.Add(ReadCurve(s)); Curve draft = null; string all; lock (fanFiles) all = Has("fan-curves.txt") ? ReadOr(F("fan-curves.txt"), "") : "";
    foreach (string line in all.Split('\n')) { Curve c = ReadCurve(line.TrimEnd('\r')); if (c == null || IsBuiltIn(c.Name)) continue; if (Same(c.Name, Draft)) draft = c; else if (!r.Exists(delegate(Curve x) { return Same(x.Name, c.Name); })) r.Add(c); } if (draft != null) r.Add(draft); return r;
  }
  static Curve FindCurve(string name) { return Curves().Find(delegate(Curve c) { return Same(c.Name, name); }); }
  static void SaveCurve(Curve c) { ChangeCurves(c.Name, c); } static void DropCurve(string name) { ChangeCurves(name, null); }
  static void ChangeCurves(string name, Curve put) { lock (fanFiles) { StringBuilder b = new StringBuilder("# name = points of fan 1 | points of fan 2 (temperature:RPM). Made on BladeTune's Fans page.\r\n"); bool done = put == null; foreach (Curve c in Curves()) { if (IsBuiltIn(c.Name)) continue; if (Same(c.Name, name)) { if (put != null) { b.Append(WriteCurve(put)).Append("\r\n"); done = true; } continue; } b.Append(WriteCurve(c)).Append("\r\n"); } if (!done) b.Append(WriteCurve(put)).Append("\r\n"); File.WriteAllText(F("fan-curves.txt"), b.ToString(), new UTF8Encoding(false)); } fanKick.Set(); }
  static double At(List<Point> p, double t) { if (t <= p[0].X) return p[0].Y; for (int i = 1; i < p.Count; i++) if (t <= p[i].X) return p[i - 1].Y + (p[i].Y - p[i - 1].Y) * (t - p[i - 1].X) / (p[i].X - p[i - 1].X); return p[p.Count - 1].Y; }

  // ---------------- the loop ----------------
  // What it needs from the laptop. Tests put a stand-in here.
  class FanPort {
    public virtual int[] Temps() { byte[] a = Ec.Ask(0x0d85, 0, 0, 0); if (a == null) return null; int c = a[1], g = a[2]; if (c < 15 || c > 115) return null; return new int[] { c, g < 15 || g > 115 ? 0 : g }; }      // near the processor, graphics (0 = asleep or no reading)
    // { mode, fan (1 = by hand), CPU level, GPU level, 1 = the mode's own max fans }
    public virtual int[] State() { int[] m = Ec.Mode(1), m2 = Ec.Mode(2); if (m == null || m2 == null || m[0] != m2[0]) return null; int c = 0, g = 0; if (m[0] == 4) { byte[] a = Ec.Ask(0x0d87, 0, 1, 0), b = Ec.Ask(0x0d87, 0, 2, 0); if (a == null || b == null) return null; c = a[2]; g = b[2]; } byte[] x = Ec.Ask(0x078f, 0); if (x == null) return null; return new int[] { m[0], m[1] == 1 && m2[1] == 1 ? 1 : 0, c, g, m[0] == 4 && (x[0] & 2) != 0 ? 1 : 0 }; }
    // The processor's own temperature, NaN = nobody reads it right now
    public virtual double Die() { try { Dictionary<string, string> r = Latest(); string x; if (r != null && r.TryGetValue("cpu_pkg_temp_c", out x)) { double v = Num(x); if (v > 15 && v < 120) return v; } Seen s = new Seen(); HwRead(s); return s.CpuT > 15 && s.CpuT < 120 ? s.CpuT : double.NaN; } catch { return double.NaN; } }
    long idle0, all0; public virtual double Load() { long i, k, u; if (!GetSystemTimes(out i, out k, out u)) return 0; long all = k + u, d = all - all0, di = i - idle0; bool first = all0 == 0; all0 = all; idle0 = i; return first || d <= 0 ? 0 : 100.0 * (d - di) / d; }      // percent since the last look
    public virtual int SetPoint() { return Ec.SetPoint(); }
    public virtual bool ByHand(int a, int b) { return Ec.ByHand(a, b); }
    public virtual bool Auto() { return Ec.Auto(); }
  }
  static FanPort port = new FanPort(); static readonly AutoResetEvent fanKick = new AutoResetEvent(false); static volatile string fanSay = ""; static volatile bool fanDark, fanStop, fanPicked; static volatile int[] fanGoal; static double fanPause;
  const int HotCpu = 78, HotGpu = 87, HotDie = 97, CoolCpu = 70, CoolGpu = 72, CoolDie = 85, CoolSeconds = 30, SettleSeconds = 5;
  static double DieGuess(double load) { return load < 20 ? double.NaN : 65 + 30 * Math.Min(1, (load - 20) / 50); }      // 20 % busy = 65 degrees, 70 % and up = 95
  class FanRun {
    public double Level = double.NaN, Die = double.NaN; int hotReads, blind, refused; public bool Hot; double coolSince = -1, changed = -1, notBefore = -1; string sig; int one, two;
    public void Forget() { Level = Die = double.NaN; hotReads = blind = 0; Hot = false; coolSince = changed = -1; sig = null; one = two = 0; refused = 0; notBefore = -1; }
    static bool GiveBack() { fanGoal = null; return !Has("fans-held") || FansBack(); }
    // One look, about every 3 seconds. now = seconds on a clock that only goes up.
    public void Step(double now) {
      FanPick pick = ReadPick(); string wait = pick.Use == "system" ? "" : fanStop ? "" : QuietText() != null ? "Quiet mode is on, so the laptop's own curve runs until it is over." : fanDark || fanClock.Elapsed.TotalSeconds < fanPause ? "The laptop's own curve for a moment." : null;
      if (wait != null || fanStop) { Forget(); fanSay = GiveBack() ? wait ?? "" : "The fans could not be given back to the laptop's own curve yet. Trying again."; return; }
      Curve curve = pick.Use == "curve" ? FindCurve(pick.Curve) : null; if (pick.Use == "curve" && curve == null) { Forget(); GiveBack(); fanSay = "The curve \"" + pick.Curve + "\" is gone, so the laptop's own curve runs."; return; }
      int[] t = port.Temps(), s = port.State();
      if (t == null || s == null) { if (++blind >= 4) { bool ok = GiveBack(); if (blind == 4) WatchLog("fans: the laptop doesn't answer" + (ok ? ", its own curve runs" : "")); Level = double.NaN; one = two = 0; sig = null; fanSay = "The laptop doesn't answer right now, so its own curve runs."; } return; }
      blind = 0; double load = port.Load(), die = port.Die(); if (double.IsNaN(die)) die = DieGuess(load); if (double.IsNaN(die)) Die = double.NaN; else Die = double.IsNaN(Die) ? Math.Min(die, 85) : Die + (die - Die) * 0.3;      // the average
      // hot: full speed until it has been cool for half a minute
      if (t[0] >= HotCpu || t[1] >= HotGpu || Die >= HotDie) { coolSince = -1; if (++hotReads >= 2 && !Hot) { Hot = true; WatchLog("fans: hot (near the processor " + t[0] + ", graphics " + t[1] + (double.IsNaN(Die) ? "" : ", processor " + Math.Round(Die)) + " degrees), full speed"); } }
      else { hotReads = 0; if (Hot) { if (t[0] >= CoolCpu || t[1] >= CoolGpu || Die >= CoolDie) coolSince = -1; else if (coolSince < 0) coolSince = now; else if (now - coolSince >= CoolSeconds) { Hot = false; WatchLog("fans: cool again"); } } }
      double top = Math.Max(t[0], t[1]); if (Die > top) top = Die; if (double.IsNaN(Level) || top > Level) Level = top; else if (top < Level - 3) Level = top + 3;      // up at once, down only after 3 degrees, so the speed doesn't wander
      int a, b; if (Hot || pick.Use == "max") a = b = FanHigh; else if (curve != null) { a = Rpm100(At(curve.P[0], Level)); b = Rpm100(At(curve.P[1], Level)); } else { a = pick.One; b = pick.Two; }
      fanTop = Level; if (s[4] == 1) { sig = null; one = two = 0; GiveBack(); fanSay = "The game's mode has max fans, so those run."; return; }
      if (s[0] != 0 && s[0] != 4 && s[0] != 5) { sig = null; one = two = 0; GiveBack(); fanSay = "The laptop is in a battery mode of its own, so its own curve runs."; return; }
      // the mode was just changed by someone: wait until that is finished, the switcher sets several things in a row
      string g = s[0] + "/" + s[2] + "/" + s[3]; bool held = s[1] == 1; if (g != sig || !held && one > 0) { changed = sig == null && fanPicked ? now - SettleSeconds : now; sig = g; one = two = 0; } fanPicked = false;      // just picked on the page: no wait
      if (now < notBefore) { GiveBack(); return; } if (!held && now - changed < SettleSeconds) { fanSay = "Starting in a moment."; return; }
      if (!held || a != one || b != two || port.SetPoint() != b) { try { File.WriteAllText(F("fans-held"), ""); } catch { return; }
        if (!port.ByHand(a, b)) { one = two = 0; if (++refused < 3) { fanSay = "The laptop didn't take the new speed. Trying again."; return; }
          refused = 0; notBefore = now + 30; bool back = GiveBack(); WatchLog("fans: the laptop doesn't take a new speed" + (back ? ", its own curve runs" : "")); fanSay = "The laptop doesn't take a new speed, so its own curve runs. Trying again in half a minute."; return; }
        refused = 0; one = a; two = b; }
      else try { File.WriteAllText(F("fans-held"), ""); } catch { }      // still here: the switcher gives the fans back when this stops
      fanGoal = new int[] { a, b }; fanSay = Hot ? "It is hot, so both fans run at full speed until it has cooled down." : "Set to " + a.ToString("N0", CultureInfo.InvariantCulture) + " and " + b.ToString("N0", CultureInfo.InvariantCulture) + " RPM.";
    }
  }
  // The fans back to the laptop's own curve. The caller holds the device lock.
  static bool FansBack() { if (!port.Auto()) return false; try { File.Delete(F("fans-held")); } catch { return false; } return true; }
  static readonly FanRun fanRun = new FanRun(); static readonly object fanGate = new object(); static readonly System.Diagnostics.Stopwatch fanClock = System.Diagnostics.Stopwatch.StartNew();
  static bool WithDevice(int ms, Action a) { using (Mutex m = new Mutex(false, @"Local\BladeTuneDevice")) { bool own = false; try { try { own = m.WaitOne(ms); } catch (AbandonedMutexException) { own = true; } if (!own) return false; a(); return true; } finally { if (own) m.ReleaseMutex(); } } }
  static void FanLook() { lock (fanGate) { if (ReadPick().Use == "system" && !Has("fans-held")) { fanRun.Forget(); fanSay = ""; fanGoal = null; if (!Has("fan-log-off")) FanNote(); return; } WithDevice(4000, delegate { fanRun.Step(fanClock.Elapsed.TotalSeconds); }); } }
  static double noteNext;
  static void FanNote() {
    double now = fanClock.Elapsed.TotalSeconds; if (now < noteNext || fanDark) return; noteNext = now + 6; FileInfo f = new FileInfo(F("fan-log.csv")); if (f.Exists && f.Length > 5000000) return;
    int[] r = null, t = null, s = null; WithDevice(1000, delegate { s = port.State(); t = port.Temps(); r = Ec.Rpms(); }); if (r == null || t == null || s == null || r[0] < 0 || r[1] < 0) return; double die = port.Die(), load = port.Load();
    File.AppendAllText(f.FullName, (f.Exists ? "" : "time,mode,by_hand,cpu_level,gpu_level,max_fans,fan1,fan2,near_cpu_c,gpu_c,cpu_c,cpu_load,ac,game\r\n") + string.Join(",", new string[] { DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), "" + s[0], "" + s[1], "" + s[2], "" + s[3], "" + s[4], "" + r[0], "" + r[1], "" + t[0], "" + t[1], double.IsNaN(die) ? "" : Math.Round(die).ToString(), Math.Round(load).ToString(), OnAC ? "1" : "0", Current().Replace(',', ' ') }) + "\r\n");
  }
  // The laptop's own curve as far as it was seen here: the usual speed per 5 degrees while neither changed. Lo to Hi is measured, the rest an estimate (NaN = nothing measured yet).
  static Curve SystemCurve(out double lo, out double hi) {
    lo = hi = double.NaN; List<double[]> all = new List<double[]>(); List<double[]> last = new List<double[]>(); DateTime before = DateTime.MinValue;
    if (Has("fan-log.csv")) try { foreach (string line in ReadShared(F("fan-log.csv")).Split('\n')) { string[] f = line.TrimEnd('\r').Split(','); DateTime t; if (f.Length < 14 || !DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
        double f1 = Num(f[6]), f2 = Num(f[7]), top = Math.Max(Num(f[8]), Num(f[9])); if (f[10] != "") top = Math.Max(top, Num(f[10])); if ((t - before).TotalSeconds > 15 || f[2] != "0" || f[5] != "0") last.Clear(); before = t; if (f[2] != "0" || f[5] != "0") continue;
        double[] x = { top, f1, f2, Num(f[1]) }; last.Add(x); if (last.Count > 4) last.RemoveAt(0); if (last.Count < 4 || last.Exists(delegate(double[] o) { return Math.Abs(o[1] - f1) > 100 || Math.Abs(o[2] - f2) > 100 || Math.Abs(o[0] - top) > 3 || o[3] != x[3]; })) continue; all.Add(x); } } catch (Exception e) { Log(e); }
    List<Point> a = new List<Point>(), b = new List<Point>(); for (int c = 25; c <= 100; c += 5) { List<double[]> h = all.FindAll(delegate(double[] x) { return x[0] >= c - 2.5 && x[0] < c + 2.5; }); if (h.Count < 5) continue; double at = 0; foreach (double[] x in h) at += x[0] / h.Count; Func<int, double> mid = delegate(int k) { List<double> v = h.ConvertAll<double>(delegate(double[] x) { return x[k]; }); v.Sort(); return v[v.Count / 2]; }; a.Add(new Point(at, mid(1))); b.Add(new Point(at, mid(2))); }
    if (a.Count > 0) { lo = a[0].X; hi = a[a.Count - 1].X; }
    foreach (Point g in new Point[] { new Point(60, 2200), new Point(70, 2500), new Point(90, 4100), new Point(95, 4300) }) foreach (List<Point> p in new List<Point>[] { a, b }) { double v = g.Y - (p == b ? 100 : 0); if (p.Count == 0 || g.X > p[p.Count - 1].X + 3 && v >= p[p.Count - 1].Y) p.Add(new Point(g.X, v)); }
    return new Curve { Name = "System", P = new List<Point>[] { a, b } };
  }
  static void FanWatch() {
    try { ScreenPower(); } catch (Exception e) { Log(e); }
    Microsoft.Win32.SystemEvents.SessionEnding += delegate { fanPause = fanClock.Elapsed.TotalSeconds + 60; FanRelease(); };      // a sign-out can still be cancelled: then it goes on after a minute
    Thread t = new Thread(delegate() { while (!fanStop) { try { FanLook(); } catch (Exception e) { Log(e); } fanKick.WaitOne(3000); } }); t.IsBackground = true; t.Start();
  }
  static void FanEnd() { fanStop = true; fanKick.Set(); FanRelease(); }
  static void FanRelease() { try { lock (fanGate) if (Has("fans-held")) WithDevice(3000, delegate { fanRun.Step(fanClock.Elapsed.TotalSeconds); }); } catch (Exception e) { Log(e); } }
  // Windows says when the screen goes off (also the start of sleep on this kind of laptop) and on again
  delegate int PowerCall(IntPtr context, int type, IntPtr setting); [StructLayout(LayoutKind.Sequential)] struct PowerAsk { public PowerCall Call; public IntPtr Context; } static PowerCall powerCall;
  [DllImport("powrprof.dll")] static extern int PowerSettingRegisterNotification(ref Guid setting, int flags, ref PowerAsk to, out IntPtr handle);
  static void ScreenPower() { powerCall = delegate(IntPtr c, int type, IntPtr s) { try { if (type == 0x8013 && s != IntPtr.Zero) { fanDark = Marshal.ReadInt32(s, 20) == 0; fanKick.Set(); } } catch { } return 0; };
    Guid g = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); PowerAsk to = new PowerAsk { Call = powerCall }; IntPtr h; int e = PowerSettingRegisterNotification(ref g, 2, ref to, out h); if (e != 0) WatchLog("fans: can't see the screen going off, error " + e); }

  // ---------------- the graph: temperature to speed, a line for each fan, points to drag ----------------
  class CurveBox : FrameworkElement {
    public Curve C; public int Fan = 2; public bool Stock; public double Lo, Hi; public Action Began, Done; Curve from; Point down; bool moved; public double Now = double.NaN; int pf = -1, pi = -1, lf = 0, li = 0; const double X0 = 40, X1 = 100, L = 48, R = 14, Tp = 12, Bt = 28;      // Fan: 0, 1, or 2 = both
    public CurveBox() { Height = 270; Focusable = true; Cursor = Cursors.Hand; FocusVisualStyle = null; }
    double W { get { return Math.Max(1, ActualWidth - L - R); } } double H { get { return Math.Max(1, ActualHeight - Tp - Bt); } }
    public Point Px(Point p) { return new Point(L + (p.X - X0) / (X1 - X0) * W, Tp + H - (p.Y - FanLow) / (FanHigh - FanLow) * H); }
    Point Un(Point q) { return new Point(X0 + (q.X - L) / W * (X1 - X0), FanLow + (Tp + H - q.Y) / H * (FanHigh - FanLow)); }
    FormattedText Say(string s, string c, double size) { return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, B(c)); }
    void Piece(DrawingContext d, Pen pen, int f, double a, double b) { if (b <= a) return; StreamGeometry g = new StreamGeometry(); using (StreamGeometryContext k = g.Open()) { k.BeginFigure(Px(new Point(a, At(C.P[f], a))), false, false); foreach (Point q in C.P[f]) if (q.X > a && q.X < b) k.LineTo(Px(q), true, false); k.LineTo(Px(new Point(b, At(C.P[f], b))), true, false); } d.DrawGeometry(null, pen, g); }
    protected override void OnRender(DrawingContext d) {
      d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); Pen grid = new Pen(B("#2A312E"), 1);
      for (int v = FanLow; v <= FanHigh; v += 1000) { double y = Px(new Point(X0, v)).Y; d.DrawLine(grid, new Point(L, y), new Point(L + W, y)); FormattedText t = Say(v.ToString("N0", CultureInfo.InvariantCulture), Text3, 11.5); d.DrawText(t, new Point(L - 8 - t.Width, y - t.Height / 2)); }
      for (int c = 40; c <= 100; c += 10) { double x = Px(new Point(c, FanLow)).X; d.DrawLine(grid, new Point(x, Tp), new Point(x, Tp + H)); FormattedText t = Say(c + "\u00B0C", Text3, 11.5); d.DrawText(t, new Point(x - t.Width / 2, Tp + H + 7)); }
      if (!double.IsNaN(Now)) { double x = Px(new Point(Math.Max(X0, Math.Min(X1, Now)), FanLow)).X; d.DrawLine(new Pen(B(Text2), 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }, new Point(x, Tp), new Point(x, Tp + H)); FormattedText t = Say("now " + Math.Round(Now) + "\u00B0", Text2, 11.5); d.DrawText(t, new Point(x + 5 + t.Width > L + W ? x - 5 - t.Width : x + 5, Tp)); }
      if (C != null && Stock) { foreach (int f in new int[] { 1, 0 }) { Pen full = new Pen(B(f == 0 ? Green : Blue), f == 0 ? 2 : 4), dash = new Pen(B(f == 0 ? Green : Blue), f == 0 ? 2 : 3) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) }; double a = double.IsNaN(Lo) ? X1 : Math.Max(X0, Lo - 1), b = double.IsNaN(Lo) ? X1 : Math.Min(X1, Hi + 1); Piece(d, dash, f, X0, a); Piece(d, full, f, a, b); Piece(d, dash, f, b, X1); } return; }
      if (C == null) return; foreach (int f in new int[] { 1, 0 }) { bool on = Fan == 2 || Fan == f; List<Point> p = C.P[f]; Pen pen = new Pen(B(f == 0 ? Green : Blue), f == 0 ? 2 : 4) { LineJoin = PenLineJoin.Round }; if (!on) d.PushOpacity(0.45);
        StreamGeometry g = new StreamGeometry(); using (StreamGeometryContext k = g.Open()) { k.BeginFigure(Px(new Point(X0, At(p, X0))), false, false); foreach (Point q in p) if (q.X > X0 && q.X < X1) k.LineTo(Px(q), true, false); k.LineTo(Px(new Point(X1, At(p, X1))), true, false); } d.DrawGeometry(null, pen, g);
        for (int i = 0; i < p.Count; i++) { bool sel = i == li && on && IsKeyboardFocused; d.DrawEllipse(B(f == 0 ? Green : Blue), sel || pi == i && on ? new Pen(Brushes.White, 2) : null, Px(p[i]), f == 0 ? 5.5 : 7.5, f == 0 ? 5.5 : 7.5); } if (!on) d.Pop(); }
      if (pi >= 0) { Point q = C.P[pf][pi]; FormattedText t = Say((int)q.X + "\u00B0C, " + q.Y.ToString("N0", CultureInfo.InvariantCulture) + " RPM", Text1, 13); Point at = Px(q); d.DrawText(t, new Point(Math.Max(L, Math.Min(L + W - t.Width, at.X - t.Width / 2)), at.Y > Tp + 34 ? at.Y - 30 : at.Y + 14)); }
    }
    public bool Near(Point q, out int f, out int i) { double best = 22 * 22; f = i = -1; for (int k = 0; k < 2; k++) if (Fan == 2 || Fan == k) for (int n = 0; n < C.P[k].Count; n++) { Vector v = Px(C.P[k][n]) - q; if (v.LengthSquared < best) { best = v.LengthSquared; f = k; i = n; } } return i >= 0; }
    // Moves point i of fan f. With both fans picked, the other fan's point with the same number goes along by the same amount.
    public void MovePoint(int f, int i, Point to) { if (from != null) for (int k = 0; k < 2; k++) C.P[k] = new List<Point>(from.P[k]); Point old = C.P[f][i]; to = Fit(C.P[f], i, to); C.P[f][i] = to; Rise(C.P[f], i); int o = 1 - f; if (Fan == 2 && i < C.P[o].Count) { C.P[o][i] = Fit(C.P[o], i, C.P[o][i] + (to - old)); Rise(C.P[o], i); } InvalidateVisual(); }
    // hotter is never slower: the points after it go up with it, the points before it go down with it
    static void Rise(List<Point> p, int i) { for (int n = 0; n < p.Count; n++) if (n < i ? p[n].Y > p[i].Y : p[n].Y < p[i].Y) p[n] = new Point(p[n].X, p[i].Y); }
    static Point Fit(List<Point> p, int i, Point to) { double lo = i > 0 ? p[i - 1].X + 1 : X0, hi = i < p.Count - 1 ? p[i + 1].X - 1 : X1; return new Point(Math.Max(lo, Math.Min(hi, Math.Round(to.X))), Rpm100(to.Y)); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); int f, i; if (C == null || !Near(e.GetPosition(this), out f, out i)) return; from = C.Copy(C.Name); down = e.GetPosition(this); moved = false; pf = lf = f; pi = li = i; CaptureMouse(); InvalidateVisual(); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { if (pi < 0 || !IsMouseCaptured) return; if (!moved) { if ((e.GetPosition(this) - down).Length < 3) return; moved = true; if (Began != null) Began(); } MovePoint(pf, pi, Un(e.GetPosition(this))); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (pi < 0) return; ReleaseMouseCapture(); }
    protected override void OnLostMouseCapture(MouseEventArgs e) { if (pi < 0) return; pi = pf = -1; from = null; InvalidateVisual(); if (moved && Done != null) Done(); }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); } protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
    // Left and Right pick a point, Up and Down change its speed, with Ctrl Left and Right change its temperature
    protected override void OnKeyDown(KeyEventArgs e) { if (C == null) return; if (Fan != 2) lf = Fan; int n = C.P[lf].Count; li = Math.Min(li, n - 1); bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0; Vector v = new Vector(0, 0);
      if (e.Key == Key.Up) v.Y = 100; else if (e.Key == Key.Down) v.Y = -100; else if (e.Key == Key.Left || e.Key == Key.Right) { int k = e.Key == Key.Left ? -1 : 1; if (ctrl) v.X = k; else li = Math.Max(0, Math.Min(n - 1, li + k)); } else return; e.Handled = true; if (v.X != 0 || v.Y != 0) { if (Began != null) Began(); MovePoint(lf, li, C.P[lf][li] + v); if (Done != null) Done(); } InvalidateVisual(); }
  }

  // ---------------- the page ----------------
  static volatile int[] fanNow, fanHeat; static double fanTop = double.NaN, fanDie = double.NaN; static volatile int fanReader, fanTried;      // read in the background while the page is open
  static void ReadFans() { int id = ++fanReader; Background(delegate { while (id == fanReader) { int[] r = null, h = null; WithDevice(2000, delegate { r = Ec.Rpms(); h = port.Temps(); }); double die = port.Die(); fanDie = die; fanTried++; if (r != null && r[0] >= 0 && r[1] >= 0) fanNow = r; if (h != null) fanHeat = h; for (int i = 0; i < 20 && id == fanReader; i++) Thread.Sleep(100); } }); }
  static int fanSide = -1;      // which settings the page opens with: 0 = plugged in, 1 = on battery, -1 = the ones that count now
  static int fanEdit = 2;      // which line the graph moves: 0, 1, or 2 = both
  static FrameworkElement FansPage() {
    bool chosen = fanSide >= 0, battery = chosen ? fanSide == 1 : !OnAC; fanSide = -1; FanPick pick = ReadPick(battery); Dispatcher ui = Dispatcher.CurrentDispatcher; ReadFans();
    TextBlock n1 = Digits("\u2013", 34), n2 = Digits("\u2013", 34), heat = T("", 14, Text2), say = T("", 14, Text2); Func<string, string, TextBlock, UIElement> dial = delegate(string ink, string name, TextBlock n) { StackPanel h = new StackPanel { Orientation = Orientation.Horizontal }; h.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = B(ink), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }); h.Children.Add(T(name, 14, Text2)); return Stack(0, h, n); };
    StackPanel live = Stack(8, Columns(20, new double[] { 1, 1, 2 }, dial(Green, "Fan 1", n1), dial(Blue, "Fan 2", n2), Stack(4, T("Temperatures", 14, Text2), heat)), say);

    // the four choices
    string[][] four = { new string[] { "system", "System curve", "The laptop decides, as it came" }, new string[] { "curve", "Custom curve", "Speed follows the temperature" }, new string[] { "custom", "Custom speed", "A fixed speed for each fan" }, new string[] { "max", "Max fans", "Both at full speed" } };
    Button[] tiles = new Button[4]; Border curveCard = null, speedCard = null; Action curveLook = null; Action paint = delegate { for (int i = 0; i < 4; i++) { bool on = pick.Use == four[i][0]; tiles[i].Background = on ? B("#1F4A19") : B("#1B201E"); tiles[i].BorderBrush = B(on ? Green : Edge); System.Windows.Automation.AutomationProperties.SetName(tiles[i], four[i][1] + (on ? ", chosen" : "")); } curveCard.IsEnabled = pick.Use == "curve"; curveCard.Opacity = curveCard.IsEnabled ? 1 : pick.Use == "system" ? 0.6 : 0.4; speedCard.Visibility = pick.Use == "custom" ? Visibility.Visible : Visibility.Collapsed; curveLook(); };
    for (int i = 0; i < 4; i++) { string[] f = four[i]; Button b = new Button { Style = (Style)look["Tile"], Content = Stack(3, T(f[1], 15, Text1, true), T(f[2], 12.5, Text2)) }; b.Click += delegate { if (pick.Use == f[0]) return; string old = pick.Use; try { pick.Use = f[0]; SavePick(pick); WatchLog("fans" + (battery ? " on battery" : "") + ": " + f[1]); } catch (Exception e) { pick.Use = old; Log(e); failed(e.Message); } paint(); }; tiles[i] = b; }

    // the curve
    Curve c = FindCurve(pick.Curve) ?? FindCurve("Medium"); CurveBox box = new CurveBox { C = c, Fan = fanEdit }; System.Windows.Automation.AutomationProperties.SetName(box, "Curve graph. Left and Right pick a point, Up and Down change its speed."); WrapPanel names = new WrapPanel(), which = new WrapPanel(); TextBlock note = T("", 13, Text3);
    TextBox title = new TextBox { Style = (Style)look["Box"], Width = 190, MaxLength = 24 }; System.Windows.Automation.AutomationProperties.SetName(title, "Name for this curve"); Button drop = null; Action list = null;
    Action<Button, bool> chip = delegate(Button b, bool on) { b.MinHeight = 34; b.Margin = new Thickness(0, 0, 6, 6); b.Background = on ? B("#1F4A19") : Brushes.Transparent; b.BorderBrush = B(on ? Green : Edge); b.Foreground = B(on ? "#FFFFFF" : Text2); };
    Action<string> use = delegate(string name) { Curve x = FindCurve(name); if (x == null) return; pick.Curve = x.Name; SavePick(pick); box.C = x; box.InvalidateVisual(); list(); };
    list = delegate { names.Children.Clear(); List<Curve> all = Curves(); bool draft = false; foreach (Curve k0 in all) { Curve k = k0; draft |= Same(k.Name, Draft); Button b = Btn(k.Name, delegate { use(k.Name); }); chip(b, Same(k.Name, box.C.Name)); names.Children.Add(b); }
      if (!draft) { Button b = Btn(Draft, delegate { SaveCurve(box.C.Copy(Draft)); use(Draft); }); chip(b, false); names.Children.Add(b); }
      bool built = IsBuiltIn(box.C.Name), mine = !built && !Same(box.C.Name, Draft); drop.Visibility = mine ? Visibility.Visible : Visibility.Collapsed; note.Text = built ? "Drag a point to make your own version of it." : mine ? "Drag the points. Changes to \"" + box.C.Name + "\" are kept right away." : "Drag the points to shape it. Give it a name to add it to the list."; };
    box.Began = delegate { if (!IsBuiltIn(box.C.Name)) return; box.C = box.C.Copy(Draft); };      // a built-in curve stays as it is: dragging starts a new "Custom"
    box.Done = delegate { try { SaveCurve(box.C); bool other = !Same(pick.Curve, box.C.Name); pick.Curve = box.C.Name; if (other) SavePick(pick); list(); } catch (Exception e) { Log(e); failed(e.Message); } };
    string[] lines = { "Fan 1", "Fan 2", "Both fans" }; Action pickLine = null; pickLine = delegate { which.Children.Clear(); foreach (int k0 in new int[] { 2, 0, 1 }) { int k = k0; Button b = Btn(lines[k], delegate { fanEdit = box.Fan = k; box.InvalidateVisual(); pickLine(); }); chip(b, k == box.Fan); System.Windows.Automation.AutomationProperties.SetName(b, "Drag " + lines[k]); which.Children.Add(b); } }; pickLine();
    Button save = Btn("Save as new", delegate { string s = Regex.Replace(title.Text, "[^\\w .+-]", "").Trim(); if (s == "") { note.Text = "Type a name first."; return; } if (IsBuiltIn(s) || Same(s, Draft)) { note.Text = "\"" + s + "\" is taken. Pick another name."; return; } if (FindCurve(s) != null && !Same(s, box.C.Name) && !sure("Replace the curve \"" + s + "\"?")) return; bool draft = Same(box.C.Name, Draft); SaveCurve(box.C.Copy(s)); title.Text = ""; use(s); if (draft) { DropCurve(Draft); list(); } note.Text = "Saved as \"" + s + "\"."; WatchLog("fans: curve saved, " + s); }); save.Margin = new Thickness(8, 0, 0, 0);
    drop = Btn("Delete", delegate { string s = box.C.Name; if (!sure("Delete the curve \"" + s + "\"?")) return; use("Medium"); DropCurve(s); list(); }); drop.Margin = new Thickness(8, 0, 0, 0);
    list(); StackPanel saveRow = new StackPanel { Orientation = Orientation.Horizontal }; TextBlock nameIt = T("Name", 14, Text2); nameIt.VerticalAlignment = VerticalAlignment.Center; nameIt.Margin = new Thickness(0, 0, 10, 0); saveRow.Children.Add(nameIt); saveRow.Children.Add(title); saveRow.Children.Add(save); saveRow.Children.Add(drop); ((FrameworkElement)which).VerticalAlignment = VerticalAlignment.Center;
    TextBlock head = T("Custom curve", 15.5, Text1, true); curveCard = Card(Stack(10, head, names, box, Split(note, which), saveRow));
    curveLook = delegate { bool stock = pick.Use == "system"; head.Text = stock ? "System curve" : "Custom curve"; names.Visibility = which.Visibility = saveRow.Visibility = stock ? Visibility.Collapsed : Visibility.Visible;
      if (stock) { box.Stock = true; box.C = SystemCurve(out box.Lo, out box.Hi); note.Text = double.IsNaN(box.Lo) ? "An estimate for now. It is measured while the laptop runs its own curve." : box.Hi - box.Lo < 1 ? "Measured on this laptop at " + Math.Round(box.Lo) + "\u00B0C. Dashed is an estimate until it has been that warm." : "Measured on this laptop from " + Math.Round(box.Lo) + " to " + Math.Round(box.Hi) + "\u00B0C. Dashed is an estimate until it has been that warm."; System.Windows.Automation.AutomationProperties.SetName(box, "The laptop's own curve"); }
      else if (box.Stock) { box.Stock = false; box.C = FindCurve(pick.Curve) ?? FindCurve("Medium"); System.Windows.Automation.AutomationProperties.SetName(box, "Curve graph. Left and Right pick a point, Up and Down change its speed."); list(); } box.InvalidateVisual(); };

    // a speed for each fan
    DispatcherTimer later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) }; later.Tick += delegate { later.Stop(); try { SavePick(pick); } catch (Exception e) { Log(e); failed(e.Message); } };
    Func<string, string, int, Action<int>, UIElement> slide = delegate(string color, string name, int now, Action<int> set) { TextBlock v = Digits(now.ToString("N0", CultureInfo.InvariantCulture) + " RPM", 14); Slider l = new Slider { Style = (Style)look["Slide"], Minimum = FanLow, Maximum = FanHigh, TickFrequency = 100, IsSnapToTickEnabled = true, SmallChange = 100, LargeChange = 500, Value = now }; System.Windows.Automation.AutomationProperties.SetName(l, name + " speed"); l.ValueChanged += delegate { int x = Rpm100(l.Value); v.Text = x.ToString("N0", CultureInfo.InvariantCulture) + " RPM"; set(x); later.Stop(); later.Start(); }; return Stack(2, Split(T(name, 14, Text1), v), l); };
    speedCard = Card(Stack(14, T("Custom speed", 15.5, Text1, true), Columns(28, new double[] { 1, 1 }, slide(Green, "Fan 1", pick.One, delegate(int x) { pick.One = x; }), slide(Blue, "Fan 2", pick.Two, delegate(int x) { pick.Two = x; }))));
    paint();
    tick = delegate { int[] r = fanNow, h = fanHeat; if (r != null) { n1.Text = r[0].ToString("N0", CultureInfo.InvariantCulture); n2.Text = r[1].ToString("N0", CultureInfo.InvariantCulture); } if (h != null) { bool dies = !double.IsNaN(fanDie); heat.Text = (dies ? "Processor " + Math.Round(fanDie) : "Near the processor " + h[0]) + "\u00B0C" + (h[1] > 0 ? "\nGraphics " + h[1] + "\u00B0C" : ""); double top = pick.Use == "curve" && battery == !OnAC && !double.IsNaN(fanTop) ? fanTop : Math.Max(h[0], dies ? Math.Max(h[1], fanDie) : h[1]); if (top != box.Now) { box.Now = top; box.InvalidateVisual(); } } bool counts = battery == !OnAC; if (!chosen && !counts && !box.IsMouseCaptured && title.Text == "") { Go("Fans"); return; } int[] g = fanGoal; int gap = g == null || r == null ? 0 : Math.Max(g[0] - r[0], g[1] - r[1]); string s = r == null && fanTried > 2 ? "The laptop doesn't answer, so the fans can't be read or set right now." : !counts ? battery ? "These settings count while the laptop runs on battery." : "These settings count while the charger is in." : pick.Use == "system" ? "" : fanSay + (gap >= 300 ? " Getting there takes about " + Math.Ceiling(gap / 250.0) * 10 + " s: the laptop limits how fast its fans speed up." : ""); say.Text = s; say.Visibility = s == "" ? Visibility.Collapsed : Visibility.Visible; };
    StackPanel sides = new StackPanel { Orientation = Orientation.Horizontal }; TextBlock lead = T("Settings for", 14, Text2); lead.VerticalAlignment = VerticalAlignment.Center; lead.Margin = new Thickness(0, 0, 12, 6); sides.Children.Add(lead);
    for (int i = 0; i < 2; i++) { int k = i; bool on = (k == 1) == battery; string name = k == 0 ? "Plugged in" : "On battery"; Button b = Btn(name, delegate { fanSide = k; Go("Fans"); }); chip(b, on); System.Windows.Automation.AutomationProperties.SetName(b, "Settings for " + name + (on ? ", shown" : "")); sides.Children.Add(b); }
    return Stack(20, Head("Fans", "Speeds in RPM, straight from the fans.", null), Card(live), Stack(6, sides, Columns(12, new double[] { 1, 1, 1, 1 }, tiles)), speedCard, curveCard, T("Quiet mode uses the system curve, and a game mode with max fans keeps them. In the Custom modes games use, the laptop keeps fans set here at 3,800 RPM or more. If it gets hot, both go to full speed whatever is picked.", 13, Text3));
  }
}
