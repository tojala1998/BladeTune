// Playtime.cs  -  part of BladeTune.exe: how long each game was played, and the lock that keeps a game on its mode.
//   playtime.txt: one line per day and game: day, game, minutes played, minutes open, sessions, counted up to (ticks). Counted from the recorder's readings.
//     Played = the game in front and something pressed or moved in the last 5 minutes (so a long cutscene counts). Open = running at all.
//   game-locked.txt: one game per line. Autotune leaves these alone.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Text.RegularExpressions; using System.Threading; using System.Windows; using System.Windows.Controls; using System.Windows.Media;

static partial class GameMode {
  // ---------------- the lock ----------------
  static string LockFile { get { return Path.Combine(Dir, "game-locked.txt"); } }
  static List<string> Locked() { List<string> r = new List<string>(); try { if (File.Exists(LockFile)) foreach (string l in ReadShared(LockFile).Split('\n')) { string s = l.Trim('\uFEFF', '\r', ' '); if (s != "") r.Add(s); } } catch (Exception e) { Log(e); } return r; }
  static bool IsLocked(string game) { return game != "" && Locked().Exists(delegate(string x) { return Same(x, game); }); }
  static string LockText(string game) { string m = game == "" || !IsLocked(game) ? "" : LevelNow(game); return m == "" ? null : "It stays on " + m + ", whatever autotune would do. You can still pick another mode yourself."; }
  static void SetLock(string game, bool on) {
    using (Mutex one = new Mutex(false, @"Local\BladeTuneTune")) { bool own = false; try { own = one.WaitOne(3000); } catch (AbandonedMutexException) { own = true; } if (!own) throw new Exception("autotune is busy, try again in a moment.");
      try {
        List<string> all = Locked(); bool was = all.RemoveAll(delegate(string x) { return Same(x, game); }) > 0; if (on) all.Add(game); File.WriteAllLines(LockFile, all.ToArray()); if (was == on) return; Note("tuning: " + game + ": You " + (on ? "locked it on " + LevelNow(game) : "unlocked it") + ".");
        if (!on) return; Lifted l = ReadLift(); if (l != null && Same(l.Game, game)) DropLift();
        string k = File.Exists(NowFile) ? ReadShared(NowFile).Split('\t')[0] : ""; Now n = k.EndsWith("|" + game, StringComparison.OrdinalIgnoreCase) ? ReadNow(k) : null;      // a try that is running ends here, and the mode it is on now stays
        if (n != null && n.Kind != "") { n.Kind = ""; WriteNow(n); Learned st = FindLearned(game); if (st != null) { st.Said = "You locked it on " + LevelNow(game) + "."; WriteLearned(st); } }
      } finally { one.ReleaseMutex(); } }
  }

  // ---------------- counting ----------------
  class Day { public DateTime D; public string Game; public double Min, Open; public int Starts; public DateTime Last; }
  static string PlayFile { get { return Path.Combine(Dir, "playtime.txt"); } }
  static List<Day> ReadDays() {
    foreach (string f in new string[] { PlayFile, PlayFile + ".bak" }) try { if (!File.Exists(f)) continue; List<Day> r = new List<Day>();
      foreach (string line in ReadShared(f).Split('\n')) { string[] p = line.Trim('\uFEFF', '\r').Split('\t'); DateTime d; long a; int s; if (p.Length == 6 && DateTime.TryParseExact(p[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && Num(p[2]) >= 0 && Num(p[3]) >= 0 && int.TryParse(p[4], out s) && long.TryParse(p[5], out a)) r.Add(new Day { D = d, Game = p[1], Min = Num(p[2]), Open = Num(p[3]), Starts = s, Last = new DateTime(a) }); }
      if (r.Count > 0) return r; } catch (Exception e) { Log(e); }
    return new List<Day>(); }
  // first beside it, then swapped in: a freeze in the middle can't empty the file
  static void WriteDays(List<Day> all) {
    string t = PlayFile + ".new"; File.WriteAllLines(t, all.ConvertAll(delegate(Day x) { return string.Join("\t", new string[] { x.D.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), x.Game, Str(x.Min), Str(x.Open), x.Starts.ToString(), x.Last.Ticks.ToString() }); }).ToArray());
    if (File.Exists(PlayFile)) File.Replace(t, PlayFile, PlayFile + ".bak", true); else File.Move(t, PlayFile); }
  static void CountTime(string csv, string game) {
    if (game == "" || NeverTuned(game) || Same(Modes(game)[0], "ignore")) return; List<string> cols; List<string> rows = TailRows(csv, 700000, out cols); int kt = cols.IndexOf("time"), kk = cols.IndexOf("game_key"), ki = cols.IndexOf("input_age_s"); if (kt < 0 || kk < 0 || ki < 0) return;
    List<Day> all = ReadDays(); DateTime done = DateTime.MinValue, before = DateTime.MinValue; foreach (Day x in all) if (Same(x.Game, game) && x.Last > done) done = x.Last; bool was = false, front = false, any = false;
    foreach (string row in rows) { List<string> v = CsvLine(row); DateTime t; if (v.Count != cols.Count || !DateTime.TryParse(v[kt], CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue; bool open = Same(v[kk], game), play = open && Num(v[ki]) < 300;
      if (open && t > done) { Day d = all.Find(delegate(Day x) { return x.D == t.Date && Same(x.Game, game); }); if (d == null) { d = new Day { D = t.Date, Game = game }; all.Add(d); }
        if ((t - done).TotalMinutes > 10 && !any) d.Starts++; any = true; double gap = (t - before).TotalSeconds; if (was && gap > 0 && gap <= 5) { d.Open += gap / 60; if (play && front) d.Min += gap / 60; } d.Last = t; }
      before = t; was = open; front = play; }
    if (any) WriteDays(all); }
  // called for every new piece of a recording, also while autotune is off or the game is locked
  static void Tally(string csv, string game) {
    using (Mutex one = new Mutex(false, @"Local\BladeTuneCount" + Here)) { bool own = false; try { own = one.WaitOne(5000); } catch (AbandonedMutexException) { own = true; } if (!own) return;
      try { try { CountPlay(csv, game); } catch (Exception e) { Log(e); } try { CountTime(csv, game); } catch (Exception e) { Log(e); } } finally { one.ReleaseMutex(); } } }

  // ---------------- showing it ----------------
  class Total { public string Game; public double Min, Open, Today, Week; public int Starts; public DateTime Last; }
  static List<Total> Totals(List<Day> days) {
    List<Total> r = new List<Total>(); DateTime now = DateTime.Today; foreach (Day d in days) { Total t = r.Find(delegate(Total x) { return Same(x.Game, d.Game); }); if (t == null) { t = new Total { Game = d.Game }; r.Add(t); } t.Min += d.Min; t.Open += d.Open; t.Starts += d.Starts; if (d.D == now) t.Today += d.Min; if ((now - d.D).TotalDays < 7) t.Week += d.Min; if (d.Last > t.Last) t.Last = d.Last; }
    r.Sort(delegate(Total a, Total b) { return b.Min.CompareTo(a.Min); }); return r; }
  static string Long(double min) { int m = (int)Math.Floor(min + 0.0001); return m < 1 ? min > 0 ? "under 1 min" : "0 min" : m < 60 ? m + " min" : m / 60 + " h" + (m % 60 == 0 ? "" : " " + m % 60 + " min"); }
  static string When(DateTime t) { int n = (int)(DateTime.Today - t.Date).TotalDays; return n <= 0 ? "today" : n == 1 ? "yesterday" : n < 7 ? "on " + t.ToString("dddd", CultureInfo.InvariantCulture) : "on " + t.ToString(t.Year == DateTime.Today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture); }
  static string playSeen = ""; static List<Total> playNow = new List<Total>();
  static string PlayLine(string game) {      // for the Now page, which asks every second: read again only when the file changed
    try { FileInfo f = new FileInfo(PlayFile); if (!f.Exists) return ""; string k = f.LastWriteTimeUtc.Ticks + "/" + DateTime.Today.Ticks; if (k != playSeen) { playNow = Totals(ReadDays()); playSeen = k; } } catch { return ""; }
    Total t = playNow.Find(delegate(Total x) { return Same(x.Game, game); }); return t == null || t.Min < 1 ? "" : Long(t.Min) + " active" + (t.Today >= 1 && t.Min - t.Today >= 1 ? ", " + Long(t.Today) + " today" : ""); }
  static FrameworkElement PlayPage() {
    List<Day> days = ReadDays(); List<Total> all = Totals(days); all.RemoveAll(delegate(Total t) { return t.Min < 1; }); DateTime today = DateTime.Today, first = today; foreach (Day d in days) if (d.D < first) first = d.D;
    StackPanel s = Stack(20, Head("Active time", days.Count == 0 ? null : "Since " + first.ToString(first.Year == today.Year ? "MMMM d" : "MMMM d, yyyy", CultureInfo.InvariantCulture) + ". Counts while a game is in front and you are using it.", null));
    if (all.Count == 0) { Put(s, 20, Card(T("Nothing counted yet. Play a game and its time shows up here within a minute or two.", 14, Text2))); return s; }
    Func<DateTime, double> on = delegate(DateTime d) { double m = 0; foreach (Day x in days) if (x.D == d) m += x.Min; return m; }; double sum = 0, week = 0, best = 0; DateTime bestDay = today; foreach (Total t in all) { sum += t.Min; week += t.Week; } foreach (Day x in days) { double m = on(x.D); if (m > best) { best = m; bestDay = x.D; } }
    Func<string, string, string, Border> stat = delegate(string what, string value, string note) { TextBlock v = Digits(value, 25); v.TextWrapping = TextWrapping.NoWrap; return Card(Stack(3, T(what, 13.5, Text2), v, T(note, 12.5, Text3))); };
    System.Windows.Controls.Primitives.UniformGrid four = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-8) }; four.SizeChanged += delegate { four.Columns = four.ActualWidth < 760 ? 2 : 4; }; foreach (Border c in new Border[] { stat("Today", Long(on(today)), on(today) < 1 ? "nothing yet" : TopOf(days, today)), stat("Last 7 days", Long(week), "about " + Long(week / 7) + " a day"), stat("In all", Long(sum), all.Count + (all.Count == 1 ? " game" : " games")), stat("Longest day", Long(best), bestDay == today ? "today" : bestDay.ToString("dddd, MMM d", CultureInfo.InvariantCulture)) }) { c.Margin = new Thickness(8); four.Children.Add(c); } Put(s, 20, Stack(0, four));
    // the last 14 days
    double max = 0; for (int i = 0; i < 14; i++) max = Math.Max(max, on(today.AddDays(-i))); Grid bars = new Grid { Height = 186, Background = Brushes.Transparent };
    for (int i = 0; i < 14; i++) { DateTime d = today.AddDays(i - 13); double m = on(d); bars.ColumnDefinitions.Add(new ColumnDefinition()); DockPanel p = new DockPanel { Background = Brushes.Transparent, LastChildFill = false, Margin = new Thickness(3, 0, 3, 0) };
      TextBlock l = T(d.ToString("ddd", CultureInfo.InvariantCulture) + "\n" + d.ToString(i == 0 || d.Day == 1 ? "MMM d" : "%d", CultureInfo.InvariantCulture), 11.5, d == today ? Text1 : Text3); l.TextWrapping = TextWrapping.NoWrap; l.TextAlignment = TextAlignment.Center; l.HorizontalAlignment = HorizontalAlignment.Center; l.Margin = new Thickness(0, 7, 0, 0); DockPanel.SetDock(l, Dock.Bottom); p.Children.Add(l);
      Border bar = new Border { Height = m < 1 ? 2 : Math.Max(4, 118 * m / max), Background = B(m < 1 ? "#2A312E" : Green), CornerRadius = new CornerRadius(m < 1 ? 0 : 4, m < 1 ? 0 : 4, 0, 0), MaxWidth = 34 }; DockPanel.SetDock(bar, Dock.Bottom); p.Children.Add(bar);
      if (m >= 1) { TextBlock v = Digits(m < 60 ? Math.Floor(m) + "m" : (m / 60).ToString("0.0", CultureInfo.InvariantCulture) + "h", 12); v.HorizontalAlignment = HorizontalAlignment.Center; v.Margin = new Thickness(0, 0, 0, 4); DockPanel.SetDock(v, Dock.Bottom); p.Children.Add(v); }
      string tip = d.ToString("dddd, MMMM d", CultureInfo.InvariantCulture) + ": " + (m < 1 ? "nothing" : Long(m)); List<Day> its = days.FindAll(delegate(Day x) { return x.D == d && x.Min >= 1; }); its.Sort(delegate(Day a, Day b) { return b.Min.CompareTo(a.Min); }); foreach (Day x in its) tip += "\n" + x.Game + "  " + Long(x.Min); p.ToolTip = tip; ToolTipService.SetInitialShowDelay(p, 150); System.Windows.Automation.AutomationProperties.SetName(p, tip); Grid.SetColumn(p, i); bars.Children.Add(p); }
    Put(s, 20, Card(Stack(14, T("Last 14 days", 15.5, Text1, true), bars)));
    // per game
    StackPanel list = Stack(0, T("Your games", 15.5, Text1, true)); double top = all[0].Min;
    foreach (Total t in all) { double part = t.Min / top; TextBlock n = T(t.Game, 14, Text1), v = Digits(Long(t.Min), 16); n.TextWrapping = TextWrapping.NoWrap; n.TextTrimming = TextTrimming.CharacterEllipsis; v.HorizontalAlignment = HorizontalAlignment.Right; v.TextWrapping = TextWrapping.NoWrap; v.Margin = new Thickness(12, 0, 0, 0);
      Grid rail = new Grid { Height = 6 }; rail.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = B("#2A312E") }); Border fill = new Border { CornerRadius = new CornerRadius(3), Background = B(Green), HorizontalAlignment = HorizontalAlignment.Left }; rail.Children.Add(fill); rail.SizeChanged += delegate { fill.Width = Math.Max(4, rail.ActualWidth * part); };
      string about = "Last played " + When(t.Last) + ", " + t.Starts + (t.Starts == 1 ? " session" : " sessions") + (t.Week >= 1 && t.Min - t.Week >= 1 ? ", " + Long(t.Week) + " in the last 7 days" : "") + (t.Open - t.Min >= 5 ? ", open for " + Long(t.Open) : "");
      list.Children.Add(new Border { BorderBrush = B("#1F2522"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 12), Margin = new Thickness(0, list.Children.Count == 1 ? 10 : 0, 0, 0), Child = Stack(6, Split(n, v), rail, T(about, 12.5, Text3)) }); }
    Put(s, 20, Card(list)); return s; }
  static string TopOf(List<Day> days, DateTime d) { Day m = null; int n = 0; foreach (Day x in days) if (x.D == d && x.Min >= 1) { n++; if (m == null || x.Min > m.Min) m = x; } return m == null ? "" : n == 1 ? m.Game : "mostly " + m.Game; }
}
