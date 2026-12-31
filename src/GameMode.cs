// BladeTune.exe  -  the performance-mode selector for games. Reads and writes game-profiles.txt next to it.
//   BladeTune.exe                     stays in the background and waits for Ctrl+Alt+Shift+P: opens the selector for the running game,
//                                     takes focus, and saves the pick as that game's new default. Numbers pick, Esc closes,
//                                     the shortcut again closes it too. No admin needed.
//   BladeTune.exe -ask "Game" "Mode"  the popup for a game that is not in the list yet (started by Watcher.ps1). Never takes focus.
//                                     With Claude on, it first asks whether the program is a game or an app: an app gets no popup, a game
//                                     or an "unsure" does, and so does no answer within 40 s. Answers are remembered in known-programs.txt
//                                     (delete a line there to have it checked again).
//   The menu also shows live readings while a game runs, the last recorded sessions, and "Tune again" once a game's mode has settled (GameExtras.cs).
//   The window stays on the virtual desktop it was opened on: it hides while you are on another one.
//   Claude is optional (Settings page, off by default). When it is on:
//     "Ask Claude" looks the running game up in the background and shows the answer in the window. Closing the window does not stop it.
//     When a new game starts installing in Steam, it is looked up too. Answers go to game-suggestions.txt and show up as "Claude suggests".
//     Nothing is chosen automatically. Games already looked at are in steam-known.txt.
//     It uses the Claude Code command-line tool with your own sign-in, web search only, in an empty folder.
//   BladeTune.exe -live / -learn "<csv>" "Game"   tunes the running game's mode from the recorder's readings: see GameLearn.cs.
//   Errors and lookups are logged in BladeTune.log.
//   For testing: -key <key code>, -shot <png>, -click <mode>, -later <seconds> (second picture, <png>.later.png), -menu, -perf <recordings folder>,
//   -desk <file with a desktop id>; with -shot the window is drawn off-screen, -steam <steamapps folder>, -claude <program> (stand-ins for the lookups)
// Build: Install.ps1 does it with the C# compiler that comes with Windows (.NET Framework 4, so C# 5 only).
using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices; using System.Text;
using System.Text.RegularExpressions; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Controls.Primitives;
using System.Windows.Input; using System.Windows.Interop; using System.Windows.Markup; using System.Windows.Media; using System.Windows.Media.Imaging; using System.Windows.Threading;
static partial class GameMode {   // the other part is GameLearn.cs (learning from the recordings)
  [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
  [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
  [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
  [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  static Action askFocus;   // Windows only lets a program take the focus after a shortcut of its own: borrow F24 for a moment, a key games do not use
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, byte[] devmode);
  const string Title = "BladeTune";
  static string Dir { get { return AppDomain.CurrentDomain.BaseDirectory; } }   // not a field: the files can be compiled in any order
  static readonly string List = Path.Combine(Dir, "game-profiles.txt");
  static string shot, click; static double later; static string deskFile; static Window open; static string steamDir, claudeExe;
  static void Log(Exception e) { try { File.AppendAllText(Path.Combine(Dir, "BladeTune.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + e + "\r\n"); } catch { } }

  [STAThread] static int Main(string[] a) {
    string game = null, mode = "Balanced", learn = null, live = null, quiet = null, rate = null; bool menu = false, openNow = false, again = false; uint key = 0;
    for (int i = 0; i < a.Length; i++) {
      if (a[i] == "-ask" && i + 2 < a.Length) { game = a[++i]; mode = a[++i]; }
      else if (a[i] == "-learn" && i + 2 < a.Length) { learn = a[++i]; game = a[++i]; } else if (a[i] == "-live" && i + 2 < a.Length) { live = a[++i]; game = a[++i]; }
      else if (a[i] == "-key") key = uint.Parse(a[++i]); else if (a[i] == "-shot") shot = a[++i]; else if (a[i] == "-click") click = a[++i]; else if (a[i] == "-desk") deskFile = a[++i]; else if (a[i] == "-later") later = double.Parse(a[++i]);
      else if (a[i] == "-quiet") quiet = i + 1 < a.Length && !a[i + 1].StartsWith("-") ? a[++i] : ""; else if (a[i] == "-open") openNow = true; else if (a[i] == "-welcome") openNow = again = true; else if (a[i] == "-page") page = a[++i]; else if (a[i] == "-menu") menu = true; else if (a[i] == "-perf") perfDir = a[++i];                                  // tests
      else if (a[i] == "-rate" && i + 1 < a.Length) rate = a[++i]; else if (a[i] == "-steam") steamDir = a[++i]; else if (a[i] == "-claude") claudeExe = a[++i];
    }
    if (Array.IndexOf(a, "-fans-back") >= 0) { try { return FansBack() ? 0 : 1; } catch (Exception e) { Log(e); return 1; } }   // used by the switcher, which holds the device lock meanwhile
    if (Array.IndexOf(a, "-overlay") >= 0 && shot != null) return StripPicture(); int said = Array.IndexOf(a, "-said"); if (said >= 0 && said + 3 < a.Length) return SaidMain(a[said + 1], a[said + 2], a[said + 3]); if (rate != null) return SaidMain("Screen Refresh Rate", rate, ""); if (quiet != null) return QuietMain(quiet);
    if (live != null) { using (Mutex one = new Mutex(false, @"Local\BladeTuneTune")) { bool ok = false; try { ok = one.WaitOne(0); } catch (AbandonedMutexException) { ok = true; } if (!ok) return 0; try { Live(live, game); } catch (Exception e) { Log(e); } finally { one.ReleaseMutex(); } } return 0; }
    if (learn != null) { try { byte[] o = new UTF8Encoding(false).GetBytes(Learn(learn, game)); using (Stream s = Console.OpenStandardOutput()) s.Write(o, 0, o.Length); return 0; } catch (Exception e) { Log(e); return 1; } }
    if (key == 0) key = KeyLetter()[0]; if (again) File.Delete(Path.Combine(Dir, "welcomed")); if (openNow) { EventWaitHandle there; if (EventWaitHandle.TryOpenExisting(OpenSignal, out there)) { there.Set(); return 0; } }
    bool first; using (new Mutex(true, @"Local\BladeTune-" + (game == null ? "app" + Here : game.Replace('\\', '_')), out first)) {
      if (!first) return 0;
      if (game != null && shot == null && !WorthAsking(game)) return 0;
      if (menu) { Toggle(); open.Closed += delegate { Dispatcher.CurrentDispatcher.InvokeShutdown(); }; Dispatcher.Run(); return 0; }
      if (game != null) { Window w = Build(game, mode, false); w.Closed += delegate { Dispatcher.CurrentDispatcher.InvokeShutdown(); };
        // The game was closed without an answer: take the popup away too. It comes back the next time that game starts.
        string act = Path.Combine(Dir, "active.txt"); bool ran = false; int gone = 0; DispatcherTimer end = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        end.Tick += delegate { if (File.Exists(act)) { ran = true; gone = 0; } else if (ran && ++gone >= 4) { end.Stop(); w.Close(); } }; end.Start(); w.Show(); Dispatcher.Run(); foreach (Job j in jobs.Values) j.Worker.Join(); return 0; }
      bool testing = false; Testing(ref testing); if (testing) { Dispatcher.Run(); return 0; }
      ListenForOpen(); StartTray(); if (openNow) OpenApp();
      HwndSource src = new HwndSource(new HwndSourceParameters("BladeTuneHotkey") { ParentWindow = new IntPtr(-3) });
      rebind = delegate(uint k) { UnregisterHotKey(src.Handle, 1); if (RegisterHotKey(src.Handle, 1, 0x4000 | 1 | 2 | 4, k)) { key = k; return true; } RegisterHotKey(src.Handle, 1, 0x4000 | 1 | 2 | 4, key); return false; };
      int tries = 0; DispatcherTimer retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; retry.Tick += delegate { if (RegisterHotKey(src.Handle, 1, 0x4000 | 1 | 2 | 4, key) || ++tries > 60) retry.Stop(); }; if (!RegisterHotKey(src.Handle, 1, 0x4000 | 1 | 2 | 4, key)) retry.Start();   // no repeat, Alt+Ctrl+Shift
      int tries2 = 0; DispatcherTimer retry2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; retry2.Tick += delegate { if (RegisterHotKey(src.Handle, 2, 0x4000 | 1, 'B')) { stripKey = true; retry2.Stop(); } else if (++tries2 > 60) retry2.Stop(); }; stripKey = RegisterHotKey(src.Handle, 2, 0x4000 | 1, 'B'); if (!stripKey) retry2.Start();   // Alt+B: the overlay
      for (uint k = 0; k < 8; k++) RegisterHotKey(src.Handle, 10 + (int)k, 0x4000 | k, 0x85);   // F22, for keyboards that handle Fn themselves; also while Alt, Ctrl or Shift is held
      src.AddHook(delegate(IntPtr h, int m, IntPtr wp, IntPtr lp, ref bool done) { if (m == 0x0312) { done = true; try { int id = wp.ToInt32(); if (id >= 20) { if (open != null) { SetForegroundWindow(new WindowInteropHelper(open).Handle); open.Activate(); } } else if (id == 2) ToggleStrip(); else Toggle(); } catch (Exception e) { Log(e); } } return IntPtr.Zero; });
      askFocus = delegate { for (uint k = 0; k < 8; k++) RegisterHotKey(src.Handle, 20 + (int)k, 0x4000 | k, 0x87); keybd_event(0x87, 0, 0, UIntPtr.Zero); keybd_event(0x87, 0, 2, UIntPtr.Zero);
        DispatcherTimer off = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) }; off.Tick += delegate { off.Stop(); for (int k = 0; k < 8; k++) UnregisterHotKey(src.Handle, 20 + k); }; off.Start(); };
      try { Window warm = Build("warm", "", false); warm.Title = "warm"; warm.Opacity = 0; warm.Show(); warm.Close(); } catch { }   // so the first real press is quick too
      try { ShowStrip(Has("overlay-on"), true); } catch (Exception e) { Log(e); }
      PadWatch(); NoteWatch(); ScreenWatch(); FanWatch(); StartLookups();
      Dispatcher.Run(); FanEnd(); try { KeepSensors(false, double.NaN); } catch (Exception e) { Log(e); } return 0;
    }
  }

  // the id of the virtual desktop you are looking at ("" if Windows does not say)
  static string Desktop() {
    try { if (deskFile != null) return File.ReadAllText(deskFile).Trim();
      byte[] b = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops", "CurrentVirtualDesktop", null) as byte[]; return b == null ? "" : BitConverter.ToString(b); } catch { return ""; }
  }

  static void Toggle() {
    IntPtr back = GetForegroundWindow();
    if (open != null) { bool mine = new WindowInteropHelper(open).Handle == back; if (mine) { open.Close(); return; } open.Close(); }
    IntPtr other = FindWindow(null, Title); if (other != IntPtr.Zero) PostMessage(other, 0x10, IntPtr.Zero, IntPtr.Zero);   // the automatic popup: this one replaces it
    string game = ""; try { game = File.ReadAllText(Path.Combine(Dir, "current-game.txt")).Trim('\uFEFF', '\r', '\n', ' '); } catch { }
    Window w = Build(game, "", true); open = w;
    bool seen = true; w.Closing += delegate { seen = w.IsVisible; }; w.Closed += delegate { if (open == w) open = null; if ((string)w.Tag != "other" && seen) SetForegroundWindow(back); };   // the game gets focus back
    w.Show(); IntPtr me = new WindowInteropHelper(w).Handle; SetForegroundWindow(me); w.Activate();
    int left = 10; DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };   // for the first second, ask again if Windows did not give it focus
    t.Tick += delegate { if (open != w || left-- <= 0 || GetForegroundWindow() == me) { t.Stop(); return; } if (left == 8 && askFocus != null) askFocus(); else { SetForegroundWindow(me); w.Activate(); } }; t.Start();
  }

  const string Xaml = @"<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
    SizeToContent='WidthAndHeight' WindowStyle='None' AllowsTransparency='True' Background='Transparent' Topmost='True' ShowInTaskbar='False' ResizeMode='NoResize' FontFamily='Segoe UI'>
    <Window.Resources><Style TargetType='Button'>
      <Setter Property='Background' Value='#33363A'/><Setter Property='Foreground' Value='White'/><Setter Property='Cursor' Value='Hand'/><Setter Property='Margin' Value='0,0,0,6'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/>
      <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='B' CornerRadius='6' Background='{TemplateBinding Background}' Padding='10,7'><ContentPresenter/></Border>
        <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='B' Property='Background' Value='#4A4E54'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
    </Style></Window.Resources>
    <Border CornerRadius='10' Background='#F2202124' BorderBrush='#44D62C' BorderThickness='1' Padding='16'><StackPanel Orientation='Horizontal'><StackPanel Width='346'>
      <TextBlock Text='BLADETUNE' Foreground='#44D62C' FontSize='10' FontWeight='Bold' Margin='0,0,0,2'/>
      <DockPanel><Button x:Name='CloseX' DockPanel.Dock='Right' Content='&#x2715;' Background='Transparent' Foreground='#BBBBBB' Margin='0'/>
        <TextBlock x:Name='Head' Foreground='White' FontSize='16' FontWeight='SemiBold' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/></DockPanel>
      <TextBlock x:Name='LiveLine' Foreground='#7FE38A' FontSize='13' FontWeight='SemiBold' TextWrapping='Wrap' Margin='0,6,0,0' Visibility='Collapsed'/>
      <TextBlock x:Name='Body' Foreground='#DDDDDD' FontSize='13' TextWrapping='Wrap' Margin='0,6,0,10'/>
      <StackPanel x:Name='Choices'/><StackPanel x:Name='More' Orientation='Horizontal'/></StackPanel>
      <Border x:Name='InfoBox' Visibility='Collapsed' Width='270' Background='#1B3247' CornerRadius='6' Padding='14,12' Margin='14,0,0,6'><StackPanel x:Name='Info'/></Border>
    </StackPanel></Border></Window>";

  static Window Build(string game, string mode, bool hot) {
    Window w = (Window)XamlReader.Parse(Xaml); w.Title = Title; w.ShowActivated = hot;
    TextBlock head = (TextBlock)w.FindName("Head"), body = (TextBlock)w.FindName("Body"); StackPanel all = (StackPanel)w.FindName("Choices");
    List<string[]> modes = new List<string[]>(); string now = null, section = "";
    try { foreach (string line in File.ReadAllLines(List)) {
      Match m = Regex.Match(line, @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; }
      if (line.TrimStart().StartsWith("#")) continue;
      m = Regex.Match(line, @"^\s*(.+?)\s*=\s*([^=]+?)\s*$"); if (!m.Success) continue;
      if (section == "modes") modes.Add(new string[] { m.Groups[1].Value, m.Groups[2].Value });
      else if (section == "games" && Same(m.Groups[1].Value, game)) now = m.Groups[2].Value;
    } } catch (Exception e) { mode = mode + " (the list could not be read: " + e.Message + ")"; }
    modes.Add(new string[] { "Balanced", "the normal mode, normal fans" });
    if (!hot) { head.Text = "Did you just start a game?"; body.Text = "\"" + game + "\" isn't in your list yet. Pick a performance mode and it will be used every time. If you don't pick one, it stays on " + mode + "."; }
    else if (game == "") { head.Text = "No game is running"; body.Text = "Open this while a game is running to change its mode, or edit the whole list."; }
    else {
      head.Text = game; body.Text = (now == null ? "Not in your list yet." : "Now set to " + now + ".") + " Whatever you pick becomes the default for this game" + (ScreenName() == "" ? "." : " on this screen (" + ScreenName() + ").");
      if (File.Exists(Path.Combine(Dir, "hold"))) body.Text += " Hold is on, so it is saved but not applied now.";
      else if (QuietText() != null) body.Text += " Quiet mode is on, so it is saved and used once that is over.";
      else if (System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Online) body.Text += File.Exists(Path.Combine(Dir, "battery-games-off")) ? " On battery it stays on Silent; your pick is used when you plug in." : " It works on battery too, as far as the battery allows.";
    }
    // the panel on the right: why Claude picked that mode, what to expect and the settings to use
    StackPanel info = (StackPanel)w.FindName("Info"); if (game != "") ((Border)w.FindName("InfoBox")).Visibility = Visibility.Visible;
    Action<string, double, string, double> say = delegate(string text, double size, string color, double gap) {
      info.Children.Add(new TextBlock { Text = text, FontSize = size, FontWeight = color == "#E6EEF5" ? FontWeights.Normal : FontWeights.SemiBold, Foreground = (Brush)new BrushConverter().ConvertFromString(color), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, gap, 0, 0) }); };
    Action<string, string> note = delegate(string title, string text) { info.Children.Clear(); say(title, 15, "White", 0); say(text, 12, "#E6EEF5", 6); };
    Action measured = delegate { Learned l = FindLearned(game); if (l == null || l.Measured + l.Said == "") return; say("FROM YOUR OWN PLAY" + (l.Final ? "  \u2713 SETTLED" : ""), 11, "#7FE38A", 14); if (l.Measured != "") say(l.Measured, 12, "#E6EEF5", 3); if (l.Said != "") say(l.Said, 12, "#E6EEF5", 4); };
    // Claude's answer: that panel, and a blue button for the suggested mode
    Action showAnswer = delegate {
      string[] sug = Suggestion(game); if (sug == null) { note("No notes yet", FindClaude() != null ? "Click Ask Claude and it will explain which mode fits this game and which graphics settings to use." : "What BladeTune measures while you play shows up here."); measured(); return; }
      note("Claude suggests " + sug[1], sug[3]); say("WHAT TO EXPECT", 11, "#7FC4F5", 14); say(sug[2], 12, "#E6EEF5", 3);
      if (sug.Length > 5) foreach (string s in sug[5].Split('|')) if (s.Trim() != "") say("\u2022 " + s.Trim().TrimEnd('.'), 12, "#E6EEF5", 4);
      say("RECOMMENDED SETTINGS", 11, "#7FC4F5", 14);
      foreach (string s in Regex.Split(sug[4], @"(?<=[.;])\s+(?=[A-Z0-9])")) say("\u2022 " + s.TrimEnd('.', ';'), 12, "#E6EEF5", 4); measured();
      foreach (Button b in all.Children) { TextBlock t = (TextBlock)((StackPanel)b.Content).Children[0]; string tag = (string)b.Tag; if (tag.StartsWith("*")) continue;
        bool isNow = now != null && Same(now, tag), pick = Same(sug[1], tag); t.Text = Regex.Replace(t.Text, @"   \(.*\)$", "") + (isNow && pick ? "   (now, and Claude's pick)" : isNow ? "   (now)" : pick ? "   (Claude suggests)" : "");
        b.Background = new SolidColorBrush(isNow ? Color.FromRgb(0x2C, 0x5A, 0x24) : pick ? Color.FromRgb(0x24, 0x48, 0x6B) : Color.FromRgb(0x33, 0x36, 0x3A)); }
    };
    // spinner on the Ask Claude button while the lookup runs, then DONE
    Action watch = delegate {
      Button b = null; foreach (Button x in all.Children) if ((string)x.Tag == "*claude") b = x; if (b == null) return;
      StackPanel old = (StackPanel)b.Content; TextBlock t = (TextBlock)old.Children[0], sub = (TextBlock)old.Children[1]; string number = Regex.Match(t.Text, @"^\d   ").Value; Job job = jobs[game];
      System.Windows.Shapes.Path arc = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 9,1 A 8,8 0 1 1 1,9"), Stroke = new SolidColorBrush(Color.FromRgb(0x44, 0xD6, 0x2C)), StrokeThickness = 2.5, Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -28, 4, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
      RotateTransform turn = new RotateTransform(); arc.RenderTransform = turn; old.Children.Add(arc);
      turn.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
      t.Text = number + "Claude is looking it up..."; t.Foreground = Brushes.White; note("Looking it up...", "The reasoning and recommended settings will show up here.");
      DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; w.Closed += delegate { tick.Stop(); };
      tick.Tick += delegate {
        if (!job.Done) { sub.Text = (int)job.Clock.Elapsed.TotalSeconds + " s, usually under a minute. You can close this, it keeps going."; return; }
        tick.Stop(); old.Children.Remove(arc);
        if (job.Error == null) { t.Text = number + "\u2713  DONE"; t.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0xF0, 0x55)); sub.Text = "took " + (int)job.Clock.Elapsed.TotalSeconds + " s. Click to look it up again."; showAnswer(); }
        else { showAnswer(); t.Text = number + "Ask Claude"; sub.Text = "Didn't work: " + job.Error; sub.TextWrapping = TextWrapping.Wrap; }
      }; tick.Start();
    };
    Action<string, string, string> add = delegate(string t, string detail, string value) {
      Button b = new Button(); b.Tag = value; bool current = now != null && Same(now, value);
      if (current) b.Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x5A, 0x24));
      StackPanel s = new StackPanel(); s.Children.Add(new TextBlock { Text = (hot && all.Children.Count < 10 ? (all.Children.Count + 1) % 10 + "   " : "") + t + (current ? "   (now)" : ""), FontSize = 13, FontWeight = FontWeights.SemiBold });
      s.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.7 }); b.Content = s;
      b.Click += delegate {
        if (value == "*claude") { if (!Running(game)) { StartJob(game); watch(); } return; }
        try { Save(game, value, hot); w.Close(); } catch (Exception e) { body.Text = "Couldn't save that: " + e.Message; }
      };
      all.Children.Add(b);
    };
    if (game != "") { foreach (string[] m in modes) add(m[0], m[1], m[0]);
      Action no = delegate { add("Not a game", "don't ask about this again", "ignore"); }; if (all.Children.Count < 9) no();      // Ask Claude is always the tenth: key 0
      if (FindClaude() != null) add("Ask Claude", "looks up the best mode and graphics settings for this laptop", "*claude"); if (all.Children.Count < 11 && modes.Count > 8) no(); }
    if (hot) Extras(w, game, showAnswer, delegate { w.Tag = "other"; Process.Start("notepad.exe", "\"" + List + "\""); w.Close(); });
    showAnswer(); if (Running(game)) watch();
    string home = Desktop(); DispatcherTimer desk = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; w.Closed += delegate { desk.Stop(); };
    desk.Tick += delegate { string at = Desktop(); if (home == "" || at == "") return; bool here = at == home; if (here == w.IsVisible) return; w.ShowActivated = false; if (here) w.Show(); else w.Hide(); };
    w.Loaded += delegate { if (w.Title == Title) desk.Start(); };
    ((Button)w.FindName("CloseX")).Click += delegate { w.Close(); };
    w.PreviewKeyDown += delegate(object o, KeyEventArgs e) {
      if (e.Key == Key.Escape) { e.Handled = true; w.Close(); return; }
      int n = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D1 : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad1 : e.Key == Key.D0 || e.Key == Key.NumPad0 ? 9 : -1;   // 0 is the tenth
      if (n >= 0 && n < all.Children.Count && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; Press((Button)all.Children[n]); }
    };
    if (!hot) w.SourceInitialized += delegate { IntPtr h = new WindowInteropHelper(w).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); };   // clickable, but never the active window
    w.SizeChanged += delegate { Rect r = SystemParameters.WorkArea;
      w.Left = hot ? r.Left + (r.Width - w.ActualWidth) / 2 : r.Right - w.ActualWidth - 16; w.Top = hot ? r.Top + (r.Height - w.ActualHeight) / 2 : r.Bottom - w.ActualHeight - 16; if (shot != null) w.Left = -9000; };
    w.ContentRendered += delegate {
      if (later > 0 && w.Title == Title) { DispatcherTimer lt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(later) }; lt.Tick += delegate { lt.Stop(); Picture(w, shot + ".later.png"); w.Close(); }; lt.Start(); }
      if (shot != null && w.Title == Title) { Picture(w, shot); if (click == null && !hot && later == 0) w.Close(); }
      if (click != null && w.Title == Title) foreach (Button b in all.Children) if (Same((string)b.Tag, click)) { Press(b); break; }
      if (click != null && w.Title == Title) foreach (Button b in ((StackPanel)w.FindName("More")).Children) if (Same((string)b.Tag, click)) { Press(b); break; }
    };
    return w;
  }
  static void Picture(Window w, string file) {
    RenderTargetBitmap p = new RenderTargetBitmap((int)(w.ActualWidth * 2), (int)(w.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32); p.Render(w);
    PngBitmapEncoder e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(p)); using (FileStream f = File.Create(file)) e.Save(f);
  }
  // ---- "Ask Claude" for the running game ----
  class Job { public Stopwatch Clock = Stopwatch.StartNew(); public volatile bool Done; public string Error; public Thread Worker; }
  static readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>(StringComparer.OrdinalIgnoreCase);
  static bool Running(string game) { Job j; return jobs.TryGetValue(game, out j) && !j.Done; }
  static void StartJob(string game) {
    Job j = new Job(); jobs[game] = j;
    j.Worker = new Thread(delegate() {
      try {
        Item g = new Item { Id = "", Name = game, Folder = game };
        foreach (string lib in Libraries()) if (Directory.Exists(lib)) foreach (string f in Directory.GetFiles(lib, "appmanifest_*.acf")) { string acf = ReadShared(f); if (Same(Field(acf, "installdir"), game)) { g.Id = IdOf(f); g.Name = Field(acf, "name"); } }
        if (g.Id == "") try { g.Program = Regex.Replace(ReadShared(Path.Combine(Dir, "active.txt")).Trim(), "^[^:]+: ", ""); } catch { }
        Note("asked about " + g.Name); bool c; string why; if (!Lookup(g, out c, out why)) j.Error = why ?? "no usable answer";
      } catch (Exception e) { Log(e); j.Error = e.Message; }
      j.Clock.Stop(); j.Done = true;
    }); j.Worker.Start();
  }
  // ---- lookups for new Steam games ----
  class Item { public string Id, Name, Folder, Program = ""; }
  static readonly object gate = new object(); static readonly HashSet<string> known = new HashSet<string>(), busy = new HashSet<string>();
  static readonly Dictionary<string, int> tries = new Dictionary<string, int>(); static readonly Queue<Item> queue = new Queue<Item>(); static bool working;
  static System.Threading.Timer scanTimer; static readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
  static string KnownFile { get { return Path.Combine(Dir, "steam-known.txt"); } }
  static string SuggestFile { get { return Path.Combine(Dir, "game-suggestions.txt"); } }
  static void Note(string s) { try { File.AppendAllText(Path.Combine(Dir, "BladeTune.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + s + "\r\n"); } catch { } }

  static List<string> Libraries() {
    List<string> r = new List<string>(); if (steamDir != null) { r.Add(steamDir); return r; }
    string steam = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string ?? @"C:\Program Files (x86)\Steam";
    try { foreach (Match m in Regex.Matches(ReadShared(Path.Combine(steam, @"steamapps\libraryfolders.vdf")), "\"path\"\\s+\"([^\"]+)\"")) r.Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps")); } catch { }
    return r;
  }
  static string ReadShared(string f) { using (FileStream s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (StreamReader r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd(); }
  static string Field(string acf, string name) { Match m = Regex.Match(acf, "\"" + name + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase); return m.Success ? Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1") : ""; }

  static void StartLookups() {
    try {
      bool firstRun = !File.Exists(KnownFile);
      if (!firstRun) foreach (string s in File.ReadAllLines(KnownFile)) if (s.Trim() != "") known.Add(s.Trim());
      if (firstRun) { foreach (string lib in Libraries()) if (Directory.Exists(lib)) foreach (string f in Directory.GetFiles(lib, "appmanifest_*.acf")) known.Add(IdOf(f)); SaveKnown(); Note("Steam lookups on; " + known.Count + " games were already installed"); }
      scanTimer = new System.Threading.Timer(delegate { Scan(); }, null, 5000, 600000);          // at the start and every 10 minutes...
      foreach (string lib in Libraries()) if (Directory.Exists(lib)) {                          // ...and 2 s after Steam touches a game's file
        FileSystemWatcher w = new FileSystemWatcher(lib, "appmanifest_*.acf");
        FileSystemEventHandler h = delegate { scanTimer.Change(2000, 600000); }; w.Created += h; w.Changed += h; w.Renamed += delegate { scanTimer.Change(2000, 600000); };
        w.EnableRaisingEvents = true; watchers.Add(w);
      }
    } catch (Exception e) { Log(e); }
  }
  static string IdOf(string f) { return Regex.Match(Path.GetFileName(f), @"\d+").Value; }
  static void SaveKnown() { List<string> l = new List<string>(known); l.Sort(); File.WriteAllLines(KnownFile, l.ToArray()); }

  static void Scan() {
    if (!Has("claude-on")) return;
    lock (gate) { try {
      foreach (string lib in Libraries()) { if (!Directory.Exists(lib)) continue;
        foreach (string f in Directory.GetFiles(lib, "appmanifest_*.acf")) {
          string id = IdOf(f); int n; if (id == "" || known.Contains(id) || busy.Contains(id) || (tries.TryGetValue(id, out n) && n >= 3)) continue;
          string acf; try { acf = ReadShared(f); } catch { continue; }
          Item g = new Item { Id = id, Name = Field(acf, "name"), Folder = Field(acf, "installdir") };
          if (g.Name == "" || g.Folder == "") continue;                                          // Steam is still filling it in: its next write brings us back
          if (Listed(g.Folder) || Regex.IsMatch(g.Name, @"Redistributable|Dedicated Server|Soundtrack|\bSDK\b|^Proton |Steam Linux Runtime", RegexOptions.IgnoreCase)) { known.Add(id); SaveKnown(); continue; }
          busy.Add(id); queue.Enqueue(g); Note("new in Steam: " + g.Name + " (" + g.Folder + ")");
        } }
      if (queue.Count > 0 && !working) { working = true; ThreadPool.QueueUserWorkItem(delegate { Work(); }); }
    } catch (Exception e) { Log(e); } }
  }
  static bool Listed(string game) { return Modes(game)[0] != null; }

  // [0] = this game's mode or null, then "Name = levels" for every mode
  static List<string> Modes(string game) {
    List<string> r = new List<string>(); r.Add(null); string section = "";
    foreach (string line in ReadShared(List).Split('\n')) {
      Match m = Regex.Match(line, @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; }
      if (line.TrimStart().StartsWith("#")) continue;
      m = Regex.Match(line, @"^\s*(.+?)\s*=\s*([^=]+?)\s*$"); if (!m.Success) continue;
      if (section == "modes") r.Add(m.Groups[1].Value + " = " + m.Groups[2].Value); else if (section == "games" && Same(m.Groups[1].Value, game)) r[0] = m.Groups[2].Value;
    }
    r.Add("Balanced = the laptop's normal everyday mode, normal fans"); return r;
  }

  static void Work() {   // one lookup at a time
    while (true) {
      Item g; lock (gate) { if (queue.Count == 0) { working = false; return; } g = queue.Dequeue(); }
      bool ok = false, count = true; try { string why; ok = Lookup(g, out count, out why); } catch (Exception e) { Log(e); }
      lock (gate) { busy.Remove(g.Id); if (ok) { known.Add(g.Id); try { SaveKnown(); } catch (Exception e) { Log(e); } } else if (count) { int n; tries.TryGetValue(g.Id, out n); tries[g.Id] = n + 1; } }   // failed ones are tried again at the next scan
    }
  }
  static string FindClaude() {
    if (claudeExe != null) return claudeExe;
    if (!Has("claude-on")) return null; string set = Setting("claude", "auto"); if (!Same(set, "auto")) return File.Exists(set) ? set : null;      // a full path, or look in the usual places
    string dirs = (Environment.GetEnvironmentVariable("PATH") ?? "") + ";" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin");
    foreach (string d in dirs.Split(';')) try { string f = Path.Combine(d.Trim().Trim('"'), "claude.exe"); if (d.Trim() != "" && File.Exists(f)) return f; } catch { }
    return null;
  }
  static bool Lookup(Item g, out bool count, out string why) {
    count = true; why = null;
    List<string> modes = Modes(g.Folder); modes.RemoveAt(0); List<string> names = new List<string>(); foreach (string m in modes) names.Add(m.Substring(0, m.IndexOf(" = ")));
    System.Web.Script.Serialization.JavaScriptSerializer js = new System.Web.Script.Serialization.JavaScriptSerializer();
    string schema = "{\"type\":\"object\",\"properties\":{\"mode\":{\"type\":\"string\",\"enum\":" + js.Serialize(names) + "},\"expected\":{\"type\":\"string\"},\"reason\":{\"type\":\"string\"},\"settings\":{\"type\":\"string\"},\"whatif\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}},\"required\":[\"mode\",\"expected\",\"reason\",\"settings\",\"whatif\"],\"additionalProperties\":false}";
    string q = "I want to play the PC game " + js.Serialize(g.Name) + (g.Id != "" ? " (Steam app " + g.Id + ")" : g.Program != "" ? " (not from Steam; program: " + Path.GetFileName(g.Program) + ")"   /* no full path: that can hold a user name */ : "") + ". Search the web, at most 4 searches, for the best graphics settings, how it performs on hardware like mine, and whether the CPU or the GPU limits it.\n"
      + "Laptop: " + Setting("laptop", "a Razer Blade") + ". " + (ScreenAsk() ?? "Screen: " + Setting("screens", "the laptop's own") + ".") + "\n"
      + "Pick the performance mode that fits. High and medium are power limits: do not pay for heat and fan noise the game cannot use, but do not hold a demanding game back.\n- " + string.Join("\n- ", modes.ToArray()) + "\n"
      + "mode: one of the names above. expected: likely FPS and graphics settings, at most 15 words. reason: one plain sentence, at most 25 words; say so if you found no real benchmarks and are guessing from the game's type and age. settings: the graphics settings to use for the best balance of looks and smooth play on this laptop, naming the few that matter most (upscaling, frame generation, ray tracing, the expensive ones to lower), at most 60 words. "
      + "whatif: 2 or 3 short entries, at most 25 words each, on what changes if I pick a different mode than yours: one for going up and one for going down (skip a direction that does not exist). Start each with the mode name and a colon. Give the rough FPS gained or lost and whether it is worth the extra heat, power and fan noise, or why lowering is a bad idea if the game loads both CPU and GPU. "
      + (WattsText() == "" ? "" : "Use these measured GPU power limits: " + WattsText() + ". ") + "CPU high allows more power and heat than medium, and medium more than low. FPS above my screen's refresh rate or the game's own cap is no gain. These are estimates: use rounded ranges with the word about, never an exact figure you did not find in a source.";
    Stopwatch t = Stopwatch.StartNew(); Learned own = FindLearned(g.Folder); if (own != null && own.Measured != "") q += " Measured on this very laptop, trust this over anything you find: " + own.Measured + ".";
    Dictionary<string, object> a = RunClaude(g.Name, q, schema, "sonnet", 300000, ref count, out why); if (a == null) return false;
    string mode = names.Find(delegate(string n) { return Same(n, Convert.ToString(a["mode"])); }); if (mode == null) { why = "unknown mode in the answer"; Note("  " + g.Name + ": unknown mode in the answer"); return false; }
    using (Mutex m = new Mutex(false, @"Local\BladeTuneSuggest")) { try { m.WaitOne(5000); } catch (AbandonedMutexException) { } try {
    List<string> lines = new List<string>(); if (File.Exists(SuggestFile)) foreach (string l in File.ReadAllLines(SuggestFile)) if (!Same(l.Split('\t')[0], g.Folder)) lines.Add(l);
    lines.Add(g.Folder + "\t" + mode + "\t" + Clean(Convert.ToString(a["expected"]), 160) + "\t" + Clean(Convert.ToString(a["reason"]), 260) + "\t" + Clean(Convert.ToString(a["settings"]), 600) + "\t" + WhatIf(a)); File.WriteAllLines(SuggestFile, lines.ToArray());
    } finally { m.ReleaseMutex(); } }
    Note("  " + g.Name + ": Claude suggests " + mode + " (" + (int)t.Elapsed.TotalSeconds + " s)"); return true;
  }
  // One question to Claude: headless command-line tool, plan sign-in, web search only, empty folder. Returns its answer or null.
  static Dictionary<string, object> RunClaude(string name, string q, string schema, string model, int wait, ref bool count, out string why) {
    why = null; string exe = FindClaude(); if (exe == null) { why = "no Claude command-line tool found"; Note("  " + why); return null; }
    System.Web.Script.Serialization.JavaScriptSerializer js = new System.Web.Script.Serialization.JavaScriptSerializer();
    string home = Path.Combine(Dir, "lookup"); Directory.CreateDirectory(home);   // nothing personal to read there
    ProcessStartInfo p = new ProcessStartInfo(exe, "-p --model " + model + " --tools WebSearch --allowedTools WebSearch --permission-mode dontAsk --strict-mcp-config --setting-sources \"\" --no-session-persistence --max-turns 8 --output-format json --json-schema \"" + schema.Replace("\"", "\\\"") + "\"");
    p.UseShellExecute = false; p.CreateNoWindow = true; p.WorkingDirectory = home; p.RedirectStandardInput = p.RedirectStandardOutput = p.RedirectStandardError = true; p.StandardOutputEncoding = Encoding.UTF8;
    List<string> drop = new List<string>(); foreach (string k in p.EnvironmentVariables.Keys) if (k.StartsWith("claude", StringComparison.OrdinalIgnoreCase) || k.StartsWith("anthropic", StringComparison.OrdinalIgnoreCase)) drop.Add(k); foreach (string k in drop) p.EnvironmentVariables.Remove(k);   // only the plan sign-in, never an API key
    StringBuilder o = new StringBuilder();
    using (Process c = Process.Start(p)) {
      c.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (o) o.AppendLine(e.Data); }; c.ErrorDataReceived += delegate { }; c.BeginOutputReadLine(); c.BeginErrorReadLine();
      byte[] b = new UTF8Encoding(false).GetBytes(q); c.StandardInput.BaseStream.Write(b, 0, b.Length); c.StandardInput.Close();
      if (!c.WaitForExit(wait)) { try { c.Kill(); } catch { } why = "no answer within " + (wait >= 60000 ? wait / 60000 + " minutes" : wait / 1000 + " seconds"); Note("  " + name + ": " + why); return null; }
      c.WaitForExit();
    }
    Dictionary<string, object> r = null; try { r = js.DeserializeObject(o.ToString()) as Dictionary<string, object>; } catch { }
    object v; Dictionary<string, object> a = r != null && r.TryGetValue("structured_output", out v) ? v as Dictionary<string, object> : null;
    if (r != null && a != null && !(r.TryGetValue("is_error", out v) && Equals(v, true))) return a;
    why = r != null && r.TryGetValue("result", out v) && v != null ? v.ToString() : o.ToString(); if (why.IndexOf("logged in", StringComparison.OrdinalIgnoreCase) >= 0 || why.IndexOf("limit", StringComparison.OrdinalIgnoreCase) >= 0) count = false;   // not signed in or out of usage: keep trying later
    Note("  " + name + ": lookup failed: " + Clean(why, 200)); why = why.IndexOf("logged in", StringComparison.OrdinalIgnoreCase) >= 0 ? "Claude's command-line tool isn't signed in yet." : Clean(why, 120); return null;
  }
  // ---- a program that is not in the list started: game or app? ----
  static bool WorthAsking(string game) {
    try {
      string activeFile = Path.Combine(Dir, "active.txt"), path = ""; try { path = Regex.Replace(ReadShared(activeFile).Trim('\uFEFF', '\r', '\n', ' '), "^[^:]+: ", ""); } catch { }
      if (!Has("claude-on")) return true;
      if (Suggestion(game) != null) return true;                                      // looked up before: a game
      string exe = path == "" ? "" : Path.GetFileName(path), key = game + " | " + exe, file = Path.Combine(Dir, "known-programs.txt");
      if (File.Exists(file)) foreach (string l in ReadShared(file).Split('\n')) { string[] p = l.TrimEnd('\r').Split('\t'); if (p.Length >= 2 && Same(p[0], key)) return p[1] != "app"; }
      // what the file says about itself, and engine files next to it. No full path: that can hold a user name.
      string about = "", hints = "";
      if (path != "") {
        try { FileVersionInfo i = FileVersionInfo.GetVersionInfo(path); about = Clean(i.ProductName + "; " + i.FileDescription + "; " + i.CompanyName, 200); } catch { }
        try { foreach (string n in new string[] { "UnityPlayer.dll", "steam_api64.dll", "steam_api.dll", "SDL2.dll", "SDL3.dll", "dxcompiler.dll", "D3D12Core.dll", "Qt5Core.dll", "Qt6Core.dll", "libcef.dll", "resources.pak" }) if (File.Exists(Path.Combine(Path.GetDirectoryName(path), n))) hints += (hints == "" ? "" : ", ") + n; } catch { }
      }
      System.Web.Script.Serialization.JavaScriptSerializer js = new System.Web.Script.Serialization.JavaScriptSerializer();
      string q = "A Windows program just started on my gaming laptop. Is it a game or an ordinary app? Search the web (at most 2 searches) unless you are already certain.\nProgram: " + js.Serialize(exe) + "\nFolder: " + js.Serialize(game) + "\nFile details: " + js.Serialize(about) + "\nLibraries next to it: " + js.Serialize(hints) + "\n"
        + "kind: game = a known game, emulator, game port or recompilation, or a launcher or mod loader that starts one. app = anything else, including modding tools, patchers, installers, benchmarks' helper tools, editors and utilities. "
        + "unsure = it could be a game but you cannot confirm it, for example a recompilation or port I built myself. If you find nothing at all, judge from the name, file details and libraries: app if it looks like a tool, unsure if it might be a game. why: at most 15 words.";
      bool c = true; string why; Stopwatch t = Stopwatch.StartNew(); bool ran = File.Exists(activeFile);
      Dictionary<string, object> a = RunClaude(key, q, "{\"type\":\"object\",\"properties\":{\"kind\":{\"type\":\"string\",\"enum\":[\"game\",\"app\",\"unsure\"]},\"why\":{\"type\":\"string\"}},\"required\":[\"kind\",\"why\"],\"additionalProperties\":false}", "haiku", 40000, ref c, out why);
      string kind = a == null ? "no answer" : Convert.ToString(a["kind"]);
      if (a != null) { Note("checked " + key + ": " + kind + ", " + Clean(Convert.ToString(a["why"]), 160) + " (" + (int)t.Elapsed.TotalSeconds + " s)"); File.AppendAllText(file, key + "\t" + kind + "\t" + Clean(Convert.ToString(a["why"]), 160) + "\r\n", new UTF8Encoding(false)); }
      if (kind == "app") return false;
      return !ran || File.Exists(activeFile);                                         // closed again meanwhile: nothing to ask
    } catch (Exception e) { Log(e); return true; }
  }
  static string WhatIf(Dictionary<string, object> a) {
    object v; object[] list = a.TryGetValue("whatif", out v) ? v as object[] : null; if (list == null) return "";
    List<string> r = new List<string>(); foreach (object o in list) if (r.Count < 3) r.Add(Clean(Convert.ToString(o), 240).Replace("|", "/")); return string.Join(" | ", r.ToArray());
  }
  static string Clean(string s, int max) { s = Regex.Replace(s ?? "", @"\s+", " ").Trim(); return s.Length > max ? s.Substring(0, max) + "..." : s; }
  static string[] Suggestion(string game) { try { foreach (string l in ReadShared(SuggestFile).Split('\n')) { string[] p = l.TrimEnd('\r').Split('\t'); if ((p.Length == 5 || p.Length == 6) && Same(p[0], game)) return p; } } catch { } return null; }

  static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
  static void Press(Button b) { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); }

  // one line per game under [games]; the old list is kept as game-profiles.txt.bak
  static void Save(string game, string choice, bool hot) {
    List<string> lines = new List<string>(Regex.Split(File.ReadAllText(List), "\r?\n")); int at = -1; string section = "";
    for (int i = 0; i < lines.Count; i++) {
      Match m = Regex.Match(lines[i], @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; }
      m = Regex.Match(lines[i], @"^\s*(.+?)\s*=\s*[^=]+$");
      if (section == "games" && m.Success && !lines[i].TrimStart().StartsWith("#") && Same(m.Groups[1].Value, game)) at = i;
    }
    string entry = game.PadRight(40) + " = " + choice;
    if (at >= 0) lines[at] = entry;
    else { while (lines.Count > 0 && lines[lines.Count - 1].Trim() == "") lines.RemoveAt(lines.Count - 1); if (section != "games") lines.Add("[games]"); lines.Add(entry); }
    File.Copy(List, List + ".bak", true);
    File.WriteAllText(List, string.Join("\r\n", lines.ToArray()).TrimEnd() + "\r\n", new UTF8Encoding(false));
    if (hot) File.WriteAllText(Path.Combine(Dir, "apply-now"), "");   // the watcher sets the mode again even if the line is the same
  }
}
