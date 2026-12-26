// Welcome.cs  -  part of BladeTune.exe: the little window at the first launch. Every line is something it really looked up.
//   Shown once: afterwards the file "welcomed" exists next to the program. BladeTune.exe -welcome shows it again. Esc or a click skips it.
using System; using System.Collections.Generic; using System.IO; using System.Text.RegularExpressions; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Input; using System.Windows.Media; using System.Windows.Media.Animation; using System.Windows.Threading;
using Shape = System.Windows.Shapes.Path; using WF = System.Windows.Forms;

static partial class GameMode {
  static Window hello; static int stepPause = 700, readPause = 900;                                     // each joke, then what it found, stays at least this long (ms)
  static void OpenApp() { if (hello != null) { if (shot == null) hello.Activate(); return; } if (Has("welcomed")) ShowMain(null); else Welcome(); }

  static string Wmi(string cls, string prop, string like) {
    try { using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher("SELECT " + prop + " FROM " + cls)) foreach (System.Management.ManagementObject o in q.Get()) { string s = Convert.ToString(o[prop]); if (like == null || Regex.IsMatch(s, like)) return s; } } catch { } return "";
  }
  static string Hardware() {
    string pc = Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "")), cpu = Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", ""));
    pc = Regex.Replace(pc, @"\s*(- |\()?RZ\d.*$", "").Trim(' ', '-'); Match c = Regex.Match(cpu, @"i\d-\w+|Ultra \d \w+|Ryzen .*?\d{4}\w*"); string gpu = Regex.Replace(Wmi("Win32_VideoController", "Name", "NVIDIA"), "NVIDIA |GeForce | Laptop GPU", ""); double gb = Num(Wmi("Win32_ComputerSystem", "TotalPhysicalMemory", null)) / 1073741824;
    List<string> r = new List<string>(); foreach (string s in new string[] { pc, c.Value, gpu, gb > 0 ? Math.Round(gb) + " GB" : "" }) if (s != "") r.Add(s); return r.Count == 0 ? "Not available" : string.Join(", ", r.ToArray());
  }
  static string Controls() { Match m = Regex.Match(Run(F("bhelper.exe"), "status"), @"Performance:\s*(\w+)"); return m.Success ? "Ready, now on " + m.Groups[1].Value : "The laptop didn't answer"; }
  static string FindGames() {
    int all = 0, here = 0; List<string> roots = Folders(); foreach (string[] g in GameList()) { if (Same(g[1], "ignore")) continue; all++; foreach (string r in roots) if (Directory.Exists(Path.Combine(r, g[0]))) { here++; break; } }
    return all == 0 ? "None yet" : all + " games, " + here + " installed";
  }
  static string PastPlay() { int n = AllSessions().Count; return n == 0 ? "Nothing recorded yet" : n + (n == 1 ? " session" : " sessions") + " recorded"; }
  static string Charge() { int p = (int)Math.Round(WF.SystemInformation.PowerStatus.BatteryLifePercent * 100); return OnAC ? "Plugged in at " + p + "%. 1.21 gigawatts on tap" : p + "% charged. Only 1.21 gigawatts to go"; }

  static void Welcome() {
    if (look == null) look = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(LookXaml); bool move = SystemParameters.ClientAreaAnimation; const double wide = 620;
    string[] names = { "Gathering system information", "Negotiating with the fans", "Finding your games, even the unfinished ones", "Judging your play history", "Charging the flux capacitors" }; Func<string>[] work = { Hardware, Controls, FindGames, PastPlay, Charge };
    Window w = new Window { Title = Title, Width = wide, Height = 380, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), WindowStartupLocation = WindowStartupLocation.CenterScreen, UseLayoutRounding = true, Icon = IconImage() }; hello = w;
    // the logo draws itself, holds, and runs off the top
    Geometry line = Geometry.Parse("M8,80 L32,80 L32,53 L59,53 L59,24 L88,24"); Func<string, Shape> stroke = delegate(string c) { return new Shape { Data = line, Stroke = B(c), StrokeThickness = 14, Width = 96, Height = 96, StrokeLineJoin = PenLineJoin.Miter }; };
    Shape track = stroke("#1F2522"), logo = stroke(Green); const double len = 133 / 14.0 + 0.1; logo.StrokeDashArray = new DoubleCollection(new double[] { len, len }); Grid mark = new Grid { Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1) }; mark.Children.Add(track); mark.Children.Add(logo);
    if (move) { DoubleAnimationUsingKeyFrames a = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever }; CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseInOut }; a.KeyFrames.Add(new DiscreteDoubleKeyFrame(len, KeyTime.FromTimeSpan(TimeSpan.Zero))); a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.9)), ease)); a.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.2)))); a.KeyFrames.Add(new EasingDoubleKeyFrame(-len, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2)), ease)); logo.BeginAnimation(Shape.StrokeDashOffsetProperty, a); }
    TextBlock head = T("BladeTune", 26, Text1, true); head.HorizontalAlignment = HorizontalAlignment.Center; head.Margin = new Thickness(0, 12, 0, 0);
    StackPanel top = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 72) }; top.Children.Add(mark); top.Children.Add(head);
    // what it is doing, what it found, and a thin bar along the bottom edge
    TextBlock now = T("", 15, Text1), found = T("", 13, Text3); foreach (TextBlock t in new TextBlock[] { now, found }) { t.TextAlignment = TextAlignment.Center; t.HorizontalAlignment = HorizontalAlignment.Center; t.Height = 22; }
    StackPanel words = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24, 0, 24, 24) }; words.Children.Add(now); words.Children.Add(found);
    Border rail = new Border { Height = 4, Background = B("#1F2522"), VerticalAlignment = VerticalAlignment.Bottom }, bar = new Border { Height = 4, Width = 0, Background = B(Green), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = ((SolidColorBrush)B(Green)).Color, BlurRadius = 14, ShadowDepth = 0, Opacity = 0.8 } };
    Grid all = new Grid { Background = B("#0E1110"), Clip = new RectangleGeometry(new Rect(0, 0, wide, 380), 14, 14) }; all.Children.Add(top); all.Children.Add(words); all.Children.Add(rail); all.Children.Add(bar); all.Children.Add(new Border { BorderBrush = B(Edge), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), IsHitTestVisible = false }); w.Content = all;
    bool gone = false; Dispatcher ui = w.Dispatcher; Action finish = delegate { if (gone) return; gone = true; try { Flag("welcomed", true); } catch (Exception e) { Log(e); } hello = null; ShowMain(null); w.Close(); };
    Action<TextBlock, string> say = delegate(TextBlock t, string s) { t.Text = s; if (move) t.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.25))); };
    Action<double, double> fill = delegate(double part, double sec) { if (move) bar.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(wide * part, TimeSpan.FromSeconds(sec)) { EasingFunction = new QuadraticEase() }); else bar.Width = wide * part; };
    Action<int> begin = delegate(int i) { found.Text = ""; say(now, names[i] + "..."); fill((i + 0.6) / names.Length, 0.6); };
    Action<int, string> end = delegate(int i, string s) { say(found, s); fill((i + 1.0) / names.Length, 0.4); };
    Action ready = delegate { found.Text = ""; say(now, "Ready when you are"); logo.BeginAnimation(Shape.StrokeDashOffsetProperty, null); logo.StrokeDashOffset = 0; if (move) { DoubleAnimation p = new DoubleAnimation(1, 1.12, TimeSpan.FromSeconds(0.18)) { AutoReverse = true }; mark.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, p); mark.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, p); } };
    w.PreviewKeyDown += delegate(object o, KeyEventArgs e) { if (e.Key == Key.Escape) finish(); }; w.MouseLeftButtonDown += delegate { finish(); };
    w.Closed += delegate { if (hello == w) hello = null; gone = true; };
    w.ContentRendered += delegate { Background(delegate {
      Thread.Sleep(400); for (int i = 0; i < work.Length && !gone; i++) { int k = i; ui.BeginInvoke(new Action(delegate { begin(k); })); DateTime t0 = DateTime.Now; string s; try { s = work[k](); } catch (Exception e) { Log(e); s = "Not available"; } int left = stepPause - (int)(DateTime.Now - t0).TotalMilliseconds; if (left > 0) Thread.Sleep(left); ui.BeginInvoke(new Action(delegate { end(k, s); })); Thread.Sleep(readPause); }
      if (gone) return; ui.BeginInvoke(ready); Thread.Sleep(1000); ui.BeginInvoke(finish); }); };
    if (shot != null) { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -9000; w.ShowActivated = false; w.ShowInTaskbar = false; } w.Show(); if (shot == null) w.Activate();
  }
}
