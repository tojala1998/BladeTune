// Quiet.cs  -  part of BladeTune.exe: quiet mode. The laptop stays on Silent, also in games, until a time you pick.
//   BladeTune.exe -quiet          opens the small window to turn it on or off
//   BladeTune.exe -quiet power    turns it on right away: hour, morning, power, manual; or off
//   BladeTune.exe -said "Skyrim" "GPU heavy" "CPU medium, GPU high, max fans"   shows a small message at the bottom right for a few seconds, like
//                                 Synapse does. It takes no clicks and no focus, replaces an older one, and waits while Alt is held (Alt+Tab).
//   BladeTune.exe -rate "60 Hz"  the same, for the screen rate
// It only writes quiet.txt: "kind <tab> until <tab> since". Kinds: time (over at "until"), power (over once the PC was turned off or
// restarted after "since"), manual (over when you turn it off or pick another mode). Watcher.ps1 reads that file, does the work and deletes it when it is over.
using System; using System.Diagnostics; using System.Globalization; using System.IO; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Interop; using System.Windows.Markup; using System.Windows.Media; using WF = System.Windows.Forms;

static partial class GameMode {
  const string Iso = "yyyy-MM-ddTHH:mm:ss";
  static string[] ReadQuiet() {
    if (!Has("quiet.txt")) return null; string[] p = ReadOr(F("quiet.txt"), "").Split('\t'); DateTime d;
    if (p.Length != 3 || !DateTime.TryParseExact(p[2], Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return null;
    return p[0] == "power" || p[0] == "manual" || p[0] == "time" && DateTime.TryParseExact(p[1], Iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? p : null;
  }
  // null = off, else how long it stays on: "until 8:00 AM tomorrow"
  static string QuietText() {
    string[] p = ReadQuiet(); if (p == null) return null; if (p[0] == "power") return "until you power on again"; if (p[0] == "manual") return "until you change it";
    DateTime t = DateTime.ParseExact(p[1], Iso, CultureInfo.InvariantCulture), now = DateTime.Now; if (t <= now) return "until your game closes";
    return "until " + t.ToString("h:mm tt", CultureInfo.InvariantCulture) + (t.Date == now.Date ? "" : t.Date == now.Date.AddDays(1) ? " tomorrow" : t.ToString(" 'on' MMM d", CultureInfo.InvariantCulture));
  }
  // the next 8 in the morning that is at least 3 hours away: at 1 at night that is today's
  static DateTime Morning(DateTime now) { DateTime t = now.Date.AddHours(8); return t < now.AddHours(3) ? t.AddDays(1) : t; }
  static void SetQuiet(string kind) {
    DateTime now = DateTime.Now; if (kind == "off") { if (Has("quiet.txt")) { File.Delete(F("quiet.txt")); WatchLog("quiet mode off, by hand"); } return; }
    string until = kind == "hour" ? now.AddHours(1).ToString(Iso, CultureInfo.InvariantCulture) : kind == "morning" ? Morning(now).ToString(Iso, CultureInfo.InvariantCulture) : "";
    if (until == "" && kind != "power" && kind != "manual") throw new Exception("unknown choice: " + kind);
    File.WriteAllText(F("quiet.txt"), (until == "" ? kind : "time") + "\t" + until + "\t" + now.ToString(Iso, CultureInfo.InvariantCulture));
    WatchLog("quiet mode on, " + QuietText()); if (Has("hold")) { File.Delete(F("hold")); WatchLog("HOLD OFF, quiet mode takes over"); }   // paused = nothing changes, so it would never get quiet
  }

  static Window QuietWindow(Action done) {
    if (look == null) look = (ResourceDictionary)XamlReader.Parse(LookXaml);
    Window w = new Window { Title = "Quiet mode", Width = 400, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Background = B("#0E1110"), Foreground = B(Text1), FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 14, WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true };
    w.Resources = look; w.Icon = IconImage(); w.SourceInitialized += delegate { int on = 1, c = 0x0B0C0A; IntPtr h = new WindowInteropHelper(w).Handle; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref c, 4); };
    string now = QuietText(); StackPanel s = Stack(8, T(now == null ? "Quiet mode" : "Quiet mode is on", 22, Text1, true), T(now == null ? "Keeps the laptop on Silent and max fans off, also when you start a game." + (!File.Exists(F("panelhz.exe")) ? "" : " The laptop screen runs at 60 Hz meanwhile, so turn on V-Sync in your games to keep them at an even 60 FPS.") : "It stays on " + now + ". Games stay on Silent too." + (!File.Exists(F("panelhz.exe")) ? "" : " The laptop screen stays at 60 Hz: turn on V-Sync in your games to keep them at an even 60 FPS."), 14, Text2));
    Action<string, string, bool> add = delegate(string text, string kind, bool green) { Button b = Btn(text, delegate { SetQuiet(kind); w.Close(); if (done != null) done(); }); b.HorizontalAlignment = HorizontalAlignment.Stretch; b.Tag = kind; if (green) { b.Background = B(Green); b.Foreground = B("#0A0C0B"); } Put(s, s.Children.Count == 2 ? 16 : 8, b); };
    if (now != null) add("Turn it off now", "off", true);
    add("For 1 hour", "hour", false); add("Until tomorrow morning (8 AM)", "morning", false); add("Until I power on again", "power", false); add("Until I change it", "manual", false);
    s.Margin = new Thickness(24, 20, 24, 24); w.Content = s; w.PreviewKeyDown += delegate(object o, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Escape) w.Close(); };
    return w;
  }
  static Window quietOpen;
  static void ShowQuiet() { if (quietOpen != null) { quietOpen.Activate(); return; } Window w = QuietWindow(delegate { if (main != null) Go(page); }); quietOpen = w; w.Closed += delegate { quietOpen = null; }; w.Show(); w.Activate(); }
  static Window SaidWindow(string first, string text, string more) {
    TextBlock head = T(first, 13, Text2), big = T(text, 26, Text1, true), foot = T("BladeTune", 11, Green, true); StackPanel s = Stack(2, head, big); if (more != "") Put(s, 2, T(more, 13, Text2)); Put(s, more != "" ? 6 : 2, foot);
    head.TextWrapping = TextWrapping.NoWrap; head.TextTrimming = TextTrimming.CharacterEllipsis;
    Border card = new Border { Child = s, Background = B("#F20E1110"), BorderBrush = B(Green), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(20, 14, 20, 14), MinWidth = 230, MaxWidth = 340 };
    Window w = new Window { Title = SaidTitle, Content = card, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false, ShowActivated = false, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.Manual };
    w.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(w).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000); };   // clicks go through it, not in Alt+Tab, never gets the focus
    Action place = delegate { Rect a = SaidArea(w); w.Left = a.Right - w.ActualWidth - 16; w.Top = a.Bottom - w.ActualHeight - 16; };
    w.Loaded += delegate { place(); }; w.SizeChanged += delegate { place(); }; return w;
  }
  const string SaidTitle = "BladeTune message";
  [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
  static IntPtr saidFront;
  static Rect SaidArea(Window w) {      // the free part of the screen you are looking at: the one of the window in front when the message came
    PresentationSource on = PresentationSource.FromVisual(w); if (saidFront == IntPtr.Zero || on == null) return SystemParameters.WorkArea;
    System.Drawing.Rectangle a = WF.Screen.FromHandle(saidFront).WorkingArea; double k = on.CompositionTarget.TransformToDevice.M11; return new Rect(a.X / k, a.Y / k, a.Width / k, a.Height / k);
  }
  static int SaidMain(string first, string text, string more) {
    try {
      if (shot == null) {
        for (int i = 0; i < 100 && (GetAsyncKeyState(0x12) & 0x8000) != 0; i++) Thread.Sleep(100);      // a window that appears during Alt+Tab can upset it
        IntPtr old = FindWindow(null, SaidTitle); if (old != IntPtr.Zero) PostMessage(old, 0x10, IntPtr.Zero, IntPtr.Zero); saidFront = GetForegroundWindow();
      }
      Window w = SaidWindow(first, text, more);
      if (shot != null) { w.Loaded += delegate { w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate { System.Windows.Media.Imaging.RenderTargetBitmap r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(w.ActualWidth * 2), (int)(w.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); r.Render((Visual)w.Content); System.Windows.Media.Imaging.PngBitmapEncoder p = new System.Windows.Media.Imaging.PngBitmapEncoder(); p.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(r)); using (FileStream f = File.Create(shot)) p.Save(f); w.Close(); })); }; w.Opacity = 0; w.ShowDialog(); return 0; }
      System.Windows.Threading.DispatcherTimer end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
      end.Tick += delegate { end.Stop(); System.Windows.Media.Animation.DoubleAnimation a = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(300)); a.Completed += delegate { w.Close(); }; w.BeginAnimation(UIElement.OpacityProperty, a); };
      end.Start(); w.ShowDialog(); return 0;
    } catch (Exception e) { Log(e); return 1; }
  }
  static int QuietMain(string kind) { try { if (kind != "") SetQuiet(kind); else QuietWindow(null).ShowDialog(); return 0; } catch (Exception e) { Log(e); return 1; } }
}
