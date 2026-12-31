// App.cs  -  part of BladeTune.exe: the main window (nine pages), its look, and the tray icon.
//   BladeTune.exe          runs near the clock, waits for the shortcut, looks up new Steam games (see GameMode.cs)
//   BladeTune.exe -open    opens the window (in the copy that is already running, if there is one)
// The window only reads and writes the small files next to it; Watcher.ps1 (modes) and Recorder.ps1 (recordings) do the work.
//   hold = no mode changes, learn-off = no autotune, battery-games-off = games stay on Silent on battery, claude-on = Claude may look games up,
//   quiet.txt = quiet mode (Quiet.cs), toasts-off = no notifications, game-folders.txt = where games are, hotkey.txt = the letter of the shortcut
using System; using System.Collections.Generic; using System.Diagnostics; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Text.RegularExpressions;
using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Controls.Primitives; using System.Windows.Interop; using System.Windows.Markup; using System.Windows.Media; using System.Windows.Threading;
using WF = System.Windows.Forms;

static partial class GameMode {
  [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
  static Func<string, bool> sure = delegate(string q) { return MessageBox.Show(main, q, Title, MessageBoxButton.OKCancel) == MessageBoxResult.OK; };
  static Action<string> failed = delegate(string e) { MessageBox.Show(main, "That didn't work: " + e, Title); };
  static Window main; static string page = "Now"; static Action tick; static ContentControl body; static StackPanel nav; static WF.NotifyIcon tray; static ResourceDictionary look;
  static string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
  static readonly string[] Pages = { "Now", "Games", "Autotune", "Battery", "History", "Active time", "Fans", "Overlay", "Settings" };
  const string Green = "#44D62C", Text1 = "#EEF2F0", Text2 = "#C9D1CD", Text3 = "#A9B3AF", CardBg = "#161A18", Edge = "#39423E", Blue = "#6F9FC4", Amber = "#FFB020";

  // ---------------- small helpers ----------------
  static string F(string name) { return Path.Combine(Dir, name); }
  static bool Has(string flag) { return File.Exists(F(flag)); }
  static void Flag(string flag, bool on) { if (on) File.WriteAllText(F(flag), ""); else File.Delete(F(flag)); }
  static string ReadOr(string f, string other) { try { return ReadShared(f).Trim('\uFEFF', '\r', '\n', ' '); } catch { return other; } }
  static bool? acTest; static bool OnAC { get { if (acTest != null) return acTest.Value; return WF.SystemInformation.PowerStatus.PowerLineStatus == WF.PowerLineStatus.Online; } }
  static string Current() { return Has("active.txt") ? ReadOr(F("current-game.txt"), "") : ""; }           // the running game's name in the list
  static void WatchLog(string s) { try { File.AppendAllText(F("watcher.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + s + " (BladeTune window)\r\n"); } catch { } }
  static Brush B(string c) { Brush b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
  // one program at a time talks to the laptop: the watcher and the recorder use the same lock
  static string Run(string exe, string args) {
    if (!exe.EndsWith("bhelper.exe", StringComparison.OrdinalIgnoreCase)) return RunNow(exe, args);
    using (Mutex m = new Mutex(false, @"Local\BladeTuneDevice")) { bool own = false; try { try { own = m.WaitOne(5000); } catch (AbandonedMutexException) { own = true; } if (own && Regex.IsMatch(args, "^set (cpu|gpu|fan) ") && Has("fans-held")) FansBack(); return RunNow(exe, args); } finally { if (own) m.ReleaseMutex(); } }
  }
  static string RunNow(string exe, string args) {
    try { ProcessStartInfo i = new ProcessStartInfo(exe, args); i.UseShellExecute = false; i.CreateNoWindow = true; i.RedirectStandardOutput = true; i.StandardOutputEncoding = Encoding.UTF8;
      using (Process p = Process.Start(i)) { string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(8000); return o; } } catch { return ""; }
  }
  static void Background(Action a) { Thread t = new Thread(delegate() { try { a(); } catch (Exception e) { Log(e); } }); t.IsBackground = true; t.Start(); }

  static TextBlock T(string s, double size, string color, bool bold = false) { return new TextBlock { Text = s, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap }; }
  static TextBlock Digits(string s, double size) { TextBlock t = T(s, size, Text1); t.FontFamily = new FontFamily("Bahnschrift, Segoe UI"); return t; }
  static StackPanel Stack(double gap, params UIElement[] all) { StackPanel s = new StackPanel(); foreach (UIElement e in all) Put(s, gap, e); return s; }
  static void Put(StackPanel s, double gap, UIElement e) { FrameworkElement f = e as FrameworkElement; if (f != null && s.Children.Count > 0) f.Margin = new Thickness(f.Margin.Left, gap, f.Margin.Right, f.Margin.Bottom); s.Children.Add(e); }
  static Border Card(UIElement child) { return new Border { Background = B(CardBg), CornerRadius = new CornerRadius(10), Padding = new Thickness(20), Child = child }; }
  static Grid Split(UIElement left, UIElement right) { Grid g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.Children.Add(left); Grid.SetColumn(right, 1); g.Children.Add(right); return g; }
  static Grid Columns(double gap, double[] parts, params UIElement[] all) { Grid g = new Grid(); for (int i = 0; i < all.Length; i++) { if (i > 0) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(parts[i], GridUnitType.Star) }); Grid.SetColumn(all[i], i * 2); g.Children.Add(all[i]); } return g; }
  // side by side, or under each other in a small window
  static Grid Adaptive(double gap, double below, FrameworkElement a, FrameworkElement b) { Grid g = Columns(gap, new double[] { 1, 1 }, a, b); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.SizeChanged += delegate { bool one = g.ActualWidth < below; Grid.SetColumnSpan(a, one ? 3 : 1); Grid.SetColumn(b, one ? 0 : 2); Grid.SetColumnSpan(b, one ? 3 : 1); Grid.SetRow(b, one ? 1 : 0); b.Margin = new Thickness(0, one ? gap : 0, 0, 0); }; return g; }
  static Button Btn(string text, Action click) { Button b = new Button { Content = text, Style = (Style)look["Btn"], HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }; b.Click += delegate { try { click(); } catch (Exception e) { Log(e); failed(e.Message); } }; return b; }
  static UIElement Switch(string name, string about, Func<bool> get, Action<bool> set) {
    ToggleButton t = new ToggleButton { Style = (Style)look["Switch"], IsChecked = get(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) }; System.Windows.Automation.AutomationProperties.SetName(t, name);
    t.Click += delegate { try { set(t.IsChecked == true); } catch (Exception e) { Log(e); failed(e.Message); } t.IsChecked = get(); };
    return Split(Stack(1, T(name, 14, Text1), T(about, 12.5, Text3)), t);
  }
  static ComboBox Pick(IEnumerable<string> all, string now, Action<string> set) {
    ComboBox c = new ComboBox { Style = (Style)look["Combo"] }; foreach (string s in all) c.Items.Add(s); if (now != null && !c.Items.Contains(now)) c.Items.Add(now); c.SelectedItem = now; bool busy = false;
    c.SelectionChanged += delegate { if (busy || c.SelectedItem == null) return; try { set((string)c.SelectedItem); } catch (Exception e) { Log(e); busy = true; c.SelectedItem = now; busy = false; failed(e.Message); } }; return c;
  }
  static UIElement Head(string title, string sub, UIElement right) { StackPanel s = Stack(0, T(title, 27, Text1, true)); if (sub != null) s.Children.Add(T(sub, 14, Text3)); if (right == null) return s; ((FrameworkElement)right).VerticalAlignment = VerticalAlignment.Center; return Split(s, right); }

  // ---------------- charts ----------------
  class Line { public string Color; public List<Point> P = new List<Point>(); public bool Dash; public double Width = 2; }
  class Chart : FrameworkElement {
    public List<Line> Lines = new List<Line>(); public string[] Rows; public double MinX, MaxX = 1, MinY, MaxY = 1; public Func<double, string> XText; public double Left = 40; public List<KeyValuePair<Point, string>> Notes = new List<KeyValuePair<Point, string>>();
    FormattedText Say(string s, string color, double size) { return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, B(color)); }
    protected override void OnRender(DrawingContext d) {
      double w = ActualWidth - Left - 12, top = 14, h = ActualHeight - top - (XText == null ? 8 : 26); if (w < 20 || h < 20) return; d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
      Func<Point, Point> at = delegate(Point p) { return new Point(Left + (MaxX > MinX ? (p.X - MinX) / (MaxX - MinX) : 0) * w, top + h - (MaxY > MinY ? (p.Y - MinY) / (MaxY - MinY) : 0) * h); };
      Pen grid = new Pen(B("#2A312E"), 1); int n = Rows != null ? Rows.Length : 5;
      for (int i = 0; i < n; i++) { double y = top + h - h * i / (n - 1); d.DrawLine(grid, new Point(Left, y), new Point(Left + w, y)); FormattedText t = Say(Rows != null ? Rows[i] : Math.Round(MinY + (MaxY - MinY) * i / (n - 1)).ToString(), Rows != null ? Text2 : Text3, Rows != null ? 13 : 11.5); d.DrawText(t, new Point(Rows != null ? 0 : Left - 8 - t.Width, y - t.Height / 2)); }
      int nx = w < 420 ? 3 : 5; if (XText != null) for (int i = 0; i < nx; i++) { double x = MinX + (MaxX - MinX) * i / (nx - 1); FormattedText t = Say(XText(x), Text3, 11.5); double px = at(new Point(x, MinY)).X; d.DrawText(t, new Point(i == 0 ? px : i == nx - 1 ? px - t.Width : px - t.Width / 2, top + h + 7)); }
      foreach (Line l in Lines) { Pen pen = new Pen(B(l.Color), l.Width) { LineJoin = PenLineJoin.Round, DashStyle = l.Dash ? new DashStyle(new double[] { 2, 1.5 }, 0) : DashStyles.Solid }; StreamGeometry g = new StreamGeometry(); using (StreamGeometryContext c = g.Open()) { bool pen_ = false; foreach (Point p in l.P) { if (double.IsNaN(p.Y)) { pen_ = false; continue; } Point q = at(new Point(p.X, Math.Max(MinY, Math.Min(MaxY, p.Y)))); if (!pen_) { c.BeginFigure(q, false, false); pen_ = true; } else c.LineTo(q, true, false); } } d.DrawGeometry(null, pen, g); }
      foreach (KeyValuePair<Point, string> k in Notes) { Point q = at(k.Key); d.DrawEllipse(B(Green), null, q, 5, 5); FormattedText t = Say(k.Value, Text1, 12.5); d.DrawText(t, new Point(Math.Min(q.X + 8, Left + w - t.Width), q.Y - t.Height - 5)); }
    }
  }
  static double Nice(double top) { foreach (double s in new double[] { 20, 40, 60, 80, 100, 120, 160, 200, 240, 320, 400 }) if (top <= s) return s; return Math.Ceiling(top / 100) * 100; }

  // ---------------- readings, taken in the background while the window is open ----------------
  class Reads { public string Mode = "", Cpu = "", Gpu = "", Fan = ""; public Dictionary<string, string> Row; public List<double> Fps = new List<double>(); public double CpuUse = double.NaN, GpuT = double.NaN, GpuW = double.NaN, Watts = double.NaN, Wh = double.NaN; public bool AC; public int Pct; }
  static volatile Reads reads; static volatile bool recheck; static int readerId;
  static void StartReader() {
    int id = ++readerId;
    Background(delegate {
      PerformanceCounter use = null; int n = 0; Reads old = new Reads(); long capId = 0;
      while (id == readerId) {
        Reads r = new Reads { Mode = old.Mode, Cpu = old.Cpu, Gpu = old.Gpu, Fan = old.Fan, GpuT = old.GpuT, GpuW = old.GpuW, Watts = old.Watts, Wh = old.Wh, AC = OnAC, Pct = (int)Math.Round(WF.SystemInformation.PowerStatus.BatteryLifePercent * 100) };
        if (recheck || n % 6 == 0) { recheck = false; string s = Run(F("bhelper.exe"), "status"); Func<string, string> get = delegate(string k) { Match m = Regex.Match(s, k + @":\s*(\w+)"); return m.Success ? m.Groups[1].Value : ""; }; r.Mode = get("Performance"); r.Cpu = get("CPU Boost"); r.Gpu = get("GPU Boost"); r.Fan = get("Max Fan"); }
        try { r.Row = Latest(); if (r.Row != null) r.Fps = LastFps(120); } catch { }
        if (n == 0) reads = r;   // the mode first; the first processor and battery readings take a few seconds
        if (r.Row == null) {
          try { if (use == null) use = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); r.CpuUse = Math.Min(100, use.NextValue()); } catch { }
          if (r.AC && n % 3 == 0) { string[] g = Run("nvidia-smi", "--query-gpu=temperature.gpu,power.draw --format=csv,noheader,nounits").Split(','); if (g.Length == 2) { r.GpuT = Num(g[0]); r.GpuW = Num(g[1]); } } else if (!r.AC) r.GpuT = r.GpuW = double.NaN;   // on battery, asking would keep the graphics chip awake
        }
        if (n % 3 == 0) try { using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher(@"root\wmi", "SELECT DischargeRate, RemainingCapacity FROM BatteryStatus")) foreach (System.Management.ManagementObject o in q.Get()) { r.Watts = Convert.ToDouble(o["DischargeRate"]) / 1000; r.Wh = Convert.ToDouble(o["RemainingCapacity"]) / 1000; break; } } catch { }
        reads = old = r; n++; capId++; for (int i = 0; i < 10 && id == readerId && !recheck; i++) Thread.Sleep(100);
      }
    });
  }
  static List<string> TailRows(string file, int bytes, out List<string> cols) {
    using (FileStream s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
      byte[] h = new byte[4096]; int n = s.Read(h, 0, h.Length); string head = Encoding.UTF8.GetString(h, 0, n); int e = head.IndexOf('\n'); cols = CsvLine(head.Substring(0, Math.Max(e, 0)).Trim('\r', '\uFEFF')); long first = Encoding.UTF8.GetByteCount(head.Substring(0, e + 1)), from = Math.Max(first, s.Length - bytes); s.Position = from;
      List<string> r = new List<string>(); using (StreamReader sr = new StreamReader(s, Encoding.UTF8)) { string line; if (from > first) sr.ReadLine(); while ((line = sr.ReadLine()) != null) if (line != "") r.Add(line); } return r; }
  }
  static List<double> LastFps(int count) {
    FileInfo last = null; foreach (FileInfo f in new DirectoryInfo(Path.Combine(perfDir, "sessions")).GetFiles("*.csv")) if (last == null || f.LastWriteTimeUtc > last.LastWriteTimeUtc) last = f;
    List<string> cols; List<string> rows = TailRows(last.FullName, 60000, out cols); int k = cols.IndexOf("fps"); List<double> r = new List<double>(); for (int i = Math.Max(0, rows.Count - count); i < rows.Count; i++) { List<string> v = CsvLine(rows[i]); r.Add(v.Count == cols.Count ? Num(v[k]) : double.NaN); } return r;
  }

  // ---------------- the game list ----------------
  class ModeDef { public string Name, Cpu, Gpu, Fans; public string About { get { return "CPU " + Cpu + ", GPU " + Gpu + (Fans == "max" ? ", max fans" : ""); } } }
  static List<ModeDef> Defs() { List<ModeDef> r = new List<ModeDef>(); foreach (string s in Modes("")) { Match m = Regex.Match(s ?? "", @"^(.+?) = CPU (\w+)\s*,\s*GPU (\w+)\s*,\s*fans (\w+)", RegexOptions.IgnoreCase); if (m.Success) r.Add(new ModeDef { Name = m.Groups[1].Value, Cpu = m.Groups[2].Value.ToLower(), Gpu = m.Groups[3].Value.ToLower(), Fans = m.Groups[4].Value.ToLower() }); } return r; }
  static List<string[]> GameList() {
    List<string[]> r = new List<string[]>(); string section = "";
    foreach (string line in ReadShared(List).Split('\n')) { Match m = Regex.Match(line, @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; } if (section != "games" || line.TrimStart().StartsWith("#")) continue; m = Regex.Match(line, @"^\s*(.+?)\s*=\s*([^=]+?)\s*$"); if (m.Success) r.Add(new string[] { m.Groups[1].Value, m.Groups[2].Value }); }
    r.Sort(delegate(string[] a, string[] b) { bool ia = Same(a[1], "ignore"), ib = Same(b[1], "ignore"); return ia != ib ? (ia ? 1 : -1) : string.Compare(a[0], b[0], StringComparison.OrdinalIgnoreCase); }); return r;
  }
  static void SaveDef(ModeDef d) {
    List<string> lines = new List<string>(Regex.Split(File.ReadAllText(List), "\r?\n")); string section = ""; bool ok = false;
    for (int i = 0; i < lines.Count; i++) { Match m = Regex.Match(lines[i], @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; } m = Regex.Match(lines[i], @"^\s*(.+?)\s*=\s*CPU "); if (section == "modes" && m.Success && Same(m.Groups[1].Value, d.Name)) { lines[i] = d.Name.PadRight(9) + " = CPU " + d.Cpu + ", GPU " + d.Gpu + ", fans " + d.Fans; ok = true; } }
    if (!ok) throw new Exception("mode " + d.Name + " is not in the list"); File.Copy(List, List + ".bak", true); File.WriteAllText(List, string.Join("\r\n", lines.ToArray()).TrimEnd() + "\r\n", new UTF8Encoding(false));
  }
  static void RemoveGame(string game) {
    if (IsLocked(game)) SetLock(game, false);
    List<string> lines = new List<string>(Regex.Split(File.ReadAllText(List), "\r?\n")); string section = ""; File.Copy(List, List + ".bak", true);
    for (int i = 0; i < lines.Count; i++) { Match m = Regex.Match(lines[i], @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; } m = Regex.Match(lines[i], @"^\s*(.+?)\s*=\s*[^=]+$"); if (section == "games" && m.Success && !lines[i].TrimStart().StartsWith("#") && Same(m.Groups[1].Value, game)) { lines.RemoveAt(i); i--; } }
    File.WriteAllText(List, string.Join("\r\n", lines.ToArray()).TrimEnd() + "\r\n", new UTF8Encoding(false));
  }
  // The running game is a benchmark (Watcher.ps1 found it by name): the mode it gets when it is not in the list. The names of the processor ones are the same there.
  static string BenchMode(string game) { if (game == "" || !Same(game, Current())) return null; Match m = Regex.Match(ReadOr(F("active.txt"), ""), @"^\uFEFF?benchmark: .*?([^\\]+?)(\.exe)?\s*$", RegexOptions.IgnoreCase); return !m.Success ? null : Regex.IsMatch(m.Groups[1].Value, "^(cinebench.*|geekbench.*|corona.*benchmark.*|y-cruncher.*)$", RegexOptions.IgnoreCase) && Defs().Exists(delegate(ModeDef d) { return Same(d.Name, "Boost"); }) ? "Boost" : "Full"; }
  static double TopWatts() { double w = Watts("high"); return w > 0 ? w : 150; }      // only the length of a bar
  // Extra power for heavy work without a game (working.txt: CPU level, GPU level, and which program keeps each of them busy)
  static string WorkNow() { string[] p = Has("working.txt") ? ReadOr(F("working.txt"), "").Trim('\uFEFF', '\r', '\n').Split('\t') : new string[0]; if (p.Length != 4) return null; bool c = Same(p[0], "high"), g = Same(p[1], "high"); string cw = p[2] == "" ? "Your work" : p[2], gw = p[3] == "" ? "Your work" : p[3];
    return !c && !g ? null : (c && g ? (Same(cw, gw) ? cw + " keeps both the processor and the graphics at their power limit" : cw + " keeps the processor at its power limit and " + (p[3] == "" ? "something else" : gw) + " the graphics") + ", so both run on High." : c ? cw + " keeps the processor at its power limit, so it runs on High." : gw + " keeps the graphics at their power limit, so they run on High.") + " Back to Balanced once it has been quiet for 2 minutes."; }
  static string WorkTitle() { string s = ReadOr(F("working.txt"), "").Trim('\uFEFF'); return Regex.IsMatch(s, "^high\thigh", RegexOptions.IgnoreCase) ? "CPU and GPU on High" : Regex.IsMatch(s, "^high", RegexOptions.IgnoreCase) ? "CPU on High" : "GPU on High"; }
  static string TuneWord(string game, string mode) {
    if (Same(mode, "ignore")) return "Not a game"; if (NeverTuned(game)) return "Never tuned"; if (Same(mode, "Balanced") || Same(mode, "Silent")) return "Off in " + mode; if (IsLocked(game)) return "Locked"; Learned l = FindLearned(game); Count c = FindCount(game);
    return c.Min < FirstHour && (l != null || c.Min >= 1) ? "Waiting, " + Math.Floor(c.Min) + " of 60 min" : l == null ? "Not started" : l.Final ? "Settled" : l.Quiet > 0 ? "Learning, " + Math.Round(l.Quiet) + " of 45 min" : "Learning";
  }
  // no game running: set a mode right now (it lasts until a game closes or the charger is plugged or unplugged)
  static string Cap(string s) { return s == "" ? s : char.ToUpper(s[0]) + s.Substring(1).ToLower(); }
  static void ApplyNow(string name) {
    ModeDef d = Defs().Find(delegate(ModeDef x) { return Same(x.Name, name); }); string bh = F("bhelper.exe"); bool ac = OnAC; try { File.Delete(F("working.txt")); } catch { }
    Background(delegate {
      if (d == null) { Run(bh, "set fan max disable"); Run(bh, "set perf " + name.ToLower()); }
      else { Run(bh, "set perf custom"); Run(bh, "set cpu " + d.Cpu); Run(bh, "set gpu " + d.Gpu); Run(bh, "set fan max " + (d.Fans == "max" && ac ? "enable" : "disable")); }
      try { File.WriteAllText(F("picked-now"), d == null ? Cap(name.ToLower()) + "///" : "Custom/" + Cap(d.Cpu) + "/" + Cap(d.Gpu) + "/" + (d.Fans == "max" && ac ? "Enable" : "Disable")); } catch { }      // the watcher keeps this one when Synapse changes the mode
      WatchLog("set by hand, no game running: " + name); if (!Same(name, "Silent")) SetQuiet("off"); recheck = true;   // last, so the watcher sees the new mode and leaves it alone
    });
  }

  // ---------------- window ----------------
  static void ShowMain(string at) {
    if (at != null) page = at; if (main != null) { main.Close(); }
    if (look == null) look = (ResourceDictionary)XamlReader.Parse(LookXaml);
    Window w = new Window { Title = Title, Width = Math.Min(1200, SystemParameters.WorkArea.Width - 40), Height = Math.Min(820, SystemParameters.WorkArea.Height - 40), MinWidth = 900, MinHeight = 610, Background = B("#0E1110"), Foreground = B(Text1), FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 14, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true };
    w.Resources = look; main = w; w.Icon = IconImage();
    w.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(w).Handle; int on = 1, c = 0x0B0C0A; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref c, 4); };
    DockPanel d = new DockPanel(); nav = new StackPanel(); DockPanel side = new DockPanel { Width = 200, Background = B("#0A0C0B"), LastChildFill = true }; StackPanel foot = new StackPanel { Margin = new Thickness(24, 0, 24, 20) }; DockPanel.SetDock(foot, Dock.Bottom); side.Children.Add(foot); nav.Margin = new Thickness(12, 16, 12, 0); side.Children.Add(nav); DockPanel.SetDock(side, Dock.Left); d.Children.Add(side);
    Action side_ = null; TextBlock power = T("", 13, Text3); Button hold = Btn("", delegate { bool on = !Has("hold"); Flag("hold", on); WatchLog(on ? "HOLD ON" : "HOLD OFF"); side_(); Go(page); }); hold.HorizontalAlignment = HorizontalAlignment.Stretch; foot.Children.Add(power); Button quiet = Btn("", ShowQuiet); quiet.HorizontalAlignment = HorizontalAlignment.Stretch; quiet.Margin = new Thickness(0, 10, 0, 0); foot.Children.Add(quiet); hold.Margin = new Thickness(0, 8, 0, 0); foot.Children.Add(hold);
    body = new ContentControl { Focusable = false }; d.Children.Add(body); w.Content = d;
    side_ = delegate { bool on = Has("hold"); hold.Content = on ? "Resume changes" : "Pause changes"; hold.Background = on ? B(Amber) : Brushes.Transparent; hold.Foreground = B(on ? "#0A0C0B" : Text1); string qt = QuietText(); quiet.Content = qt == null ? "Quiet mode" : "Quiet is on"; quiet.ToolTip = qt == null ? null : "On " + qt; quiet.Background = qt == null ? Brushes.Transparent : B(Blue); quiet.Foreground = B(qt == null ? Text1 : "#0A0C0B"); Reads r = reads; power.Text = OnAC ? "Plugged in" : "On battery" + (r == null ? "" : ", " + r.Pct + "%"); };
    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; t.Tick += delegate { try { side_(); if (tick != null) tick(); } catch (Exception e) { Log(e); } }; t.Start();
    w.Closed += delegate { t.Stop(); if (main == w) { main = null; tick = null; readerId++; fanReader++; reads = null; } };
    w.StateChanged += delegate { if (w.WindowState == WindowState.Minimized) { readerId++; fanReader++; } else { StartReader(); if (page == "Fans") ReadFans(); } };
    StartReader(); Go(page); side_(); if (shot != null) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.ShowActivated = false; w.ShowInTaskbar = false; } w.Show(); if (shot == null) w.Activate();
  }
  static void Go(string at) {
    page = at; tick = null; fanReader++; nav.Children.Clear();
    string[] icons = { "M3,14 A7,7 0 1 1 17,14 M10,14 L13.5,9", "M3,4 h6 v5 h-6 z M11,4 h6 v5 h-6 z M3,11 h6 v5 h-6 z M11,11 h6 v5 h-6 z", "M3,16 v-4 h5 v-4 h5 v-4 h4", "M2,6 h13 v8 h-13 z M17.5,9 v2 M5,9 v2 M8,9 v2", "M3,16 v-7 M8,16 v-12 M13,16 v-5 M17,16 v-9", "M10,3 A7,7 0 1 1 9.99,3 M10,6 v4 l3,2", "M10,8.5 A1.5,1.5 0 1 1 9.99,8.5 M10,8.5 C7,6 8,2 11,3 C13,4 12,7 10,8.5 M11.5,10 C14,7 18,8 17,11 C16,13 13,12 11.5,10 M10,11.5 C13,14 12,18 9,17 C7,16 8,13 10,11.5 M8.5,10 C6,13 2,12 3,9 C4,7 7,8 8.5,10", "M2,4 h16 v12 h-16 z M5,7 h7", "M3,6 h8 M15,6 h2 M13,4 v4 M3,14 h2 M9,14 h8 M7,12 v4" };
    for (int i = 0; i < Pages.Length; i++) { string p = Pages[i]; bool on = p == at; StackPanel s = new StackPanel { Orientation = Orientation.Horizontal };
      s.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(icons[i]), Stroke = B(on ? Green : Text3), StrokeThickness = 1.6, Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center }); s.Children.Add(T(p, 14, on ? "#FFFFFF" : Text2, on));
      Button b = new Button { Content = s, Style = (Style)look["Nav"], Background = on ? B("#1F2522") : Brushes.Transparent }; System.Windows.Automation.AutomationProperties.SetName(b, p); b.Click += delegate { Go(p); }; nav.Children.Add(b); }
    FrameworkElement e; try { e = at == "Games" ? GamesPage() : at == "Autotune" ? TunePage() : at == "Battery" ? BatteryPage() : at == "History" ? HistoryPage() : at == "Active time" ? PlayPage() : at == "Fans" ? FansPage() : at == "Overlay" ? OverlayPage() : at == "Settings" ? SettingsPage() : NowPage(); } catch (Exception x) { Log(x); e = T("This page could not be shown: " + x.Message, 14, Text2); }
    e.Margin = new Thickness(32, 26, 32, 30); if (at == "Games") body.Content = e; else body.Content = new ScrollViewer { Content = e, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }; if (tick != null) try { tick(); } catch (Exception x) { Log(x); }
  }

  // ---------------- tray ----------------
  static System.Drawing.Icon trayIcon;
  static System.Drawing.Bitmap Steps(int size, bool paused) { System.Drawing.Bitmap b = new System.Drawing.Bitmap(size, size); using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(b)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; float k = size / 18f; using (System.Drawing.Pen p = new System.Drawing.Pen(paused ? System.Drawing.Color.FromArgb(255, 176, 32) : System.Drawing.Color.FromArgb(68, 214, 44), 3f * k)) g.DrawLines(p, new System.Drawing.PointF[] { new System.Drawing.PointF(1.5f * k, 15 * k), new System.Drawing.PointF(6 * k, 15 * k), new System.Drawing.PointF(6 * k, 10 * k), new System.Drawing.PointF(11 * k, 10 * k), new System.Drawing.PointF(11 * k, 4.5f * k), new System.Drawing.PointF(16.5f * k, 4.5f * k) }); } return b; }
  static ImageSource IconImage() { using (System.Drawing.Bitmap b = Steps(64, false)) { IntPtr h = b.GetHbitmap(System.Drawing.Color.FromArgb(0, 0, 0, 0)); try { return Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()); } finally { DeleteObject(h); } } }
  [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
  static void StartTray() {
    tray = new WF.NotifyIcon(); WF.ContextMenuStrip m = new WF.ContextMenuStrip(); bool? was = null;
    WF.ToolStripItem open_ = m.Items.Add("Open BladeTune", null, delegate { OpenApp(); }); open_.Font = new System.Drawing.Font(open_.Font, System.Drawing.FontStyle.Bold); WF.ToolStripItem game = m.Items.Add("Mode for this game...", null, delegate { Toggle(); }); m.Items.Add(new WF.ToolStripSeparator());
    WF.ToolStripMenuItem hold = new WF.ToolStripMenuItem("Pause changes", null, delegate { bool on = !Has("hold"); Flag("hold", on); WatchLog(on ? "HOLD ON" : "HOLD OFF"); }), bat = new WF.ToolStripMenuItem("Games keep their mode on battery", null, delegate { Flag("battery-games-off", !Has("battery-games-off")); }); WF.ToolStripMenuItem quiet = new WF.ToolStripMenuItem("Quiet mode...", null, delegate { ShowQuiet(); }); m.Items.Add(quiet); m.Items.Add(hold); m.Items.Add(bat); m.Items.Add(new WF.ToolStripSeparator());
    m.Items.Add("Close this icon (games still switch modes)", null, delegate { tray.Visible = false; Dispatcher.CurrentDispatcher.InvokeShutdown(); });
    m.Opening += delegate { string qt = QuietText(); quiet.Checked = qt != null; quiet.Text = qt == null ? "Quiet mode..." : "Quiet mode, " + qt + "..."; hold.Checked = Has("hold"); bat.Checked = !Has("battery-games-off"); game.Enabled = Current() != ""; }; tray.ContextMenuStrip = m; tray.MouseClick += delegate(object o, WF.MouseEventArgs e) { if (e.Button == WF.MouseButtons.Left) OpenApp(); };
    Action fresh = delegate { bool h = Has("hold"); if (was != h) { was = h; using (System.Drawing.Bitmap b = Steps(32, h)) trayIcon = System.Drawing.Icon.FromHandle(b.GetHicon()); tray.Icon = trayIcon; } string g = Current(), md = g == "" ? null : Modes(g)[0], s = "BladeTune" + (h ? " (paused)" : QuietText() != null ? " (quiet)" : "") + (g == "" ? "" : "\n" + g + ": " + (md ?? "no mode yet")); tray.Text = s.Length > 63 ? s.Substring(0, 63) : s; };
    fresh(); tray.Visible = true; DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) }; t.Tick += delegate { try { fresh(); } catch { } }; t.Start();
  }
  // "-open" from the Start menu reaches the copy that is already running through this signal
  static readonly string Here = Math.Abs(Dir.ToLowerInvariant().GetHashCode()).ToString(), OpenSignal = @"Local\BladeTuneOpen" + Here, MenuSignal = @"Local\BladeTuneMenu" + Here;   // one running copy per folder
  static partial void Testing(ref bool on);   // filled in only in the test build
  static void ListenForOpen() { Listen(OpenSignal, OpenApp); Listen(MenuSignal, Toggle); }                // MenuSignal: from "BladeTune Menu.exe", so a keyboard program can open the menu without sending the game a key
  static void Listen(string signal, Action act) { Dispatcher ui = Dispatcher.CurrentDispatcher; EventWaitHandle e = new EventWaitHandle(false, EventResetMode.AutoReset, signal); Thread t = new Thread(delegate() { while (true) { e.WaitOne(); ui.BeginInvoke(new Action(delegate { try { act(); } catch (Exception x) { Log(x); } })); } }); t.IsBackground = true; t.Start(); }

  const string LookXaml = @"<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Style x:Key='Focus'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Rectangle Stroke='White' StrokeThickness='2' RadiusX='7' RadiusY='7' Margin='-3'/></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Btn' TargetType='Button'><Setter Property='Foreground' Value='#EEF2F0'/><Setter Property='Background' Value='Transparent'/><Setter Property='BorderBrush' Value='#39423E'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='MinHeight' Value='38'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='6' Padding='16,0'><ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
      <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#8D9893'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.75'/></Trigger><Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Nav' TargetType='Button'><Setter Property='Height' Value='44'/><Setter Property='Margin' Value='0,0,0,4'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='b' Background='{TemplateBinding Background}' CornerRadius='6' Padding='12,0'><ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Left'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#1B201E'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Tile' TargetType='Button'><Setter Property='MinHeight' Value='84'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8' Padding='12,11'><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#8D9893'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.75'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Switch' TargetType='ToggleButton'><Setter Property='Width' Value='52'/><Setter Property='Height' Value='32'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToggleButton'><Grid Background='Transparent'><Border x:Name='t' Height='28' CornerRadius='14' Background='#1B201E' BorderBrush='#7E8984' BorderThickness='1'/><Ellipse x:Name='k' Width='20' Height='20' Fill='#C9D1CD' HorizontalAlignment='Left' Margin='4,0'/></Grid><ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='t' Property='Background' Value='#44D62C'/><Setter TargetName='t' Property='BorderBrush' Value='#44D62C'/><Setter TargetName='k' Property='HorizontalAlignment' Value='Right'/><Setter TargetName='k' Property='Fill' Value='#0A0C0B'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Box' TargetType='TextBox'><Setter Property='Foreground' Value='#EEF2F0'/><Setter Property='CaretBrush' Value='#EEF2F0'/><Setter Property='Height' Value='38'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'><Border x:Name='b' Background='#161A18' BorderBrush='#39423E' BorderThickness='1' CornerRadius='6' Padding='10,0'><ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/></Border><ControlTemplate.Triggers><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='White'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='ComboBoxItem'><Setter Property='Foreground' Value='#EEF2F0'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'><Border x:Name='b' Background='Transparent' Padding='10,7'><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='#2A3A30'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Combo' TargetType='ComboBox'><Setter Property='Foreground' Value='#EEF2F0'/><Setter Property='Height' Value='34'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'><Grid><ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'><ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border x:Name='b' Background='#161A18' BorderBrush='#39423E' BorderThickness='1' CornerRadius='6'><Path Data='M0,0 L4,4 L8,0' Stroke='#C9D1CD' StrokeThickness='1.5' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,11,0'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#8D9893'/></Trigger></ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template></ToggleButton><ContentPresenter IsHitTestVisible='False' Margin='10,0,26,0' VerticalAlignment='Center' Content='{TemplateBinding SelectionBoxItem}'/><Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' Placement='Bottom'><Border Background='#1B201E' BorderBrush='#39423E' BorderThickness='1' CornerRadius='6' MinWidth='{TemplateBinding ActualWidth}' MaxHeight='320' Margin='0,3,0,0' Padding='0,4'><ScrollViewer VerticalScrollBarVisibility='Auto'><ItemsPresenter/></ScrollViewer></Border></Popup></Grid></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Thumb' TargetType='Thumb'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'><Border Background='#4A544F' CornerRadius='4' Margin='2'/></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Bare' TargetType='RepeatButton'><Setter Property='Focusable' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter></Style>
  <Style TargetType='ScrollBar'><Setter Property='Width' Value='11'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Track x:Name='PART_Track' IsDirectionReversed='True'><Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource Bare}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton><Track.Thumb><Thumb Style='{StaticResource Thumb}'/></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource Bare}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton></Track></ControlTemplate></Setter.Value></Setter></Style>
  <Style x:Key='Slide' TargetType='Slider'><Setter Property='Height' Value='30'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'><Grid><Border Height='6' CornerRadius='3' Background='#2A312E'/><Track x:Name='PART_Track'><Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'><RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'><Border Height='6' CornerRadius='3' Background='#44D62C'/></Grid></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Ellipse Width='18' Height='18' Fill='#44D62C'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource Bare}' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton></Track></Grid></ControlTemplate></Setter.Value></Setter></Style>
</ResourceDictionary>";
}
