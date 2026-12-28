// Overlay.cs  -  part of BladeTune.exe: a slim strip on top of the game. Alt+B turns it on and off, also outside games.
//   FPS, CPU and GPU: how busy and how hot, graphics memory and normal memory. In a game the numbers are the recorder's (once a second), so it costs
//   next to nothing. Without a game it asks Windows and the NVIDIA driver itself; there is no CPU temperature then, and on battery nothing of the NVIDIA chip,
//   so it can sleep. It takes no clicks and no focus and is not in Alt+Tab. A game in exclusive full screen covers it.
//   Files: overlay-on = it is on (stays that way after a restart), overlay-corner.txt = where: top right, top left, bottom right, bottom left.
//   Tests: -overlay with -shot <png> draws one picture; -perf <recordings folder> takes the numbers from there.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Windows; using System.Windows.Controls; using System.Windows.Interop; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading;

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
  [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out NvMem m);

  class Seen { public double Fps = double.NaN, Cpu = double.NaN, CpuT = double.NaN, Gpu = double.NaN, GpuT = double.NaN, Vram = double.NaN, VramAll = double.NaN, Ram = double.NaN, RamAll = double.NaN; public string App = ""; }
  static long cpuIdle, cpuAll; static double vramAll = double.NaN;
  static double CpuBusy() { long i, k, u; if (!GetSystemTimes(out i, out k, out u)) return double.NaN; long all = k + u, d = all - cpuAll, di = i - cpuIdle; bool first = cpuAll == 0; cpuAll = all; cpuIdle = i; return first || d <= 0 ? double.NaN : 100.0 * (d - di) / d; }
  static void AskNvidia(Seen s, bool all) {      // all = the readings too, else only how much graphics memory there is
    try { if (nvmlInit_v2() != 0) return; try { IntPtr d; if (nvmlDeviceGetHandleByIndex_v2(0, out d) != 0) return; NvMem m; if (nvmlDeviceGetMemoryInfo(d, out m) == 0) { vramAll = m.Total / 1073741824.0; if (all) s.Vram = m.Used / 1073741824.0; }
      if (all) { uint t; if (nvmlDeviceGetTemperature(d, 0, out t) == 0) s.GpuT = t; NvUse u; if (nvmlDeviceGetUtilizationRates(d, out u) == 0) s.Gpu = u.Gpu; } } finally { nvmlShutdown(); } } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
  }
  static Seen Look() {
    Seen s = new Seen(); OMemory m = new OMemory(); m.Size = (uint)Marshal.SizeOf(typeof(OMemory)); if (GlobalMemoryStatusEx(ref m)) { s.RamAll = m.Total / 1073741824.0; s.Ram = (m.Total - m.Free) / 1073741824.0; }
    double busy = CpuBusy(); Dictionary<string, string> r = null; try { r = Latest(); } catch { }
    if (r != null) { Func<string, double> v = delegate(string k) { string x; return r.TryGetValue(k, out x) ? Num(x) : double.NaN; };
      s.Fps = v("fps"); s.Cpu = v("cpu_util_pct"); s.CpuT = v("cpu_pkg_temp_c"); s.Gpu = v("gpu_util_pct"); s.GpuT = v("gpu_temp_c"); s.Vram = v("gpu_vram_mib") / 1024; r.TryGetValue("fps_app", out s.App); if (s.App == null) s.App = ""; if (double.IsNaN(vramAll)) AskNvidia(s, false); }
    else { s.Cpu = busy; if (OnAC) AskNvidia(s, true); }
    if (double.IsNaN(s.Cpu)) s.Cpu = busy; s.VramAll = vramAll; return s;
  }

  static bool stripKey; static Window strip; static DispatcherTimer stripTick; static IntPtr stripOn = IntPtr.Zero;
  static readonly string[] Corners = { "Top right", "Top left", "Bottom right", "Bottom left" };
  static string Corner() { string s = ReadOr(F("overlay-corner.txt"), ""); foreach (string c in Corners) if (Same(c, s)) return c; return Corners[0]; }
  static string Whole(double d) { return double.IsNaN(d) ? "\u2013" : Math.Round(d).ToString(CultureInfo.InvariantCulture); }
  static string Gb(double used, double all) { return double.IsNaN(used) ? "\u2013" : used.ToString("0.0", CultureInfo.InvariantCulture) + (double.IsNaN(all) ? "" : " / " + Math.Round(all).ToString(CultureInfo.InvariantCulture)); }
  const string Hot = "#FF8A5C";
  // moves a text so the middle of its capitals and digits is the middle of the strip: the two fonts sit at different heights in their lines. Windows
  // puts the foot of a text on a whole pixel, so the whole pixel is picked here, for this screen's scaling.
  static void Middle(TextBlock t, FrameworkElement card) {
    PresentationSource on = PresentationSource.FromVisual(card); double k = on == null ? 1 : on.CompositionTarget.TransformToDevice.M22; t.RenderTransform = Transform.Identity;
    FormattedText f = new FormattedText("H0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.White); double tall = Math.Round((f.Baseline - f.BuildGeometry(new Point(0, 0)).Bounds.Top) * k);
    double foot = t.TranslatePoint(new Point(0, f.Baseline), card).Y * k, want = Math.Round((card.ActualHeight * k + tall) / 2 - 0.01); t.RenderTransform = new TranslateTransform(0, (want - foot) / k);
  }
  // the strip and what fills it in
  static Window StripWindow(out Action<Seen> show) {
    StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
    Func<string, double[], TextBlock[]> part = delegate(string name, double[] widths) {      // fixed widths, so nothing jumps when a number changes
      if (row.Children.Count > 0) row.Children.Add(new Border { Width = 1, Height = 13, Background = B("#38423E"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
      TextBlock n = T(name, 12.5, Text2, true); n.VerticalAlignment = VerticalAlignment.Center; n.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); row.Children.Add(n); TextBlock[] all = new TextBlock[widths.Length];
      for (int i = 0; i < widths.Length; i++) { all[i] = Digits("\u2013", 14.5); all[i].TextWrapping = TextWrapping.NoWrap; all[i].MinWidth = widths[i]; all[i].TextAlignment = TextAlignment.Right; all[i].VerticalAlignment = VerticalAlignment.Center; all[i].Margin = new Thickness(6, 0, 0, 0); row.Children.Add(all[i]); } return all; };
    TextBlock[] fps = part("FPS", new double[] { 26 }), cpu = part("CPU", new double[] { 37, 34 }), gpu = part("GPU", new double[] { 37, 34 }), vram = part("VRAM", new double[] { 62 }), ram = part("RAM", new double[] { 84 }); fps[0].Foreground = B(Green);
    Border card = new Border { Child = row, Background = B("#D90B0E0D"), CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 6, 11, 6) };
    Window w = new Window { Title = "BladeTune overlay", Content = card, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = -9000 };
    w.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(w).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000); };      // clicks go through, not in Alt+Tab, never gets the focus
    w.Loaded += delegate { foreach (UIElement e in row.Children) if (e is TextBlock) Middle((TextBlock)e, card); };
    Action<TextBlock, string, bool> set = delegate(TextBlock t, string text, bool hot) { if (t.Text != text) t.Text = text; Brush b = B(hot ? Hot : Text1); if (t.Foreground.ToString() != b.ToString()) t.Foreground = b; };
    show = delegate(Seen s) {
      if (fps[0].Text != Whole(s.Fps)) fps[0].Text = Whole(s.Fps);
      set(cpu[0], Whole(s.Cpu) + "%", false); set(cpu[1], (double.IsNaN(s.CpuT) ? "" : Whole(s.CpuT) + "\u00B0"), s.CpuT >= 95); set(gpu[0], Whole(s.Gpu) + "%", false); set(gpu[1], (double.IsNaN(s.GpuT) ? "" : Whole(s.GpuT) + "\u00B0"), s.GpuT >= 85);
      set(vram[0], Gb(s.Vram, s.VramAll), s.Vram >= s.VramAll * 0.95); set(ram[0], Gb(s.Ram, s.RamAll) + " GB", s.Ram >= s.RamAll * 0.95); };
    return w;
  }
  // On the screen of the game, or of the window you were in when you turned it on. The window is only touched when it has to be somewhere else: an
  // overlay that shows, hides or raises itself just after you leave a game breaks Alt+Tab (NVIDIA's did). So a new screen counts only after
  // the game was in front at three looks in a row, and nothing here ever changes which window is on top.
  static int stripSame; static IntPtr stripNext;
  static void PlaceStrip(Seen s) {
    IntPtr h = new WindowInteropHelper(strip).Handle; if (h == IntPtr.Zero) return; IntPtr front = GetForegroundWindow();
    if (stripOn == IntPtr.Zero) stripOn = MonitorFromWindow(front, 1);
    else if (s.App != "" && front != IntPtr.Zero && Same(FrontProgram(front), Path.GetFileNameWithoutExtension(s.App))) { IntPtr m1 = MonitorFromWindow(front, 1); stripSame = m1 == stripNext ? stripSame + 1 : 1; stripNext = m1; if (stripSame >= 3) stripOn = m1; } else stripSame = 0;
    OMonitor m = new OMonitor(); m.Size = Marshal.SizeOf(typeof(OMonitor)); if (!GetMonitorInfoW(stripOn, ref m)) { stripOn = IntPtr.Zero; return; }      // that screen is gone: next time
    ORect r; if (!GetWindowRect(h, out r)) return; string c = Corner(); int gap = 10, x = c.EndsWith("left") ? m.All.L + gap : m.All.R - (r.R - r.L) - gap, y = c.StartsWith("Top") ? m.All.T + gap : m.Work.B - (r.B - r.T) - gap;
    if (x != r.L || y != r.T) SetWindowPos(h, IntPtr.Zero, x, y, 0, 0, 0x1 | 0x4 | 0x10 | 0x200);      // same size, same order, no focus
  }
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  static string FrontProgram(IntPtr h) { uint id; GetWindowThreadProcessId(h, out id); try { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById((int)id)) return p.ProcessName; } catch { return ""; } }
  static void ShowStrip(bool on) {
    if (!on) { if (stripTick != null) stripTick.Stop(); if (strip != null) strip.Close(); strip = null; stripTick = null; return; }
    if (strip != null) return; Action<Seen> show; stripOn = IntPtr.Zero; CpuBusy(); strip = StripWindow(out show); Action step = delegate { Seen s = Look(); show(s); PlaceStrip(s); };
    strip.Show(); strip.UpdateLayout(); step(); stripTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; stripTick.Tick += delegate { try { step(); } catch (Exception e) { Log(e); } }; stripTick.Start();
  }
  static void ToggleStrip() { bool on = strip == null; ShowStrip(on); Flag("overlay-on", on); }
  static int StripPicture() {      // -overlay -shot <png>
    Action<Seen> show; Window w = StripWindow(out show); CpuBusy(); System.Threading.Thread.Sleep(300); show(Look());
    w.Loaded += delegate { w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { RenderTargetBitmap r = new RenderTargetBitmap((int)(w.ActualWidth * 2), (int)(w.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); r.Render((Visual)w.Content); PngBitmapEncoder p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (FileStream f = File.Create(shot)) p.Save(f); w.Close(); })); };
    w.ShowDialog(); return 0;
  }
}
