// GameExtras.cs  -  part of BladeTune.exe: live readings, last sessions and "Tune again" in the menu.
// Everything shown here comes from the recorder's files in the recordings folder.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Text; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Media; using System.Windows.Threading;
static partial class GameMode {
  static string perfDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recordings"); static readonly string perfReal = perfDir;

  // the newest reading of the running session, or null (nothing recorded in the last 10 seconds)
  static Dictionary<string, string> Latest() {
    FileInfo last = null; DirectoryInfo dir = new DirectoryInfo(Path.Combine(perfDir, "sessions")); if (!dir.Exists) return null;
    foreach (FileInfo f in dir.GetFiles("*.csv")) if (last == null || f.LastWriteTimeUtc > last.LastWriteTimeUtc) last = f; if (last == null) return null;
    string head, tail; using (FileStream s = new FileStream(last.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
      byte[] b = new byte[4096]; int n = s.Read(b, 0, b.Length); head = Encoding.UTF8.GetString(b, 0, n); s.Position = Math.Max(0, s.Length - 4096); n = s.Read(b, 0, b.Length); tail = Encoding.UTF8.GetString(b, 0, n); }
    int e = head.IndexOf('\n'); if (e < 0) return null; List<string> cols = CsvLine(head.Substring(0, e).Trim('\r', '\uFEFF')); string[] lines = tail.TrimEnd('\r', '\n').Split('\n');
    for (int i = lines.Length - 1; i >= 0; i--) { List<string> v = CsvLine(lines[i].TrimEnd('\r')); DateTime t;
      if (v.Count != cols.Count || !DateTime.TryParse(v[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue; if (Math.Abs((DateTime.Now - t).TotalSeconds) > 10) return null;
      Dictionary<string, string> r = new Dictionary<string, string>(); for (int k = 0; k < cols.Count; k++) r[cols[k]] = v[k]; return r; }
    return null;
  }
  static string Round(string s) { double d = Num(s); return double.IsNaN(d) ? "?" : Math.Round(d).ToString(); }
  static string LiveText() {
    Dictionary<string, string> r = null; try { r = Latest(); } catch { } if (r == null) return null;
    Func<string, string> v = delegate(string k) { string x; return r.TryGetValue(k, out x) ? Round(x) : "?"; };
    return "Now: " + (v("fps") == "?" ? "no FPS yet" : v("fps") + " FPS") + "\nCPU " + v("cpu_util_pct") + "%, " + v("cpu_pkg_temp_c") + "\u00B0C, " + v("cpu_pkg_w") + " W   GPU " + v("gpu_util_pct") + "%, " + v("gpu_temp_c") + "\u00B0C, " + v("gpu_power_w") + " W";
  }

  // the last recorded sessions, newest first (of one game, or of all)
  static List<string[]> Sessions(string game, int max) {
    List<string[]> r = new List<string[]>(); string f = Path.Combine(perfDir, "sessions-summary.csv"); if (!File.Exists(f)) return r; string[] lines = ReadShared(f).TrimEnd('\r', '\n').Split('\n'); List<string> cols = CsvLine(lines[0].Trim('\r', '\uFEFF'));
    for (int i = lines.Length - 1; i > 0 && r.Count < max; i--) { List<string> v = CsvLine(lines[i].TrimEnd('\r')); DateTime t; if (v.Count != cols.Count || !DateTime.TryParse(v[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
      Func<string, string> at = delegate(string c) { int k = cols.IndexOf(c); return k < 0 ? "" : v[k]; }; if (game != "" && !Same(at("game"), game) || !(Num(at("minutes")) >= 1)) continue;
      string fps = at("fps_avg") == "" ? "no FPS recorded" : Round(at("fps_avg")) + " FPS, lows " + Round(at("fps_1pct_low"));
      r.Add(new string[] { (game == "" ? at("game") + ", " : "") + t.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture) + ", " + Round(at("minutes")) + " min", fps + "\nCPU " + Round(at("cpu_pkg_temp_avg")) + "\u00B0C (peak " + Round(at("cpu_pkg_temp_max")) + "), GPU " + Round(at("gpu_temp_avg")) + "\u00B0C (peak " + Round(at("gpu_temp_max")) + ")\nEnded in " + at("razer_mode") }); }
    return r;
  }

  // forget what was learned about a game and tune it again from its current mode
  static void TuneAgain(string game) {
    using (Mutex one = new Mutex(false, @"Local\BladeTuneTune")) { try { if (!one.WaitOne(3000)) return; } catch (AbandonedMutexException) { }
      try { Learned l = FindLearned(game) ?? new Learned { Game = game }; Restart(l); l.Said = "Tuning again from here."; WriteLearned(l); Count c = FindCount(game); c.Mode = LevelNow(game); WriteCount(c); Note("tuning: " + game + ": asked to tune again"); }
      finally { one.ReleaseMutex(); } }
  }

  // the small buttons at the bottom of the menu, and the live line at the top
  static void Extras(Window w, string game, Action notes, Action edit) {
    StackPanel more = (StackPanel)w.FindName("More"), info = (StackPanel)w.FindName("Info"); Border box = (Border)w.FindName("InfoBox"); TextBlock line = (TextBlock)w.FindName("LiveLine");
    Func<string, string, Button> small = delegate(string text, string tag) { Button b = new Button { Tag = tag, Margin = new Thickness(0, 0, 6, 0), Content = new TextBlock { Text = text, FontSize = 12 } }; more.Children.Add(b); return b; };
    if (game != "") {
      Button tune = small("Tune again", "*tune"); Action show = delegate { Learned l = FindLearned(game); tune.Visibility = l != null && l.Final ? Visibility.Visible : Visibility.Collapsed; }; show();
      tune.Click += delegate { try { TuneAgain(game); show(); if (!Running(game)) notes(); } catch (Exception e) { Log(e); } };
    }
    if (game != "" && !NeverTuned(game) && LevelNow(game) != "") { Button lk = small(IsLocked(game) ? "Unlock" : "Lock mode", "*lock"); lk.Click += delegate { try { SetLock(game, !IsLocked(game)); ((TextBlock)lk.Content).Text = IsLocked(game) ? "Unlock" : "Lock mode"; } catch (Exception e) { Log(e); } }; }
    Button past = small("Last sessions", "*sessions"); bool open = false;
    past.Click += delegate { try {
      if (open) { open = false; ((TextBlock)past.Content).Text = "Last sessions"; if (game == "") box.Visibility = Visibility.Collapsed; else notes(); return; }
      open = true; ((TextBlock)past.Content).Text = game == "" ? "Hide sessions" : "Back to notes"; box.Visibility = Visibility.Visible; info.Children.Clear(); List<string[]> l = Sessions(game, 5);
      info.Children.Add(new TextBlock { Text = "Last sessions", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
      if (l.Count == 0) info.Children.Add(new TextBlock { Text = "Nothing recorded for this game yet.", FontSize = 12, Foreground = Brushes.White, Margin = new Thickness(0, 6, 0, 0) });
      foreach (string[] s in l) { info.Children.Add(new TextBlock { Text = s[0], FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0xC4, 0xF5)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 11, 0, 0) });
        info.Children.Add(new TextBlock { Text = s[1], FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xEE, 0xF5)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }); }
    } catch (Exception e) { Log(e); } };
    small("Edit list", "*list").Click += delegate { edit(); };
    Action read = delegate { string s = game == "" ? null : LiveText(); line.Text = s ?? ""; line.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible; }; read();
    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; t.Tick += delegate { read(); }; t.Start(); w.Closed += delegate { t.Stop(); };
  }
}
