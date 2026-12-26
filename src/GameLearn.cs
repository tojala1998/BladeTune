// GameLearn.cs  -  part of BladeTune.exe: tunes each game's performance mode live, from the recorder's readings.
//   BladeTune.exe -live  "<session csv>" "<game>"   started by Recorder.ps1 about every 16 s while a game runs
//   BladeTune.exe -learn "<session csv>" "<game>"   once when it closes: undoes an unfinished try, notes the measurements, and prints
//                                                   one line if the game's mode changed (the recorder shows it as a notification)
// It changes the game's line in game-profiles.txt; Watcher.ps1 sees that and sets the levels within a few seconds.
//   - Only real play counts (an opening movie must not decide anything): the game's own frames, in the listed mode, while a controller,
//     keyboard or mouse was used in the last 10 seconds.
//   - DOWN after 10 minutes of that with room to spare in every single minute: CPU at 50% or less while the game holds its FPS cap (or the
//     GPU is the limit); or the GPU never close to its Low limit. CPU use alone proves nothing: one busy core can hold a game back at 45% total.
//   - UP after 2 minutes stuck at the GPU power limit, or 4 minutes held back by the CPU, below the FPS cap.
//   - Every change is a try: 3 minutes of play decide (45 s if it is clearly bad). Not good = straight back. After going back it looks
//     again: if the FPS returns, that mode is too low for this game for good; if not, it was just a heavier area and may be tried later.
//   - It keeps going by itself until the game settles: 45 minutes of play in one mode without a reason to change = FINAL.
//     After that it tries nothing lower any more. It only starts again when the game is held back later (new area, new mods), when you
//     pick a mode yourself (that is the new starting point), on another screen, or with "Tune again" in the menu.
//   - A game on the Intel graphics (the RTX idle): only FPS and the CPU are judged, and the GPU level goes to low because it does nothing there.
//   - Only play with the game in front counts: many games slow themselves down in the background.
//   - On battery: those readings are not trusted, the battery holds the GPU at about 45 W in every mode. Two obvious cases count, once
//     per session: far too slow with the GPU flat out or the CPU holding it back = a higher mode; 10 minutes at a steady full FPS with most of
//     even the battery's power unused = a lower one. No try is judged on battery; plugged-in play checks the result.
//   - Changes are silent while playing.
//   - Nothing happens while "hold" or "learn-off" exists next to this file, or when label.txt is not "stock" (tuning runs).
// Memory: game-learned.txt (per game), game-live.txt (this session). Log: BladeTune.log.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Text; using System.Text.RegularExpressions; using System.Threading;
static partial class GameMode {
  class Learned { public string Game, LastSet = "", Measured = "", Said = "", Screen = ""; public bool Final; public double Quiet; public List<string> Locks = new List<string>(); }
  static string LearnFile { get { return Path.Combine(Dir, "game-learned.txt"); } }
  static double Num(string s) { double d; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN; }
  static string Str(double d) { return d.ToString("0.####", CultureInfo.InvariantCulture); }
  static List<string> Split(string s) { List<string> r = new List<string>(); foreach (string x in s.Split(',')) if (x != "") r.Add(x); return r; }
  static string Join(List<string> l) { return string.Join(",", l.ToArray()); }

  static List<Learned> ReadLearned() {
    List<Learned> all = new List<Learned>(); if (!File.Exists(LearnFile)) return all;
    foreach (string line in ReadShared(LearnFile).Split('\n')) { string[] p = line.TrimEnd('\r').Split('\t'); if (p.Length == 8) all.Add(new Learned { Game = p[0], LastSet = p[1], Final = p[2] == "1", Locks = Split(p[3]), Measured = p[4], Said = p[5], Quiet = Num(p[6]), Screen = p[7] }); }
    return all;
  }
  static Learned FindLearned(string game) { try { foreach (Learned s in ReadLearned()) if (Same(s.Game, game)) return s; } catch { } return null; }
  static void WriteLearned(Learned one) {
    List<Learned> all = ReadLearned(); all.RemoveAll(delegate(Learned x) { return Same(x.Game, one.Game); }); all.Add(one); List<string> r = new List<string>();
    foreach (Learned s in all) r.Add(string.Join("\t", new string[] { s.Game, s.LastSet, s.Final ? "1" : "0", Join(s.Locks), s.Measured, s.Said, Str(s.Quiet), s.Screen }));
    File.WriteAllLines(LearnFile, r.ToArray());
  }

  static readonly string[] Levels = { "low", "medium", "high", "boost" };
  class Mode { public string Name; public int Cpu, Gpu; }
  static List<Mode> LevelModes(string game, out Mode cur, out string listed) {
    List<string> l = Modes(game); listed = l[0] ?? ""; cur = null; List<Mode> r = new List<Mode>();
    foreach (string s in l) { Match m = Regex.Match(s ?? "", @"^(.+?) = CPU (\w+)\s*,\s*GPU (\w+)", RegexOptions.IgnoreCase);
      if (m.Success) r.Add(new Mode { Name = m.Groups[1].Value, Cpu = Array.IndexOf(Levels, m.Groups[2].Value.ToLower()), Gpu = Array.IndexOf(Levels, m.Groups[3].Value.ToLower()) }); }
    foreach (Mode m in r) if (Same(m.Name, listed)) cur = m; return r;
  }
  static List<string> CsvLine(string s) {
    List<string> r = new List<string>(); StringBuilder b = new StringBuilder(); bool q = false;
    foreach (char c in s) { if (c == '"') q = !q; else if (c == ',' && !q) { r.Add(b.ToString()); b.Length = 0; } else b.Append(c); }
    r.Add(b.ToString()); return r;
  }

  // ---- the readings that count ----
  class Reading { public DateTime T; public bool Intel; public double Fps, Worst, GpuW, GpuLimit, GpuUse, CpuUse, CpuW, CpuT; }
  static List<Reading> Read(string csv, string game, Mode cur, long tail, out DateTime now, out string screen, bool battery = false) {
    now = DateTime.MinValue; screen = ""; List<Reading> r = new List<Reading>(); List<string> lines = new List<string>(); string head;
    using (FileStream f = new FileStream(csv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
      byte[] h = new byte[4096]; int n = f.Read(h, 0, h.Length); string s = Encoding.UTF8.GetString(h, 0, n); int e = s.IndexOf('\n'); if (e < 0) return r; head = s.Substring(0, e).Trim('\r', '\uFEFF');
      long from = Math.Max(Encoding.UTF8.GetByteCount(s.Substring(0, e + 1)), f.Length - tail); f.Position = from; bool cut = from == f.Length - tail;
      using (StreamReader sr = new StreamReader(f, Encoding.UTF8)) { string line; if (cut) sr.ReadLine(); while ((line = sr.ReadLine()) != null) if (line != "") lines.Add(line); }
    }
    List<string> cols = CsvLine(head); Dictionary<string, int> col = new Dictionary<string, int>(); for (int i = 0; i < cols.Count; i++) col[cols[i]] = i;
    if (!col.ContainsKey("input_age_s") || !col.ContainsKey("game_key")) return r;
    string want = "Custom CPU " + Levels[cur.Cpu] + " GPU " + Levels[cur.Gpu] + (battery ? " (battery)" : ""); Dictionary<string, int> apps = new Dictionary<string, int>(); List<string> app = new List<string>(), scr = new List<string>();
    foreach (string line in lines) {
      List<string> v = CsvLine(line); if (v.Count != cols.Count) continue; DateTime t; if (!DateTime.TryParse(v[col["time"]], CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue; now = t;
      Func<string, double> num = delegate(string c) { return Num(v[col[c]]); };
      if (!Same(v[col["game_key"]], game) || !Same(v[col["razer_mode"]], want) || !Regex.IsMatch(v[col["label"]], "^(stock)?$", RegexOptions.IgnoreCase) || !(num("fps") > 0) || !(num("input_age_s") <= 10)) continue;
      Reading x = new Reading { T = t, Fps = num("fps"), Worst = num("frametime_max_ms"), GpuW = num("gpu_power_w"), GpuLimit = num("gpu_power_limit_w"), GpuUse = num("gpu_util_pct"), CpuUse = num("cpu_util_pct"), CpuW = num("cpu_pkg_w"), CpuT = num("cpu_pkg_temp_c") };
      if (double.IsNaN(x.GpuW) || double.IsNaN(x.GpuUse) || double.IsNaN(x.CpuUse)) continue;
      x.Intel = x.GpuUse < 3 && x.GpuW < 15;                                                                                       // drawn by the Intel graphics, the RTX is idle
      string a = v[col["fps_app"]]; int k; apps.TryGetValue(a, out k); apps[a] = k + 1; r.Add(x); app.Add(a); scr.Add(v[col["screen"]]);
    }
    string main = ""; foreach (KeyValuePair<string, int> a in apps) if (main == "" || a.Value > apps[main]) main = a.Key; if (scr.Count > 0) screen = scr[scr.Count - 1];
    for (int i = r.Count - 1; i >= 0; i--) if (app[i] != main || scr[i] != screen) r.RemoveAt(i);
    bool intel = Share(r, delegate(Reading x) { return x.Intel; }) >= 0.9; r.RemoveAll(delegate(Reading x) { return x.Intel != intel; }); return r;   // which chip draws the game? Odd moments on the other one don't count
  }
  static double Pct(List<double> v, double p) { v.RemoveAll(delegate(double d) { return double.IsNaN(d); }); if (v.Count == 0) return 0; v.Sort(); return v[Math.Min(v.Count - 1, (int)(v.Count * p))]; }
  static double Pct(List<Reading> r, Converter<Reading, double> f, double p) { return Pct(r.ConvertAll(f), p); }
  static double Share(List<Reading> r, Predicate<Reading> f) { return r.Count == 0 ? 0 : r.FindAll(f).Count / (double)r.Count; }

  class Stats { public double Minutes, Fps, GpuW, GpuUse, CpuUse, CpuW, Stutter, Pinned, Hot; public bool AtCap, Known, Intel;    // Known: a usual cap or the screen's own rate; AtCap also counts any other flat frame rate
    public override string ToString() { return string.Format(CultureInfo.InvariantCulture, "{0:0.0} min, {1:0} FPS{2}, GPU {3:0} W {4:0}% pinned {5:0}%, CPU {6:0}% {7:0} W, stutter {8:0}%{9}", Minutes, Fps, AtCap ? " (cap)" : "", GpuW, GpuUse, Pinned * 100, CpuUse, CpuW, Stutter * 100, Intel ? ", on the Intel graphics" : ""); } }
  static Stats Sum(List<Reading> r, string screen) {
    Stats s = new Stats(); double secs = 0; for (int i = 1; i < r.Count; i++) { double g = (r[i].T - r[i - 1].T).TotalSeconds; if (g > 0 && g <= 5) secs += g; } s.Minutes = secs / 60; s.Intel = r.Count > 0 && r[0].Intel; if (r.Count < 10) return s;
    double fps = s.Fps = Pct(r, delegate(Reading x) { return x.Fps; }, 0.5), hz = Num(Regex.Match(screen, @"@(\d+)$").Groups[1].Value);
    s.GpuW = Pct(r, delegate(Reading x) { return x.GpuW; }, 0.95); s.GpuUse = Pct(r, delegate(Reading x) { return x.GpuUse; }, 0.5); s.CpuUse = Pct(r, delegate(Reading x) { return x.CpuUse; }, 0.5); s.CpuW = Pct(r, delegate(Reading x) { return x.CpuW; }, 0.95);
    s.Stutter = Share(r, delegate(Reading x) { return x.Worst > 2500 / fps; }); s.Hot = Share(r, delegate(Reading x) { return x.CpuT >= 95; });
    s.Pinned = Share(r, delegate(Reading x) { return x.GpuLimit > 0 && x.GpuW >= x.GpuLimit - 6 && x.GpuUse >= 90; });
    // at its cap: a flat frame rate that the GPU is not the reason for
    bool near = hz > 0 && fps >= hz * 0.94 && fps <= hz * 1.03; foreach (double c in new double[] { 30, 40, 60, 72, 90, 100, 120, 144, 165, 240 }) if (Math.Abs(fps - c) <= c * 0.025) near = true;      // some engines run a 60 FPS cap at 58.8 (17 ms)
    s.Known = s.Pinned < 0.15 && near && Share(r, delegate(Reading x) { return Math.Abs(x.Fps - fps) <= fps * 0.04; }) >= 0.8; s.AtCap = s.Known || s.Pinned < 0.15 && (Share(r, delegate(Reading x) { return Math.Abs(x.Fps - fps) <= fps * 0.02; }) >= 0.92);
    return s;
  }

  // ---- this session ----
  class Now { public string Key, Start = "", Expect = "", Kind = "", Other = ""; public DateTime Since = DateTime.MinValue; public double Fps, Stutter, TrialFps; public List<string> No = new List<string>(); }
  static string NowFile { get { return Path.Combine(Dir, "game-live.txt"); } }
  static Now ReadNow(string key) {
    try { string[] p = ReadShared(NowFile).TrimEnd('\r', '\n').Split('\t'); if (p.Length == 10 && p[0] == key) return new Now { Key = p[0], Start = p[1], Expect = p[2], Kind = p[3], Other = p[4], Since = new DateTime(long.Parse(p[5])), Fps = Num(p[6]), Stutter = Num(p[7]), TrialFps = Num(p[8]), No = Split(p[9]) }; } catch { }
    return null;
  }
  static void WriteNow(Now n) { File.WriteAllText(NowFile, string.Join("\t", new string[] { n.Key, n.Start, n.Expect, n.Kind, n.Other, n.Since.Ticks.ToString(), Str(n.Fps), Str(n.Stutter), Str(n.TrialFps), Join(n.No) })); }

  static string LevelNow(string game) { Mode c; string l; LevelModes(game, out c, out l); return c == null ? "" : c.Name; }
  // a crash or power loss in the middle of a try: put that game's mode back
  static void Leftover() {
    try { if (!File.Exists(NowFile)) return; string k = ReadShared(NowFile).Split('\t')[0]; Now o = ReadNow(k); if (o == null || o.Kind != "down" && o.Kind != "up") return; string g = k.Substring(k.IndexOf('|') + 1);
      if (Same(LevelNow(g), o.Expect)) { Save(g, o.Other, false); Learned s = FindLearned(g) ?? new Learned { Game = g }; s.LastSet = o.Other; s.Said = "Back to " + o.Other + ": the last session ended before " + o.Expect + " could be judged."; WriteLearned(s); Note("tuning: " + g + ": " + s.Said); }
      o.Kind = ""; WriteNow(o); } catch (Exception e) { Log(e); }
  }

  static bool Off(string game) { return File.Exists(Path.Combine(Dir, "hold")) || File.Exists(Path.Combine(Dir, "learn-off")) || game == "" || Regex.IsMatch(game, "^Adobe apps$|3DMark|benchmark", RegexOptions.IgnoreCase); }

  static void Live(string csv, string game) {
    if (Off(game)) return; Mode cur; string listed; List<Mode> modes = LevelModes(game, out cur, out listed); if (cur == null) return;      // not on the list, or Balanced / Silent
    string key = Path.GetFileName(csv) + "|" + game; Now n = ReadNow(key); Learned st = FindLearned(game) ?? new Learned { Game = game };
    if (n == null) { Leftover(); listed = LevelNow(game); if (listed != cur.Name) return; st = FindLearned(game) ?? new Learned { Game = game }; n = new Now { Key = key, Start = listed, Expect = st.LastSet == "" ? listed : st.LastSet }; WriteNow(n); }
    if (!Same(n.Expect, listed)) {                                                                                              // picked by hand: tune from there
      Restart(st); st.Said = "You picked " + listed + ". Tuning goes on from there."; Note("tuning: " + game + ": " + st.Said); WriteLearned(st);
      n.Expect = listed; n.Kind = ""; n.No.Clear(); n.Since = DateTime.Now; string last0 = LastTime(csv); DateTime lt; if (DateTime.TryParse(last0, CultureInfo.InvariantCulture, DateTimeStyles.None, out lt)) n.Since = lt; WriteNow(n); return; }
    if (!OnAC) { OnBattery(csv, game, cur, modes, n, st); return; }

    DateTime now; string screen; List<Reading> all = Read(csv, game, cur, 700000, out now, out screen); if (all.Count == 0 && n.Kind == "") return;
    if (screen != "" && st.Screen != screen) { if (st.Screen != "") { Restart(st); n.No.Clear(); st.Said = "Another screen (" + screen.Replace("@", ", ") + " Hz): tuning again."; Note("tuning: " + game + ": " + st.Said); if (n.Kind == "back") n.Kind = ""; WriteNow(n); } st.Screen = screen; WriteLearned(st); }
    DateTime settled = n.Since == DateTime.MinValue ? n.Since : n.Since.AddSeconds(15); all.RemoveAll(delegate(Reading r) { return r.T < settled; });
    Func<double, List<Reading>> last = delegate(double min) { DateTime from = now.AddMinutes(-min); return all.FindAll(delegate(Reading r) { return r.T >= from; }); };
    Action<string, string, string> set = delegate(string pick, string kind, string said) {
      Mode c2; string l2; LevelModes(game, out c2, out l2); if (!Same(l2, listed)) return;                                      // picked by hand this very moment
      Save(game, pick, false); n.Expect = pick; n.Kind = kind; n.Since = now; st.LastSet = pick; st.Said = said; st.Quiet = 0; st.Final = false; WriteLearned(st); WriteNow(n); Note("tuning: " + game + ": " + said);
    };
    Action<string> keep = delegate(string said) { n.Kind = ""; n.Since = now; st.Said = said; WriteLearned(st); WriteNow(n); Note("tuning: " + game + ": " + said); };

    if (n.Kind != "") {                                                                                                        // a try is running
      Stats s = Sum(all, screen); double held = (now - n.Since).TotalMinutes; string from = n.Other; Mode was = modes.Find(delegate(Mode m) { return Same(m.Name, from); }); if (was == null) { n.Kind = ""; WriteNow(n); return; }
      if (n.Kind == "down") {
        bool gpuLimit = cur.Gpu == 2 && s.Pinned >= 0.4, slow = !gpuLimit && s.Fps < n.Fps * 0.96, rough = s.Stutter > n.Stutter + 0.03;
        if (s.Minutes >= 3 && !slow && !rough) { keep("Keeping " + cur.Name + ": it runs as well as " + from + " did (" + Math.Round(s.Fps) + " FPS), with less heat and power."); return; }
        if (s.Minutes >= 3 || s.Minutes >= 0.75 && !gpuLimit && s.Fps < n.Fps * 0.9) { n.TrialFps = slow ? s.Fps : 0; n.No.Add(cur.Name); n.Other = cur.Name; set(from, "back", "Back to " + from + ": with " + cur.Name + (slow ? " it dropped from " + Math.Round(n.Fps) + " to " + Math.Round(s.Fps) + " FPS." : " it stuttered more.")); return; }
      } else if (n.Kind == "up") {
        bool more = s.Known || s.Fps >= n.Fps * 1.03 || s.Stutter < n.Stutter - 0.03 || was.Gpu < cur.Gpu && s.GpuW > (was.Gpu == 1 ? Watts("medium", 130) : Watts("low", 110)) + 6;
        if (s.Minutes >= 3 && more) { n.No.Add(from); if (!st.Locks.Contains(from)) st.Locks.Add(from); keep("Keeping " + cur.Name + ": the game really uses the extra power (" + Math.Round(n.Fps) + " to " + Math.Round(s.Fps) + " FPS)."); return; }
        if (s.Minutes >= 3) { n.No.Add(cur.Name); st.Locks.Add(cur.Name); set(from, "", "Back to " + from + ": " + cur.Name + " used more power for no real gain."); return; }
      } else {                                                                                                                 // went back: did the FPS come back too?
        if (s.Minutes >= 2) {
          if (s.Fps >= n.TrialFps * 1.04) { if (!st.Locks.Contains(from)) st.Locks.Add(from); keep(cur.Name + " fits: " + from + " was tried and is too low for this game."); }
          else if (st.Locks.Contains("?" + from)) { st.Locks.Remove("?" + from); st.Locks.Add(from); keep(cur.Name + " fits: " + from + " was tried twice and didn't hold up."); }      // twice is enough, or it never gets to "final"
          else { st.Locks.Add("?" + from); n.No.Remove(from); keep(cur.Name + " for now: that was a heavier area, not the mode. " + from + " may be tried once more."); }
        } else if (held > 8) { n.Kind = ""; n.Since = now; WriteNow(n); }
        return;
      }
      if (held > 8) set(from, "", "Back to " + from + ": not enough play to judge " + cur.Name + ".");                           // paused, watching something, or the mode never took effect
      return;
    }

    Func<int, int, bool, Mode> find = delegate(int c, int g, bool higher) { Mode best = null; foreach (Mode m in modes) if (m.Gpu == g && (m.Cpu == c || higher && m.Cpu > c) && (best == null || m.Cpu < best.Cpu)) best = m; return best != null && !st.Locks.Contains(best.Name) && !n.No.Contains(best.Name) ? best : null; };
    Mode to = null; string why = ""; Stats a = null;
    // held back right now?
    Stats two = Sum(last(2.6), screen), four = Sum(last(5), screen);
    if (two.Minutes >= 2 && !two.AtCap && cur.Gpu < 2 && two.Pinned >= 0.6) { to = find(cur.Cpu, 2, true); a = two; why = "the GPU was stuck at its power limit"; }
    else if (four.Minutes >= 4 && !four.Known && !(four.Intel && four.AtCap) && cur.Cpu < 2 && four.GpuUse < 80 && four.Pinned < 0.15 && four.Hot < 0.3) { to = find(cur.Cpu + 1, cur.Gpu, false); a = four; why = four.Intel ? "it runs on the Intel graphics, which share the processor's power" : "the GPU was only " + Math.Round(four.GpuUse) + "% busy, so the CPU was holding it back"; }
    if (to != null) { n.Other = cur.Name; n.Fps = a.Fps; n.Stutter = a.Stutter; Note("  " + a); set(to.Name, "up", "Trying " + to.Name + " instead of " + cur.Name + ": " + why + "."); return; }
    if (st.Final) return;
    // room to spare for 10 minutes straight, in every minute of it?
    List<Reading> ten = last(12); Stats t = Sum(ten, screen); if (t.Minutes < 10) return;
    double topW = 0, topCpu = 0; bool capped = t.AtCap, gpuBound = cur.Gpu == 2 && t.Pinned >= 0.6; int part = Math.Max(20, ten.Count / 10);
    for (int i = 0; i + part <= ten.Count; i += part) { Stats m = Sum(ten.GetRange(i, part), screen); topW = Math.Max(topW, m.GpuW); topCpu = Math.Max(topCpu, m.CpuUse); if (m.Fps < t.Fps * 0.97) capped = false; }
    if (cur.Gpu > 0 && topW <= Watts("low", 110) - 10) { to = find(cur.Cpu, 0, false); why = t.Intel ? "it runs on the Intel graphics, so the RTX isn't used" : "the GPU never needed more than " + Math.Round(topW) + " W"; }
    if (to == null && cur.Cpu > 0 && t.CpuUse <= 50 && topCpu <= 58 && (capped || gpuBound)) { to = find(cur.Cpu - 1, cur.Gpu, false); why = "the CPU was only " + Math.Round(t.CpuUse) + "% busy for 10 minutes" + (capped ? " at a steady " + Math.Round(t.Fps) + " FPS" : " and the GPU was the limit"); }
    if (to != null) { n.Other = cur.Name; n.Fps = t.Fps; n.Stutter = t.Stutter; Note("  " + t); set(to.Name, "down", "Trying " + to.Name + " instead of " + cur.Name + ": " + why + "."); return; }
    if (st.Quiet + Sum(all, screen).Minutes >= FinalMinutes) { st.Final = true; st.Said = "Final: " + cur.Name + " is the right mode for this game."; WriteLearned(st); Note("tuning: " + game + ": " + st.Said); }
  }
  // Only what is obvious even at the battery's power limit; see the top of this file.
  static void OnBattery(string csv, string game, Mode cur, List<Mode> modes, Now n, Learned st) {
    if (n.Kind != "" || n.No.Contains("!battery")) return; DateTime now; string screen; List<Reading> all = Read(csv, game, cur, 700000, out now, out screen, true); DateTime settled = n.Since == DateTime.MinValue ? n.Since : n.Since.AddSeconds(15);
    Func<double, List<Reading>> last = delegate(double min) { DateTime from = now.AddMinutes(-min); return all.FindAll(delegate(Reading r) { return r.T >= from && r.T >= settled; }); };
    Func<int, int, bool, Mode> find = delegate(int c, int g, bool higher) { Mode best = null; foreach (Mode m in modes) if (m.Gpu == g && (m.Cpu == c || higher && m.Cpu > c) && (best == null || m.Cpu < best.Cpu)) best = m; return best != null && !st.Locks.Contains(best.Name) && !n.No.Contains(best.Name) ? best : null; };
    double hz = Num(Regex.Match(screen, @"@(\d+)$").Groups[1].Value), goal = hz > 0 ? Math.Min(hz, 60) : 60; Mode to = null; string why = ""; Stats a = Sum(last(5), screen);
    if (a.Minutes >= 4 && !a.AtCap && !a.Intel) {
      if (cur.Gpu < 2 && a.GpuUse >= 90 && a.Fps < goal * 0.4) { to = find(cur.Cpu, 2, true); why = "only " + Math.Round(a.Fps) + " FPS with the GPU flat out, so " + cur.Name + " won't be enough plugged in either"; }      // 110 W gives about twice the FPS of 40 W: still short of the goal
      else if (cur.Cpu < 2 && a.GpuUse < 60 && a.Hot < 0.3 && a.Fps < goal * 0.6) { to = find(cur.Cpu + 1, cur.Gpu, false); why = "only " + Math.Round(a.Fps) + " FPS with the GPU " + Math.Round(a.GpuUse) + "% busy, so the CPU was holding it back"; }
    }
    if (to == null && !st.Final && (st.Screen == "" || st.Screen == screen)) {
      List<Reading> ten = last(12); a = Sum(ten, screen); if (a.Minutes < 10 || !a.Known || a.Fps < goal * 0.94) return; double topW = 0, topCpu = 0, topCpuW = 0, topUse = 0; int part = Math.Max(20, ten.Count / 10);
      for (int i = 0; i + part <= ten.Count; i += part) { Stats m = Sum(ten.GetRange(i, part), screen); if (m.Fps < a.Fps * 0.97) return; topW = Math.Max(topW, m.GpuW); topUse = Math.Max(topUse, m.GpuUse); topCpu = Math.Max(topCpu, m.CpuUse); topCpuW = Math.Max(topCpuW, m.CpuW); }
      if (cur.Gpu > 0 && topW <= 30 && topUse <= 75) { to = find(cur.Cpu, 0, false); why = a.Intel ? "it runs on the Intel graphics, so the RTX isn't used" : "a steady " + Math.Round(a.Fps) + " FPS with the GPU at " + Math.Round(topW) + " W or less"; }
      if (to == null && cur.Cpu > 0 && topCpu <= 30 && topCpuW <= 25) { to = find(cur.Cpu - 1, cur.Gpu, false); why = "a steady " + Math.Round(a.Fps) + " FPS with the CPU at " + Math.Round(topCpu) + "% and " + Math.Round(topCpuW) + " W or less"; }
    }
    if (to == null) return; Mode c2; string l2; LevelModes(game, out c2, out l2); if (!Same(l2, cur.Name)) return;                  // picked by hand this very moment
    string said = "On battery: " + to.Name + " instead of " + cur.Name + ": " + why + "."; Save(game, to.Name, false); n.Expect = to.Name; n.Since = now; n.No.Add("!battery"); st.LastSet = to.Name; st.Said = said; st.Quiet = 0; st.Final = false; WriteLearned(st); WriteNow(n); Note("  " + a); Note("tuning: " + game + ": " + said);
  }
  const double FinalMinutes = 45;
  static void Restart(Learned l) { l.LastSet = ""; l.Final = false; l.Quiet = 0; l.Locks.Clear(); }
  static string LastTime(string csv) { try { using (FileStream f = new FileStream(csv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { byte[] b = new byte[2048]; f.Position = Math.Max(0, f.Length - 2048); int n = f.Read(b, 0, b.Length); string[] l = Encoding.UTF8.GetString(b, 0, n).TrimEnd('\r', '\n').Split('\n'); return l[l.Length - 1].Split(',')[0]; } } catch { return ""; } }

  // the game closed
  static string Learn(string csv, string game) {
    if (Off(game)) return ""; Mode cur; string listed; LevelModes(game, out cur, out listed); if (cur == null) return "";
    Now n = ReadNow(Path.GetFileName(csv) + "|" + game); Learned st = FindLearned(game) ?? new Learned { Game = game }; DateTime now; string screen, ran = listed;
    List<Reading> rows = Read(csv, game, cur, long.MaxValue / 2, out now, out screen); Stats s = Sum(rows, screen);
    if (n != null && Same(n.Expect, listed) && (n.Kind == "down" || n.Kind == "up")) { Save(game, n.Other, false); st.LastSet = n.Other; st.Said = "Back to " + n.Other + ": the game closed before " + listed + " could be judged."; Note("tuning: " + game + ": " + st.Said); listed = n.Other; }
    if (s.Minutes >= 3) { st.Measured = Math.Round(s.Minutes) + " min of play in " + ran + (screen == "" ? "" : " (" + screen.Replace("@", ", ") + " Hz)") + ": typically " + Math.Round(s.Fps) + " FPS" + (s.AtCap ? ", locked to its cap" : "") + ". GPU up to " + Math.Round(s.GpuW) + " W, CPU " + Math.Round(s.CpuUse) + "% busy and up to " + Math.Round(s.CpuW) + " W, stutters in " + Math.Round(s.Stutter * 100) + "% of seconds"; Note("session: " + game + " in " + ran + ": " + s); }
    if (n != null && n.Kind == "" && !st.Final) { DateTime from = n.Since; st.Quiet += Sum(rows.FindAll(delegate(Reading r) { return r.T >= from; }), screen).Minutes; }    // counts towards "final"
    if (st.Measured != "" || st.Said != "") WriteLearned(st);
    return n != null && n.Start != "" && !Same(n.Start, listed) ? game + ": " + n.Start + " \u2192 " + listed + "\n" + st.Said : "";
  }
}
