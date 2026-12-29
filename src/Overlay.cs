// Overlay.cs  -  part of BladeTune.exe: a slim strip on top of the game. Alt+B turns it on and off, also outside games.
//   FPS, CPU and GPU: how busy and how hot, graphics memory and normal memory. In a game the numbers are the recorder's (once a second), so it costs
//   next to nothing. Without a game it asks Windows and the NVIDIA driver itself, and keeps HWiNFO running for the CPU temperature (KeepSensors). On battery
//   it does neither, so the NVIDIA chip can sleep. It takes no clicks and no focus and is not in Alt+Tab. A game in exclusive full screen covers it.
//   Files: overlay-on = it is on (stays that way after a restart), overlay-screen.txt = the screen it was on, overlay.txt = how it looks (the Overlay page in the app writes it).
//   Tests: -overlay with -shot <png> draws one picture; -perf <recordings folder> takes the numbers from there.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Windows; using System.Windows.Controls; using System.Windows.Controls.Primitives; using System.Windows.Interop; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading;

static partial class GameMode {
  [StructLayout(LayoutKind.Sequential)] struct ORect { public int L, T, R, B; }
  [StructLayout(LayoutKind.Sequential)] struct OMonitor { public int Size; public ORect All, Work; public uint Flags; }
  [StructLayout(LayoutKind.Sequential)] struct OMemory { public uint Size, Load; public ulong Total, Free, P1, P2, V1, V2, X; }
  [StructLayout(LayoutKind.Sequential)] struct NvUse { public uint Gpu, Mem; }
  [StructLayout(LayoutKind.Sequential)] struct NvMem { public ulong Total, Free, Used; }
  [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
  [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref OMonitor i);
  [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out ORect r);
  [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint flags);
  [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref OMemory m);
  [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
  [DllImport("nvml.dll")] static extern int nvmlInit_v2();
  [DllImport("nvml.dll")] static extern int nvmlShutdown();
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr d);
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr d, int sensor, out uint t);
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr d, out NvUse u);
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr d, out uint mw);
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr d, int which, out uint mhz);
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out NvMem m);

  class Seen { public double Fps = double.NaN, Cpu = double.NaN, CpuT = double.NaN, Gpu = double.NaN, GpuT = double.NaN, Vram = double.NaN, VramAll = double.NaN, Ram = double.NaN, RamAll = double.NaN, Slow = double.NaN, CpuW = double.NaN, CpuMhz = double.NaN, GpuHot = double.NaN, GpuW = double.NaN, GpuMhz = double.NaN; public string App = ""; }
  static long cpuIdle, cpuAll; static double vramAll = double.NaN;
  static double CpuBusy() { long i, k, u; if (!GetSystemTimes(out i, out k, out u)) return double.NaN; long all = k + u, d = all - cpuAll, di = i - cpuIdle; bool first = cpuAll == 0; cpuAll = all; cpuIdle = i; return first || d <= 0 ? double.NaN : 100.0 * (d - di) / d; }
  static void AskNvidia(Seen s, bool all) {      // all = the readings too, else only how much graphics memory there is
    try { if (nvmlInit_v2() != 0) return; try { IntPtr d; if (nvmlDeviceGetHandleByIndex_v2(0, out d) != 0) return; NvMem m; if (nvmlDeviceGetMemoryInfo(d, out m) == 0) { vramAll = m.Total / 1073741824.0; if (all) s.Vram = m.Used / 1073741824.0; }
      if (all) { uint t; if (nvmlDeviceGetTemperature(d, 0, out t) == 0) s.GpuT = t; NvUse u; if (nvmlDeviceGetUtilizationRates(d, out u) == 0) s.Gpu = u.Gpu; uint x; if (nvmlDeviceGetPowerUsage(d, out x) == 0) s.GpuW = x / 1000.0; if (nvmlDeviceGetClockInfo(d, 0, out x) == 0) s.GpuMhz = x; } } finally { nvmlShutdown(); } } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
  }
  static Seen Look() {
    Seen s = new Seen(); OMemory m = new OMemory(); m.Size = (uint)Marshal.SizeOf(typeof(OMemory)); if (GlobalMemoryStatusEx(ref m)) { s.RamAll = m.Total / 1073741824.0; s.Ram = (m.Total - m.Free) / 1073741824.0; }
    double busy = CpuBusy(); Dictionary<string, string> r = null; try { r = Latest(); } catch { }
    if (r != null) { Func<string, double> v = delegate(string k) { string x; return r.TryGetValue(k, out x) ? Num(x) : double.NaN; };
      s.Fps = v("fps"); s.Cpu = v("cpu_util_pct"); s.CpuT = v("cpu_pkg_temp_c"); s.Gpu = v("gpu_util_pct"); s.GpuT = v("gpu_temp_c"); s.Vram = v("gpu_vram_mib") / 1024; s.Slow = v("frametime_max_ms"); s.CpuW = v("cpu_pkg_w"); s.CpuMhz = v("cpu_avg_mhz"); s.GpuHot = v("gpu_hotspot_c"); s.GpuW = v("gpu_power_w"); s.GpuMhz = v("gpu_clock_mhz"); r.TryGetValue("fps_app", out s.App); if (s.App == null) s.App = ""; if (double.IsNaN(vramAll)) AskNvidia(s, false); }
    else { s.Cpu = busy; HwRead(s); if (OnAC) AskNvidia(s, true); }
    if (r != null) recorded = DateTime.UtcNow;
    if (double.IsNaN(s.Cpu)) s.Cpu = busy; s.VramAll = vramAll; return s;
  }

  // The CPU temperature outside games. Only HWiNFO can read it, and that needs admin, so the recorder's two scheduled tasks start and stop it. In a game the
  // recorder does that itself and this stays out of its way: nothing is started or stopped while a game is on, nor in the 15 s after it.
  static void HwRead(Seen s) {      // from HWiNFO's shared memory
    try { using (System.IO.MemoryMappedFiles.MemoryMappedFile f = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting("Global\\HWiNFO_SENS_SM2", System.IO.MemoryMappedFiles.MemoryMappedFileRights.Read)) using (System.IO.MemoryMappedFiles.MemoryMappedViewAccessor m = f.CreateViewAccessor(0, 0, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read)) {
      if (m.ReadUInt32(0) != 0x53695748) return;      // "HWiS"
      if (Math.Abs((DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds - m.ReadInt64(12)) > 15) return;      // it stopped measuring
      uint from = m.ReadUInt32(32), size = m.ReadUInt32(36), count = m.ReadUInt32(40); byte[] b = new byte[40];
      for (uint i = 0; i < count; i++) { long o = from + (long)i * size; uint kind = m.ReadUInt32(o); if (kind != 1 && kind != 5) continue; m.ReadArray(o + 12, b, 0, b.Length); int z = Array.IndexOf(b, (byte)0); string name = System.Text.Encoding.ASCII.GetString(b, 0, z < 0 ? b.Length : z); double x = m.ReadDouble(o + 284); if (!(x > 0 && x < 500)) continue;
        if (kind == 1 && name == "CPU Package") { if (double.IsNaN(s.CpuT)) s.CpuT = x; } else if (kind == 5 && name == "CPU Package Power") { if (double.IsNaN(s.CpuW)) s.CpuW = x; } else if (kind == 1 && name.StartsWith("GPU Hot") && double.IsNaN(s.GpuHot)) s.GpuHot = x; } } }
    catch (FileNotFoundException) { } catch (UnauthorizedAccessException) { } catch (IOException) { } catch (ArgumentException) { }
  }
  const string SensorTasks = "\\BladeTune\\", SensorsOurs = "overlay-sensors";      // the file: they were started for the overlay, so it may stop them
  static DateTime recorded, gameSeen, sensorsNext, sensorsFresh, sensorsGood; static int sensorTries;
  static void SensorTask(string name) {
    if (!Same(perfDir, perfReal)) { File.AppendAllText(F("sensor-tasks.txt"), DateTime.Now.ToString("HH:mm:ss ") + name + "\r\n"); return; }      // a test with its own recordings folder
    System.Diagnostics.ProcessStartInfo i = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/Run /TN \"" + SensorTasks + name + "\"") { UseShellExecute = false, CreateNoWindow = true }; using (System.Diagnostics.Process.Start(i)) { }
  }
  static void KeepSensors(bool wanted, double temp) {
    DateTime now = DateTime.UtcNow; bool ours = Has(SensorsOurs); if (File.Exists(F("active.txt")) || (now - recorded).TotalSeconds < 5) { gameSeen = now; sensorTries = 0; return; }
    if ((now - gameSeen).TotalSeconds < 15) return;
    if (!wanted || !OnAC) { if (ours) { SensorTask("Stop Sensors"); Flag(SensorsOurs, false); sensorsNext = now.AddSeconds(15); } return; }
    if (!double.IsNaN(temp)) { sensorsGood = now; sensorTries = 0; if (ours && (now - sensorsFresh).TotalHours >= 2) { sensorsFresh = now; SensorTask("Restart PresentMon"); } return; }      // PresentMon starts along with it and writes a file: this empties it
    if (now < sensorsNext || sensorTries >= 5 || (now - sensorsGood).TotalSeconds < 15) return;      // the free HWiNFO also stops sharing after 12 hours
    if (!ours && System.Diagnostics.Process.GetProcessesByName("HWiNFO64").Length > 0) return;      // opened by hand: leave it alone
    sensorTries++; sensorsNext = now.AddSeconds(60); sensorsFresh = now; Flag(SensorsOurs, true); SensorTask("Start Sensors");
  }

  static bool stripKey; static Window strip; static DispatcherTimer stripTick; static IntPtr stripOn = IntPtr.Zero;
  static string Num0(double d, string unit) { return double.IsNaN(d) ? "\u2013" : Whole(d) + unit; }
  static string Whole(double d) { return double.IsNaN(d) ? "\u2013" : Math.Round(d).ToString(CultureInfo.InvariantCulture); }
  static string Gb(double used, double all) { return double.IsNaN(used) ? "\u2013" : used.ToString("0.0", CultureInfo.InvariantCulture) + (double.IsNaN(all) ? "" : " / " + Math.Round(all).ToString(CultureInfo.InvariantCulture)); }
  // ---- what it shows and how it looks: overlay.txt, one "name = value" per line. A missing or odd value = the standard one. ----
  class Bit { public string Key, Group, About, Sample; public Func<Seen, string> Text; }
  static Bit BitOf(string key, string group, string about, string sample, Func<Seen, string> text) { return new Bit { Key = key, Group = group, About = about, Sample = sample, Text = text }; }
  static string Ghz(double mhz) { return double.IsNaN(mhz) ? "\u2013" : (mhz / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " GHz"; }
  static string Ms(double ms) { return double.IsNaN(ms) || double.IsInfinity(ms) ? "\u2013" : ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms"; }
  static readonly Bit[] Bits = {
    BitOf("fps", "FPS", "Frames per second", "144", delegate(Seen s) { return Whole(s.Fps); }), BitOf("frame", "FPS", "Frame time", "16.7 ms", delegate(Seen s) { return Ms(1000 / s.Fps); }), BitOf("slow", "FPS", "Slowest frame", "16.7 ms", delegate(Seen s) { return Ms(s.Slow); }),
    BitOf("cpu", "CPU", "Load", "100%", delegate(Seen s) { return Num0(s.Cpu, "%"); }), BitOf("cput", "CPU", "Temperature", "100\u00B0", delegate(Seen s) { return Num0(s.CpuT, "\u00B0"); }), BitOf("cpuw", "CPU", "Power", "144 W", delegate(Seen s) { return Num0(s.CpuW, " W"); }), BitOf("cpumhz", "CPU", "Clock", "4.4 GHz", delegate(Seen s) { return Ghz(s.CpuMhz); }),
    BitOf("gpu", "GPU", "Load", "100%", delegate(Seen s) { return Num0(s.Gpu, "%"); }), BitOf("gput", "GPU", "Temperature", "100\u00B0", delegate(Seen s) { return Num0(s.GpuT, "\u00B0"); }), BitOf("gpuhot", "GPU", "Hot spot", "100\u00B0", delegate(Seen s) { return Num0(s.GpuHot, "\u00B0"); }), BitOf("gpuw", "GPU", "Power", "144 W", delegate(Seen s) { return Num0(s.GpuW, " W"); }), BitOf("gpumhz", "GPU", "Clock", "2.4 GHz", delegate(Seen s) { return Ghz(s.GpuMhz); }),
    BitOf("vram", "VRAM", "Graphics memory", "14.4 / 16", delegate(Seen s) { return Gb(s.Vram, s.VramAll); }), BitOf("ram", "RAM", "Memory", "24.4 / 32 GB", delegate(Seen s) { return double.IsNaN(s.Ram) ? "\u2013" : Gb(s.Ram, s.RamAll) + " GB"; }),
    BitOf("battery", "Battery", "Charge", "100%", delegate(Seen s) { return Math.Round(System.Windows.Forms.SystemInformation.PowerStatus.BatteryLifePercent * 100) + "%"; }), BitOf("time", "Time", "Time of day", "12:44 PM", delegate(Seen s) { return DateTime.Now.ToString("h:mm tt", CultureInfo.InvariantCulture); }) };
  static readonly string[] Groups = { "FPS", "CPU", "GPU", "VRAM", "RAM", "Battery", "Time" }, Corners = { "Top left", "Top center", "Top right", "Bottom left", "Bottom center", "Bottom right" };
  static readonly string[] Inks = { "White", "#EEF2F0", "Green", Green, "Yellow", "#FFD84D", "Orange", "#FF8A5C", "Red", "#FF5A52", "Blue", "#6FB7F4", "Purple", "#B9A2FF", "Pink", "#FF8AC8" };
  static string Ink(string name) { int i = Array.IndexOf(Inks, name); return i < 0 ? Text1 : Inks[i + 1]; }
  class Dress {
    public List<string> Order = new List<string>(Groups), Show = new List<string> { "fps", "cpu", "cput", "gpu", "gput", "vram", "ram" };
    public int PerRow = 0, Size = 100, Back = 65, Gap = 10, FpsMid = 60, FpsBad = 40, CpuMid = 85, CpuBad = 95, GpuMid = 78, GpuBad = 85; public string Corner = "Top right", Good = "Green", Plain = "White", Mid = "Yellow", Bad = "Orange"; public bool Names = true, Lines = true;
    static string One(string v, string[] of, string other) { foreach (string s in of) if (Same(s, v)) return s; return other; }
    static List<string> Some(string v, IEnumerable<string> of) { List<string> r = new List<string>(); foreach (string p in v.Split(',')) foreach (string s in of) if (Same(s, p.Trim()) && !r.Contains(s)) r.Add(s); return r; }
    public static Dress Load() {
      Dress d = new Dress(); d.Corner = One(ReadOr(F("overlay-corner.txt"), ""), Corners, d.Corner); List<string> inks = new List<string>(), keys = new List<string>(); for (int i = 0; i < Inks.Length; i += 2) inks.Add(Inks[i]); foreach (Bit b in Bits) keys.Add(b.Key); string[] ink = inks.ToArray();
      foreach (string line in ReadOr(F("overlay.txt"), "").Split('\n')) { int e = line.IndexOf('='); if (e < 1 || line.StartsWith("#")) continue; string k = line.Substring(0, e).Trim().ToLowerInvariant(), v = line.Substring(e + 1).Trim(); int n; bool num = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n); Func<int, int, int, int> within = delegate(int lo, int hi, int other) { return num && n >= lo && n <= hi ? n : other; };
        switch (k) { case "show": { List<string> l = Some(v, keys); if (l.Count > 0) d.Show = l; break; } case "order": { List<string> l = Some(v, Groups); foreach (string g in Groups) if (!l.Contains(g)) l.Add(g); d.Order = l; break; }
          case "per row": d.PerRow = within(0, 7, 0); break; case "size": d.Size = within(60, 250, d.Size); break; case "background": d.Back = within(0, 100, d.Back); break; case "distance": d.Gap = within(0, 200, d.Gap); break; case "place": d.Corner = One(v, Corners, d.Corner); break; case "names": d.Names = !Same(v, "no"); break; case "lines": d.Lines = !Same(v, "no"); break;
          case "fps middle": d.FpsMid = within(0, 999, d.FpsMid); break; case "fps bad": d.FpsBad = within(0, 999, d.FpsBad); break; case "cpu middle": d.CpuMid = within(0, 999, d.CpuMid); break; case "cpu bad": d.CpuBad = within(0, 999, d.CpuBad); break; case "gpu middle": d.GpuMid = within(0, 999, d.GpuMid); break; case "gpu bad": d.GpuBad = within(0, 999, d.GpuBad); break;
          case "good colour": d.Good = One(v, ink, d.Good); break; case "plain colour": d.Plain = One(v, ink, d.Plain); break; case "middle colour": d.Mid = One(v, ink, d.Mid); break; case "bad colour": d.Bad = One(v, ink, d.Bad); break; } }
      return d;
    }
    public void Save() {
      File.WriteAllText(F("overlay.txt"), string.Join("\r\n", new string[] { "# How the overlay looks. Easier to change on the Overlay page in BladeTune.", "show = " + string.Join(", ", Show.ToArray()), "order = " + string.Join(", ", Order.ToArray()), "per row = " + PerRow, "size = " + Size, "background = " + Back, "distance = " + Gap, "place = " + Corner, "names = " + (Names ? "yes" : "no"), "lines = " + (Lines ? "yes" : "no"),
        "fps middle = " + FpsMid, "fps bad = " + FpsBad, "cpu middle = " + CpuMid, "cpu bad = " + CpuBad, "gpu middle = " + GpuMid, "gpu bad = " + GpuBad, "good colour = " + Good, "plain colour = " + Plain, "middle colour = " + Mid, "bad colour = " + Bad, "" }));
    }
    public string Colour(string key, Seen s) {
      Func<double, int, int, string> heat = delegate(double t, int mid, int bad) { return Ink(t >= bad ? Bad : t >= mid ? Mid : Plain); };
      switch (key) { case "fps": return Ink(double.IsNaN(s.Fps) ? Plain : s.Fps < FpsBad ? Bad : s.Fps < FpsMid ? Mid : Good); case "cput": return heat(s.CpuT, CpuMid, CpuBad); case "gput": return heat(s.GpuT, GpuMid, GpuBad); case "vram": return Ink(s.Vram >= s.VramAll * 0.95 ? Bad : Plain); case "ram": return Ink(s.Ram >= s.RamAll * 0.95 ? Bad : Plain); } return Ink(Plain);
    }
  }
  static FormattedText Measured(TextBlock t, string s) { return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.White); }
  // moves a text so the middle of its capitals and digits is the middle of its row: the two fonts sit at different heights in their lines. Windows
  // puts the foot of a text on a whole pixel, so the whole pixel is picked here, for this screen's scaling.
  static void Middle(TextBlock t, FrameworkElement row) {
    PresentationSource on = PresentationSource.FromVisual(row); double k = on == null ? 1 : on.CompositionTarget.TransformToDevice.M22; t.RenderTransform = Transform.Identity;
    FormattedText f = Measured(t, "H0"); double tall = Math.Round((f.Baseline - f.BuildGeometry(new Point(0, 0)).Bounds.Top) * k);
    double foot = t.TranslatePoint(new Point(0, f.Baseline), row).Y * k, want = Math.Round((row.ActualHeight * k + tall) / 2 - 0.01); t.RenderTransform = new TranslateTransform(0, (want - foot) / k);
  }
  // the strip itself: the groups in a grid, each with its name on the left and its numbers on the right. "settle" lines the texts up, once it has its size.
  static Border StripCard(Dress o, out Action<Seen> show, out Action settle) {
    double k = o.Size / 100.0; Grid g = new Grid(); List<KeyValuePair<Bit, TextBlock>> cells = new List<KeyValuePair<Bit, TextBlock>>(); List<KeyValuePair<TextBlock, FrameworkElement>> texts = new List<KeyValuePair<TextBlock, FrameworkElement>>();
    List<string> groups = o.Order.FindAll(delegate(string n) { return Array.Exists(Bits, delegate(Bit b) { return b.Group == n && o.Show.Contains(b.Key); }); }); int per = o.PerRow <= 0 ? groups.Count : Math.Min(o.PerRow, groups.Count);
    for (int c = 0; c < per * 2 - 1; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); for (int i = 0; i < groups.Count; i += per) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
    for (int i = 0; i < groups.Count; i++) { int col = i % per, row = i / per; DockPanel p = new DockPanel { LastChildFill = false, Margin = new Thickness(0, row > 0 ? 4 * k : 0, 0, 0) }; Grid.SetColumn(p, col * 2); Grid.SetRow(p, row); g.Children.Add(p);
      if (col > 0) { Border line = new Border { Width = 1, Height = 13 * k, Background = o.Lines ? B("#59FFFFFF") : Brushes.Transparent, Margin = new Thickness(10 * k, row > 0 ? 4 * k : 0, 10 * k, 0), VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(line, col * 2 - 1); Grid.SetRow(line, row); g.Children.Add(line); }
      if (o.Names) { TextBlock n = T(groups[i], 12.5 * k, Text2, true); n.TextWrapping = TextWrapping.NoWrap; n.VerticalAlignment = VerticalAlignment.Center; n.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); DockPanel.SetDock(n, Dock.Left); p.Children.Add(n); texts.Add(new KeyValuePair<TextBlock, FrameworkElement>(n, p)); }
      List<Bit> bits = new List<Bit>(Array.FindAll(Bits, delegate(Bit b) { return b.Group == groups[i] && o.Show.Contains(b.Key); })); for (int j = bits.Count - 1; j >= 0; j--) {      // from the right; a fixed width each, so nothing jumps when a number changes
        TextBlock t = Digits("\u2013", 14.5 * k); t.TextWrapping = TextWrapping.NoWrap; t.TextAlignment = TextAlignment.Right; t.MinWidth = Math.Ceiling(Measured(t, bits[j].Sample).WidthIncludingTrailingWhitespace) + 1; t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(j > 0 || o.Names ? 7 * k : 0, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); p.Children.Add(t); cells.Add(new KeyValuePair<Bit, TextBlock>(bits[j], t)); texts.Add(new KeyValuePair<TextBlock, FrameworkElement>(t, p)); } }
    if (o.Back < 60) g.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 4 * k, Color = Colors.Black, Opacity = 0.95 };      // keeps the numbers readable on a bright game
    Border card = new Border { Child = g, Background = B("#" + ((int)Math.Round(o.Back * 2.55)).ToString("X2") + "0B0E0D"), CornerRadius = new CornerRadius(6 * k), Padding = new Thickness(11 * k, 6 * k, 11 * k, 6 * k), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, UseLayoutRounding = true };
    show = delegate(Seen s) { foreach (KeyValuePair<Bit, TextBlock> c in cells) { string text = c.Key.Text(s); if (c.Value.Text != text) c.Value.Text = text; Brush b = B(o.Colour(c.Key.Key, s)); if (c.Value.Foreground.ToString() != b.ToString()) c.Value.Foreground = b; } };
    settle = delegate { foreach (KeyValuePair<TextBlock, FrameworkElement> t in texts) Middle(t.Key, t.Value); };
    return card;
  }
  static Dress dress; static Action<Seen> stripShow; static Seen stripLast;
  static Window StripWindow() {
    Window w = new Window { Title = "BladeTune overlay", SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = -9000 };
    w.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(w).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000); };      // clicks go through, not in Alt+Tab, never gets the focus
    return w;
  }
  static void FillStrip(Window w) { Action settle; w.Content = StripCard(dress, out stripShow, out settle); if (stripLast != null) stripShow(stripLast); if (w.IsLoaded) { w.UpdateLayout(); settle(); } else w.Loaded += delegate { settle(); }; }
  static void NewDress() { dress.Save(); if (strip != null) { FillStrip(strip); if (stripLast != null) PlaceStrip(stripLast); } }      // same window, new inside

  // On the screen of the game, or of the window you were in when you turned it on. The window is only touched when it has to be somewhere else: an
  // overlay that shows, hides or raises itself just after you leave a game breaks Alt+Tab (NVIDIA's did). So a new screen counts only after
  // the game was in front at three looks in a row, and nothing here ever changes which window is on top.
  static int stripSame; static IntPtr stripNext;
  // Which screen it was on (overlay-screen.txt), so it comes back there after a restart. The screen's own id: two of the same model differ, and it survives a
  // restart or a dock. stripBack = still has to go back there; a screen that is missing (or wakes up late) is waited for, and its id is kept.
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct OMonitorX { public int Size; public ORect All, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct ODisplay { public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key; }
  delegate bool OnScreen(IntPtr m, IntPtr dc, IntPtr r, IntPtr p);
  [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfoX(IntPtr m, ref OMonitorX i);
  [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, OnScreen f, IntPtr p);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string device, uint i, ref ODisplay d, uint flags);
  static bool stripBack; static IntPtr stripKept; static string stripHome = "";
  static string ScreenId(IntPtr m) { OMonitorX i = new OMonitorX(); i.Size = Marshal.SizeOf(typeof(OMonitorX)); if (!GetMonitorInfoX(m, ref i)) return ""; ODisplay d = new ODisplay(); d.Size = Marshal.SizeOf(typeof(ODisplay)); return EnumDisplayDevicesW(i.Name, 0, ref d, 1) ? d.Id ?? "" : ""; }
  static List<IntPtr> Screens() { List<IntPtr> all = new List<IntPtr>(); EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr a, IntPtr b, IntPtr c) { all.Add(m); return true; }, IntPtr.Zero); return all; }
  static void KeepScreen() { if (stripBack || stripOn == stripKept) return; stripKept = stripOn; string id = ScreenId(stripOn); if (id == "" || Same(id, stripHome)) return; stripHome = id; try { File.WriteAllText(F("overlay-screen.txt"), id); } catch (Exception e) { Log(e); } }
  static void PlaceStrip(Seen s) {
    IntPtr h = new WindowInteropHelper(strip).Handle; if (h == IntPtr.Zero) return; IntPtr front = GetForegroundWindow();
    if (stripBack) foreach (IntPtr k in Screens()) if (Same(ScreenId(k), stripHome)) { stripOn = k; stripBack = false; break; }
    if (stripOn == IntPtr.Zero) stripOn = MonitorFromWindow(front, 1);
    else if (s.App != "" && front != IntPtr.Zero && Same(FrontProgram(front), Path.GetFileNameWithoutExtension(s.App))) { IntPtr m1 = MonitorFromWindow(front, 1); stripSame = m1 == stripNext ? stripSame + 1 : 1; stripNext = m1; if (stripSame >= 3) { stripOn = m1; stripBack = false; } } else stripSame = 0;
    OMonitor m = new OMonitor(); m.Size = Marshal.SizeOf(typeof(OMonitor)); if (!GetMonitorInfoW(stripOn, ref m)) { stripOn = stripKept = IntPtr.Zero; stripBack = stripHome != ""; return; }      // that screen is gone: next time, and back when it returns
    KeepScreen();
    ORect r; if (!GetWindowRect(h, out r)) return; string c = dress.Corner; int gap = dress.Gap, x = c.EndsWith("left") ? m.All.L + gap : c.EndsWith("center") ? (m.All.L + m.All.R - (r.R - r.L)) / 2 : m.All.R - (r.R - r.L) - gap, y = c.StartsWith("Top") ? m.All.T + gap : m.Work.B - (r.B - r.T) - gap;
    if (x != r.L || y != r.T) SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x1 | 0x4 | 0x10 | 0x200);      // same size, same order, no focus
  }
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  static string FrontProgram(IntPtr h) { uint id; GetWindowThreadProcessId(h, out id); try { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById((int)id)) return p.ProcessName; } catch { return ""; } }
  static void ShowStrip(bool on) { ShowStrip(on, false); }
  static void ShowStrip(bool on, bool restart) {      // restart: it was already on, so back to the screen it was on
    if (!on) { if (stripTick != null) stripTick.Stop(); if (strip != null) strip.Close(); strip = null; stripTick = null; try { KeepSensors(false, double.NaN); } catch (Exception e) { Log(e); } return; }
    if (strip != null) return; stripOn = stripKept = IntPtr.Zero; stripHome = ReadOr(F("overlay-screen.txt"), "").Trim(); stripBack = restart && stripHome != ""; CpuBusy(); sensorTries = 0; dress = Dress.Load(); stripLast = null; strip = StripWindow(); FillStrip(strip); Action step = delegate { Seen s = stripLast = Look(); stripShow(s); PlaceStrip(s); KeepSensors(true, s.CpuT); };
    strip.Show(); strip.UpdateLayout(); step(); stripTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; stripTick.Tick += delegate { try { step(); } catch (Exception e) { Log(e); } }; stripTick.Start();
  }
  static void ToggleStrip() { bool on = strip == null; ShowStrip(on); Flag("overlay-on", on); }
  static int StripPicture() {      // -overlay -shot <png>
    dress = Dress.Load(); Window w = StripWindow(); CpuBusy(); System.Threading.Thread.Sleep(300); stripLast = Look(); FillStrip(w);
    w.Loaded += delegate { w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { RenderTargetBitmap r = new RenderTargetBitmap((int)(w.ActualWidth * 2), (int)(w.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); r.Render((Visual)w.Content); PngBitmapEncoder p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (FileStream f = File.Create(shot)) p.Save(f); w.Close(); })); };
    w.ShowDialog(); return 0;
  }

  // ---------------- the Overlay page ----------------
  static readonly Seen Example = new Seen { Fps = 82, Slow = 16.9, Cpu = 38, CpuT = 88, CpuW = 57, CpuMhz = 4600, Gpu = 71, GpuT = 64, GpuHot = 73, GpuW = 121, GpuMhz = 2100, Vram = 6.4, VramAll = 16, Ram = 17.9, RamAll = 32 };
  static FrameworkElement OverlayPage() {
    dress = Dress.Load(); Border scene = new Border { CornerRadius = new CornerRadius(8), MinHeight = 120, Padding = new Thickness(16, 20, 16, 20), Background = new LinearGradientBrush(new GradientStopCollection { new GradientStop(Color.FromRgb(0xA9, 0xC4, 0xD6), 0), new GradientStop(Color.FromRgb(0x5E, 0x77, 0x6B), 0.55), new GradientStop(Color.FromRgb(0x2B, 0x33, 0x2C), 1) }, 20) };
    Action draw = delegate { Action<Seen> show; Action settle; Border c = StripCard(dress, out show, out settle); show(stripLast != null && strip != null && !double.IsNaN(stripLast.Fps) ? stripLast : Example); Viewbox v = new Viewbox { Child = c, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform }; scene.Child = v; scene.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { if (PresentationSource.FromVisual(c) != null) settle(); })); };
    Action changed = delegate { NewDress(); draw(); }; draw();
    Func<string, FrameworkElement, UIElement> line = delegate(string name, FrameworkElement e) { TextBlock t = T(name, 14, Text1); t.VerticalAlignment = VerticalAlignment.Center; System.Windows.Automation.AutomationProperties.SetName(e, name); return Split(t, e); };
    Func<string, int, int, int, string, Action<int>, UIElement> slide = delegate(string name, int from, int to, int now, string unit, Action<int> set) { TextBlock n = Digits(now + unit, 14); n.Width = 52; n.TextAlignment = TextAlignment.Right; n.VerticalAlignment = VerticalAlignment.Center; Slider l = new Slider { Style = (Style)look["Slide"], Minimum = from, Maximum = to, Value = now, SmallChange = 5, LargeChange = 10, TickFrequency = 5, IsSnapToTickEnabled = true, Width = 170 }; System.Windows.Automation.AutomationProperties.SetName(l, name);
      l.ValueChanged += delegate { int v = (int)Math.Round(l.Value); n.Text = v + unit; try { set(v); changed(); } catch (Exception e) { Log(e); } }; StackPanel p = new StackPanel { Orientation = Orientation.Horizontal }; p.Children.Add(l); p.Children.Add(n); TextBlock t = T(name, 14, Text1); t.VerticalAlignment = VerticalAlignment.Center; return Split(t, p); };

    StackPanel what = Stack(4, T("What to show", 15.5, Text1, true)); foreach (string g0 in dress.Order) { string g = g0; WrapPanel chips = new WrapPanel();
      foreach (Bit b0 in Bits) { if (b0.Group != g) continue; Bit b = b0; Button c = null; Action paint = delegate { bool on = dress.Show.Contains(b.Key); c.Background = on ? B("#1F4A19") : Brushes.Transparent; c.BorderBrush = B(on ? Green : Edge); c.Foreground = B(on ? "#FFFFFF" : Text3); System.Windows.Automation.AutomationProperties.SetName(c, g + " " + b.About + (on ? ", shown" : ", hidden")); };
        c = Btn(b.About, delegate { if (dress.Show.Contains(b.Key)) { if (dress.Show.Count == 1) return; dress.Show.Remove(b.Key); } else dress.Show.Add(b.Key); paint(); changed(); }); c.MinHeight = 32; c.Margin = new Thickness(0, 0, 6, 6); paint(); chips.Children.Add(c); }
      TextBlock name = T(g, 14, Text1, true); name.Width = 62; name.Margin = new Thickness(0, 7, 0, 0); name.VerticalAlignment = VerticalAlignment.Top; DockPanel row = new DockPanel(); Button up = Btn("Up", delegate { int i = dress.Order.IndexOf(g); if (i < 1) return; dress.Order.RemoveAt(i); dress.Order.Insert(i - 1, g); changed(); Go("Overlay"); }); up.MinHeight = 32; up.VerticalAlignment = VerticalAlignment.Top; up.IsEnabled = dress.Order.IndexOf(g) > 0; System.Windows.Automation.AutomationProperties.SetName(up, "Move " + g + " up"); DockPanel.SetDock(name, Dock.Left); DockPanel.SetDock(up, Dock.Right); row.Children.Add(name); row.Children.Add(up); row.Children.Add(chips); Put(what, 8, row); }

    string[] rows = { "All in one row", "1 per row", "2 per row", "3 per row", "4 per row", "5 per row", "6 per row" }; ComboBox per = Pick(rows, rows[Math.Min(dress.PerRow, 6)], delegate(string x) { dress.PerRow = Array.IndexOf(rows, x); changed(); }), place = Pick(Corners, dress.Corner, delegate(string x) { dress.Corner = x; changed(); }); per.Width = place.Width = 160;
    StackPanel lay = Stack(12, T("Size and place", 15.5, Text1, true), slide("Size", 60, 250, dress.Size, "%", delegate(int v) { dress.Size = v; }), slide("Background", 0, 100, dress.Back, "%", delegate(int v) { dress.Back = v; }), line("Groups", per), line("Place", place), slide("Distance from the edge", 0, 200, dress.Gap, "", delegate(int v) { dress.Gap = v; }),
      Switch("Names", "FPS, CPU, GPU and so on in front of the numbers", delegate { return dress.Names; }, delegate(bool on) { dress.Names = on; changed(); }), Switch("Lines", "Thin lines between the groups", delegate { return dress.Lines; }, delegate(bool on) { dress.Lines = on; changed(); }));

    List<string> inks = new List<string>(); for (int i = 0; i < Inks.Length; i += 2) inks.Add(Inks[i]); TextBlock note = T("", 13, Amber); double[] parts = { 34, 33, 33 };
    Func<string, string, Action<string>, FrameworkElement> ink = delegate(string name, string now, Action<string> set) { Border dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = B(Ink(now)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; ComboBox c = Pick(inks, now, delegate(string x) { set(x); dot.Background = B(Ink(x)); changed(); }); System.Windows.Automation.AutomationProperties.SetName(c, name); DockPanel p = new DockPanel(); DockPanel.SetDock(dot, Dock.Left); p.Children.Add(dot); p.Children.Add(c); return p; };
    Func<string, int, Func<int, bool>, Action<int>, FrameworkElement> box = delegate(string name, int now, Func<int, bool> fits, Action<int> set) { TextBox t = new TextBox { Style = (Style)look["Box"], Text = now.ToString(CultureInfo.InvariantCulture), MaxLength = 3, Height = 34 }; System.Windows.Automation.AutomationProperties.SetName(t, name); t.TextChanged += delegate { int v; bool ok = int.TryParse(t.Text, NumberStyles.None, CultureInfo.InvariantCulture, out v) && fits(v); note.Text = ok ? "" : name + ": not saved. FPS has to go down from middle to bad, temperatures up."; if (!ok) return; set(v); try { changed(); } catch (Exception e) { Log(e); } }; return t; };
    Func<string, TextBlock> cell = delegate(string x) { TextBlock t = T(x, 14, Text1); t.VerticalAlignment = VerticalAlignment.Center; return t; }; Func<string, TextBlock> small = delegate(string x) { return T(x, 13, Text3); };
    StackPanel col = Stack(8, T("Colors", 15.5, Text1, true), Columns(10, parts, small(""), small("Good FPS"), small("Other numbers")), Columns(10, parts, cell("Normal"), ink("Color of good FPS", dress.Good, delegate(string x) { dress.Good = x; }), ink("Color of the other numbers", dress.Plain, delegate(string x) { dress.Plain = x; })));
    Put(col, 16, Columns(10, parts, small(""), small("Middle"), small("Bad"))); Put(col, 8, Columns(10, parts, cell("Color"), ink("Middle color", dress.Mid, delegate(string x) { dress.Mid = x; }), ink("Bad color", dress.Bad, delegate(string x) { dress.Bad = x; })));
    Put(col, 8, Columns(10, parts, cell("FPS below"), box("FPS middle", dress.FpsMid, delegate(int v) { return v >= dress.FpsBad; }, delegate(int v) { dress.FpsMid = v; }), box("FPS bad", dress.FpsBad, delegate(int v) { return v <= dress.FpsMid; }, delegate(int v) { dress.FpsBad = v; })));
    Put(col, 8, Columns(10, parts, cell("CPU from, \u00B0C"), box("CPU middle", dress.CpuMid, delegate(int v) { return v <= dress.CpuBad; }, delegate(int v) { dress.CpuMid = v; }), box("CPU bad", dress.CpuBad, delegate(int v) { return v >= dress.CpuMid; }, delegate(int v) { dress.CpuBad = v; })));
    Put(col, 8, Columns(10, parts, cell("GPU from, \u00B0C"), box("GPU middle", dress.GpuMid, delegate(int v) { return v <= dress.GpuBad; }, delegate(int v) { dress.GpuMid = v; }), box("GPU bad", dress.GpuBad, delegate(int v) { return v >= dress.GpuMid; }, delegate(int v) { dress.GpuBad = v; }))); Put(col, 8, note);

    StackPanel top = Stack(14, Switch("Show the overlay", stripKey ? "Alt + B turns it on and off, also in a game. A game in exclusive full screen covers it." : "Another program uses Alt + B, so use this switch.", delegate { return strip != null; }, delegate(bool on) { if (on != (strip != null)) ToggleStrip(); }), scene);
    return Stack(20, Head("Overlay", "Every change shows right away, also in a running game.", Btn("Back to standard", delegate { if (!sure("Set the overlay back to how it came?")) return; dress = new Dress(); changed(); Go("Overlay"); })), Card(top), Adaptive(20, 820, Stack(20, Card(what)), Stack(20, Card(lay), Card(col))));
  }
}
