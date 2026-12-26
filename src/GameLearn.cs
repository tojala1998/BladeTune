// GameLearn.cs  -  part of BladeTune.exe: tunes each game's performance mode live, from the recorder's readings.
//   BladeTune.exe -live  "<session csv>" "<game>"   started by Recorder.ps1 about every 16 s while a game runs
//   BladeTune.exe -learn "<session csv>" "<game>"   once when it closes: undoes an unfinished try, notes the measurements, and prints
//                                                   one line if the game's mode changed (the recorder shows it as a notification)
// It changes the game's line in game-profiles.txt; Watcher.ps1 sees that and sets the levels within a few seconds.
//   - Only real play counts (an opening movie must not decide anything): the game's own frames, in the listed mode, while a controller,
//     keyboard or mouse was used in the last 10 seconds.
//   - Nor does time when other programs use more than 10% of the processor or the NVIDIA chip: a busy PC is not a heavy game.
//   - DOWN after 10 minutes of that (within half an hour, so switching windows is fine) with room to spare in every single minute: CPU at 50% or less while the game holds its FPS cap (or the
//     GPU is the limit); or the GPU never close to its Low limit. CPU use alone proves nothing: one busy core can hold a game back at 45% total.
//   - UP after 2 minutes stuck at the GPU power limit, or 4 minutes held back by the CPU, below the FPS cap.
//   - BOOST: only from CPU high, when the processor reports its power limit for 4 minutes, the GPU has room and FPS is below the cap. Kept only
//     with 5% more FPS, really more CPU power (the GPU shares the budget, so sometimes there is none), and less than 95 degrees. Needs a mode with CPU boost.
//   - Every change is a try: 3 minutes of play decide (45 s if it is clearly bad). Not good = straight back. After going back it looks
//     again: if the FPS returns, that mode is too low for this game for good; if not, it was just a heavier area and may be tried later.
//   - It never stops: 45 minutes of play in one mode without a reason to change = SETTLED, but it keeps watching and may still change.
//     Another mode picked by hand is the new starting point; "Tune again" in the menu makes it forget what it ruled out.
//     Each screen has its own memory: back on the laptop after an evening on the TV, the mode that suited the laptop returns. A mode picked by hand counts everywhere.
//   - No more power for frames the screen can't show, and no mode is ruled out for good by a small difference: that takes two tries.
//   - SQUEEZED: when another program is busy and the game loses FPS over it, the game gets one level more for now: CPU when the
//     processor is shared, GPU when the RTX is shared and at its power limit. A second one 30 s later if that is not enough
//     (only one if the other program was busy from the start, because then the usual FPS is not known). Gone after 2.5
//     quiet minutes, when the game closes, and on battery. It is never saved as the game's mode and never touches the other program.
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
  static Learned FindLearned(string game, string screen = null) { Learned r = null; try { foreach (Learned s in ReadLearned()) if (Same(s.Game, game) && (screen == null || s.Screen == screen)) r = s; } catch { } return r; }      // one line per game and screen; the last one is the one in use
  static void WriteLearned(Learned one) {
    List<Learned> all = ReadLearned(); all.RemoveAll(delegate(Learned x) { return Same(x.Game, one.Game) && (x.Screen == one.Screen || x.Screen == ""); }); all.Add(one); WriteAll(all);
  }
  static void WriteAll(List<Learned> all) {
    List<string> r = new List<string>();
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
  class Reading { public DateTime T; public bool Intel, Held; public double Fps, Worst, GpuW, GpuLimit, GpuUse, CpuUse, CpuW, CpuT; }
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
      if (col.ContainsKey("other_cpu_pct") && num("other_cpu_pct") > OtherBusy || col.ContainsKey("other_gpu_pct") && num("other_gpu_pct") > OtherBusy) continue;                                           // something else was working (a build, an update, Claude): says nothing about the game
      Reading x = new Reading { T = t, Fps = num("fps"), Worst = num("frametime_max_ms"), GpuW = num("gpu_power_w"), GpuLimit = num("gpu_power_limit_w"), GpuUse = num("gpu_util_pct"), CpuUse = num("cpu_util_pct"), CpuW = num("cpu_pkg_w"), CpuT = num("cpu_pkg_temp_c"), Held = col.ContainsKey("cpu_throttle") && Regex.IsMatch(v[col["cpu_throttle"]], @"Package[^|]*power-limit") };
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
  // the latest so many minutes of real play, with the pauses in between left out
  static List<Reading> Played(List<Reading> r, double min) { double secs = 0; int i = r.Count - 1; for (; i > 0 && secs < min * 60; i--) { double g = (r[i].T - r[i - 1].T).TotalSeconds; if (g > 0 && g <= 5) secs += g; } return i <= 0 ? r : r.GetRange(i, r.Count - i); }
  static double Share(List<Reading> r, Predicate<Reading> f) { return r.Count == 0 ? 0 : r.FindAll(f).Count / (double)r.Count; }

  class Stats { public double Minutes, Fps, GpuW, GpuUse, CpuUse, CpuW, Stutter, Pinned, Hot, Held; public double Top = double.MaxValue; public bool AtCap, Known, Intel, Over;    // Top: the most FPS the screen can show, Over: more than that; Known: a usual cap or the screen's own rate; AtCap also counts any other flat frame rate
    public override string ToString() { return string.Format(CultureInfo.InvariantCulture, "{0:0.0} min, {1:0} FPS{2}, GPU {3:0} W {4:0}% pinned {5:0}%, CPU {6:0}% {7:0} W, stutter {8:0}%{9}", Minutes, Fps, AtCap ? " (cap)" : "", GpuW, GpuUse, Pinned * 100, CpuUse, CpuW, Stutter * 100, Intel ? ", on the Intel graphics" : ""); } }
  static Stats Sum(List<Reading> r, string screen) {
    Stats s = new Stats(); double secs = 0; for (int i = 1; i < r.Count; i++) { double g = (r[i].T - r[i - 1].T).TotalSeconds; if (g > 0 && g <= 5) secs += g; } s.Minutes = secs / 60; s.Intel = r.Count > 0 && r[0].Intel; if (r.Count < 10) return s;
    double fps = s.Fps = Pct(r, delegate(Reading x) { return x.Fps; }, 0.5), hz = Num(Regex.Match(screen, @"@(\d+)$").Groups[1].Value);
    if (hz > 0) { s.Top = hz * 1.03; s.Over = fps > s.Top; }
    s.GpuW = Pct(r, delegate(Reading x) { return x.GpuW; }, 0.95); s.GpuUse = Pct(r, delegate(Reading x) { return x.GpuUse; }, 0.5); s.CpuUse = Pct(r, delegate(Reading x) { return x.CpuUse; }, 0.5); s.CpuW = Pct(r, delegate(Reading x) { return x.CpuW; }, 0.95);
    s.Stutter = Share(r, delegate(Reading x) { return x.Worst > 2500 / fps; }); s.Hot = Share(r, delegate(Reading x) { return x.CpuT >= 95; }); s.Held = Share(r, delegate(Reading x) { return x.Held; });
    s.Pinned = Share(r, delegate(Reading x) { return x.GpuLimit > 0 && x.GpuW >= x.GpuLimit - 6 && x.GpuUse >= 90; });
    // at its cap: a flat frame rate that the GPU is not the reason for
    bool near = hz > 0 && fps >= hz * 0.94 && fps <= hz * 1.03; foreach (double c in new double[] { 30, 40, 60, 72, 90, 100, 120, 144, 165, 240 }) if (Math.Abs(fps - c) <= c * 0.025) near = true;      // some engines run a 60 FPS cap at 58.8 (17 ms)
    s.Known = s.Pinned < 0.15 && near && Share(r, delegate(Reading x) { return Math.Abs(x.Fps - fps) <= fps * 0.04; }) >= 0.8; s.AtCap = s.Known || s.Pinned < 0.15 && (Share(r, delegate(Reading x) { return Math.Abs(x.Fps - fps) <= fps * 0.02; }) >= 0.92);
    return s;
  }

  // ---- this session ----
  class Now { public string Key, Start = "", Expect = "", Kind = "", Other = ""; public DateTime Since = DateTime.MinValue; public double Fps, Stutter, TrialFps, CpuW; public List<string> No = new List<string>(); }
  static string NowFile { get { return Path.Combine(Dir, "game-live.txt"); } }
  static Now ReadNow(string key) {
    try { string[] p = ReadShared(NowFile).TrimEnd('\r', '\n').Split('\t'); if (p.Length == 11 && p[0] == key) return new Now { Key = p[0], Start = p[1], Expect = p[2], Kind = p[3], Other = p[4], Since = new DateTime(long.Parse(p[5])), Fps = Num(p[6]), Stutter = Num(p[7]), TrialFps = Num(p[8]), No = Split(p[9]), CpuW = Num(p[10]) }; } catch { }
    return null;
  }
  static void WriteNow(Now n) { File.WriteAllText(NowFile, string.Join("\t", new string[] { n.Key, n.Start, n.Expect, n.Kind, n.Other, n.Since.Ticks.ToString(), Str(n.Fps), Str(n.Stutter), Str(n.TrialFps), Join(n.No), Str(n.CpuW) })); }

  static string LevelNow(string game) { Mode c; string l; LevelModes(game, out c, out l); return c == null ? "" : c.Name; }
  // a crash or power loss in the middle of a try: put that game's mode back
  static void Leftover() {
    try { if (!File.Exists(NowFile)) return; string k = ReadShared(NowFile).Split('\t')[0]; Now o = ReadNow(k); if (o == null || o.Kind != "down" && o.Kind != "up") return; string g = k.Substring(k.IndexOf('|') + 1);
      if (Same(LevelNow(g), o.Expect)) { Save(g, o.Other, false); Learned s = FindLearned(g) ?? new Learned { Game = g }; s.LastSet = o.Other; s.Said = "Back to " + o.Other + ": the last session ended before " + o.Expect + " could be judged."; WriteLearned(s); Note("tuning: " + g + ": " + s.Said); }
      o.Kind = ""; WriteNow(o); } catch (Exception e) { Log(e); }
  }

  static bool Off(string game) { return File.Exists(Path.Combine(Dir, "hold")) || File.Exists(Path.Combine(Dir, "learn-off")) || game == "" || NeverTuned(game); }
  // a benchmark has to run in one fixed mode, or its scores can't be compared
  static bool NeverTuned(string game) { return Regex.IsMatch(game, "^Adobe apps$|3DMark|PCMark|benchmark|cinebench|geekbench|y-cruncher|superposition|furmark|kombustor|gravitymark|octanebench|^performancetest", RegexOptions.IgnoreCase) || BenchMode(game) != null; }

  static void Live(string csv, string game) {
    if (Off(game)) { DropLift(); return; } Mode cur; string listed; List<Mode> modes = LevelModes(game, out cur, out listed); if (cur == null) { DropLift(); return; }      // not on the list, or Balanced / Silent
    try { Squeeze(csv, game, cur); } catch (Exception e) { Log(e); }
    string key = Path.GetFileName(csv) + "|" + game; Now n = ReadNow(key); Learned st = FindLearned(game) ?? new Learned { Game = game };
    if (n == null) { Leftover(); listed = LevelNow(game); if (listed != cur.Name) return; st = FindLearned(game) ?? new Learned { Game = game }; n = new Now { Key = key, Start = listed, Expect = st.LastSet == "" ? listed : st.LastSet }; WriteNow(n); }
    if (!Same(n.Expect, listed)) {                                                                                              // picked by hand: tune from there
      Restart(st); st.Said = "You picked " + listed + ". Tuning goes on from there."; Note("tuning: " + game + ": " + st.Said); WriteLearned(st);
      n.Expect = listed; n.Kind = ""; n.No.Clear(); n.Since = DateTime.Now; string last0 = LastTime(csv); DateTime lt; if (DateTime.TryParse(last0, CultureInfo.InvariantCulture, DateTimeStyles.None, out lt)) n.Since = lt; WriteNow(n); return; }
    if (!OnAC) { OnBattery(csv, game, cur, modes, n, st); return; }

    DateTime now; string screen; List<Reading> all = Read(csv, game, cur, 700000, out now, out screen); if (all.Count == 0 && n.Kind == "") return;
    if (screen != "" && st.Screen != screen) {
      if (st.Screen == "") { st.Screen = screen; WriteLearned(st); }
      else {                                                                                                                  // another screen: what was learned here before, and its mode, come back
        if (Sum(all, screen).Minutes < 0.5) return;                                                                            // only passing by
        string mine = n.Kind == "down" || n.Kind == "up" ? n.Other : listed; st.LastSet = mine; WriteLearned(st); Learned old = FindLearned(game, screen);
        string go = old != null && modes.Exists(delegate(Mode m) { return Same(m.Name, old.LastSet); }) ? old.LastSet : mine; if (!Same(LevelNow(game), listed)) return;
        st = old ?? new Learned { Game = game, Screen = screen }; st.LastSet = go; st.Said = "Another screen (" + screen.Replace("@", ", ") + " Hz): " + (old != null ? "back to " + go + ", as learned on it before." : "tuned separately, starting with " + go + "."); WriteLearned(st); Note("tuning: " + game + ": " + st.Said);
        if (!Same(go, listed)) Save(game, go, false); n.Expect = go; n.Kind = ""; n.No.Clear(); n.Since = now; WriteNow(n); return;
      }
    }
    DateTime settled = n.Since == DateTime.MinValue ? n.Since : n.Since.AddSeconds(15); all.RemoveAll(delegate(Reading r) { return r.T < settled; });
    Func<double, List<Reading>> last = delegate(double min) { DateTime from = now.AddMinutes(-min); return all.FindAll(delegate(Reading r) { return r.T >= from; }); };
    Action<string, string, string> set = delegate(string pick, string kind, string said) {
      Mode c2; string l2; LevelModes(game, out c2, out l2); if (!Same(l2, listed)) return;                                      // picked by hand this very moment
      Save(game, pick, false); n.Expect = pick; n.Kind = kind; n.Since = now; st.LastSet = pick; st.Said = said; st.Quiet = 0; st.Final = false; WriteLearned(st); WriteNow(n); Note("tuning: " + game + ": " + said);
    };
    Action<string> keep = delegate(string said) { n.Kind = ""; n.Since = now; st.Said = said; WriteLearned(st); WriteNow(n); Note("tuning: " + game + ": " + said); };

    // a mode is ruled out for good by a clear result, or by the second unclear one: a few percent can just be another area
    Action<string, bool> strike = delegate(string name, bool sure) { if (st.Locks.Contains(name)) return; if (sure || st.Locks.Remove("?" + name)) { st.Locks.Remove("?" + name); st.Locks.Add(name); } else st.Locks.Add("?" + name); };

    if (n.Kind != "") {                                                                                                        // a try is running
      Stats s = Sum(all, screen); double held = (now - n.Since).TotalMinutes; string from = n.Other; Mode was = modes.Find(delegate(Mode m) { return Same(m.Name, from); }); if (was == null) { n.Kind = ""; WriteNow(n); return; }
      if (n.Kind == "down") {
        bool gpuLimit = cur.Gpu == 2 && s.Pinned >= 0.4, slow = !gpuLimit && s.Fps < n.Fps * 0.96, rough = s.Stutter > n.Stutter + 0.03;
        if (s.Minutes >= 3 && !slow && !rough) { keep("Keeping " + cur.Name + ": it runs as well as " + from + " did (" + Math.Round(s.Fps) + " FPS), with less heat and power."); return; }
        if (s.Minutes >= 3 || s.Minutes >= 0.75 && !gpuLimit && s.Fps < n.Fps * 0.9) { n.TrialFps = slow ? s.Fps : 0; n.No.Add(cur.Name); n.Other = cur.Name; set(from, "back", "Back to " + from + ": with " + cur.Name + (slow ? " it dropped from " + Math.Round(n.Fps) + " to " + Math.Round(s.Fps) + " FPS." : " it stuttered more.")); return; }
      } else if (n.Kind == "up" && cur.Cpu == 3) {                                                                               // Boost has to earn its heat: more CPU power, clearly more FPS, and not too hot
        bool hot = s.Hot >= 0.2, power = s.CpuW >= n.CpuW + 5, faster = s.Known || Math.Min(s.Fps, s.Top) >= n.Fps * 1.05;
        if (s.Minutes >= 3 && !hot && power && faster) { n.No.Add(from); keep("Keeping " + cur.Name + ": " + Math.Round(n.Fps) + " to " + Math.Round(s.Fps) + " FPS, and the processor stays below 95 \u00B0C."); return; }
        if (s.Minutes >= 3 || s.Minutes >= 0.75 && s.Hot >= 0.5) { n.No.Add(cur.Name); strike(cur.Name, hot); set(from, "", "Back to " + from + ": " + (hot ? cur.Name + " got the processor to 95 \u00B0C or more." : !power ? cur.Name + " didn't give the processor more power in this game." : cur.Name + " used more power for no real gain.")); return; }
      } else if (n.Kind == "up") {
        double fps = Math.Min(s.Fps, s.Top); bool sure = s.Known || fps >= n.Fps * 1.08 || was.Gpu < cur.Gpu && s.GpuW > (was.Gpu == 1 ? Watts("medium", 130) : Watts("low", 110)) + 6, more = sure || fps >= n.Fps * 1.03 || s.Stutter < n.Stutter - 0.03;
        if (s.Minutes >= 3 && more) { n.No.Add(from); strike(from, sure); keep("Keeping " + cur.Name + ": the game really uses the extra power (" + Math.Round(n.Fps) + " to " + Math.Round(s.Fps) + " FPS)."); return; }
        if (s.Minutes >= 3) { n.No.Add(cur.Name); strike(cur.Name, false); set(from, "", "Back to " + from + ": " + cur.Name + " used more power for no real gain."); return; }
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

    Func<int, int, bool, Mode> find = delegate(int c, int g, bool higher) { Mode best = null; foreach (Mode m in modes) if (m.Gpu == g && (m.Cpu == c || higher && m.Cpu > c && m.Cpu < 3) && (best == null || m.Cpu < best.Cpu)) best = m; return best != null && !st.Locks.Contains(best.Name) && !n.No.Contains(best.Name) ? best : null; };
    Mode to = null; string why = ""; Stats a = null;
    // held back right now?
    Stats two = Sum(last(2.6), screen), four = Sum(last(5), screen);
    if (two.Minutes >= 2 && !two.AtCap && !two.Over && cur.Gpu < 2 && two.Pinned >= 0.6) { to = find(cur.Cpu, 2, true); a = two; why = "the GPU was stuck at its power limit"; }
    else if (four.Minutes >= 4 && !four.Known && !four.Over && !(four.Intel && four.AtCap) && cur.Cpu < 2 && four.GpuUse < 80 && four.Pinned < 0.15 && four.Hot < 0.3) { to = find(cur.Cpu + 1, cur.Gpu, false); a = four; why = four.Intel ? "it runs on the Intel graphics, which share the processor's power" : "the GPU was only " + Math.Round(four.GpuUse) + "% busy, so the CPU was holding it back"; }
    else if (four.Minutes >= 4 && !four.AtCap && !four.Over && !four.Intel && cur.Cpu == 2 && four.Held >= 0.6 && four.GpuUse < 85 && four.Pinned < 0.15 && four.Hot < 0.2) {      // already on high, and the processor itself says its power limit holds it
      foreach (Mode m in modes) if (m.Cpu == 3 && m.Gpu >= cur.Gpu && (to == null || m.Gpu < to.Gpu) && !st.Locks.Contains(m.Name) && !n.No.Contains(m.Name)) to = m; a = four; why = "the processor was held back by its power limit and the GPU was only " + Math.Round(four.GpuUse) + "% busy"; }
    else if (four.Minutes >= 4 && cur.Cpu == 3 && four.Hot >= 0.3) {                                                            // a hotter area, a warmer room
      Mode cool = null; foreach (Mode m in modes) if (m.Cpu == 2 && (cool == null || Math.Abs(m.Gpu - cur.Gpu) < Math.Abs(cool.Gpu - cur.Gpu))) cool = m;
      if (cool != null) { if (!st.Locks.Contains(cur.Name)) st.Locks.Add(cur.Name); set(cool.Name, "", "Back to " + cool.Name + ": " + cur.Name + " got the processor to 95 \u00B0C or more."); return; } }
    if (to != null) { n.Other = cur.Name; n.Fps = a.Fps; n.Stutter = a.Stutter; n.CpuW = a.CpuW; Note("  " + a); set(to.Name, "up", "Trying " + to.Name + " instead of " + cur.Name + ": " + why + "."); return; }
    // room to spare for 10 minutes straight, in every minute of it?
    List<Reading> ten = Played(last(30), 10.2); Stats t = Sum(ten, screen); if (t.Minutes < 10) return;
    double topW = 0, topCpu = 0; bool capped = t.AtCap, gpuBound = cur.Gpu == 2 && t.Pinned >= 0.6; int part = Math.Max(20, ten.Count / 10);
    for (int i = 0; i + part <= ten.Count; i += part) { Stats m = Sum(ten.GetRange(i, part), screen); topW = Math.Max(topW, m.GpuW); topCpu = Math.Max(topCpu, m.CpuUse); if (m.Fps < t.Fps * 0.97) capped = false; }
    if (cur.Gpu > 0 && topW <= Watts("low", 110) - 10) { to = find(cur.Cpu, 0, false); why = t.Intel ? "it runs on the Intel graphics, so the RTX isn't used" : "the GPU never needed more than " + Math.Round(topW) + " W"; }
    if (to == null && cur.Cpu > 0 && t.CpuUse <= 50 && topCpu <= 58 && (capped || gpuBound)) { to = find(cur.Cpu - 1, cur.Gpu, false); why = "the CPU was only " + Math.Round(t.CpuUse) + "% busy for 10 minutes" + (capped ? " at a steady " + Math.Round(t.Fps) + " FPS" : " and the GPU was the limit"); }
    if (to != null) { n.Other = cur.Name; n.Fps = t.Fps; n.Stutter = t.Stutter; Note("  " + t); set(to.Name, "down", "Trying " + to.Name + " instead of " + cur.Name + ": " + why + "."); return; }
    if (st.Final) return; double quiet = Sum(all, screen).Minutes;
    if (st.Quiet + quiet < FinalMinutes && st.Quiet + (now - n.Since).TotalMinutes >= FinalMinutes && (now.Minute % 5 == 0 || shot != null)) {      // "all" only reaches back about 15 minutes: now and then, count the whole session
      DateTime n2; string s2; List<Reading> whole = Read(csv, game, cur, long.MaxValue / 2, out n2, out s2); whole.RemoveAll(delegate(Reading r) { return r.T < settled; }); if (s2 == screen) quiet = Sum(whole, screen).Minutes; }
    if (st.Quiet + quiet >= FinalMinutes) { st.Final = true; st.Said = "Settled: " + cur.Name + " suits this game. Still watching."; WriteLearned(st); Note("tuning: " + game + ": " + st.Said); }
  }
  // Only what is obvious even at the battery's power limit; see the top of this file.
  static void OnBattery(string csv, string game, Mode cur, List<Mode> modes, Now n, Learned st) {
    if (n.Kind != "" || n.No.Contains("!battery")) return; DateTime now; string screen; List<Reading> all = Read(csv, game, cur, 700000, out now, out screen, true); DateTime settled = n.Since == DateTime.MinValue ? n.Since : n.Since.AddSeconds(15);
    Func<double, List<Reading>> last = delegate(double min) { DateTime from = now.AddMinutes(-min); return all.FindAll(delegate(Reading r) { return r.T >= from && r.T >= settled; }); };
    Func<int, int, bool, Mode> find = delegate(int c, int g, bool higher) { Mode best = null; foreach (Mode m in modes) if (m.Gpu == g && (m.Cpu == c || higher && m.Cpu > c && m.Cpu < 3) && (best == null || m.Cpu < best.Cpu)) best = m; return best != null && !st.Locks.Contains(best.Name) && !n.No.Contains(best.Name) ? best : null; };
    double hz = Num(Regex.Match(screen, @"@(\d+)$").Groups[1].Value), goal = hz > 0 ? Math.Min(hz, 60) : 60; Mode to = null; string why = ""; Stats a = Sum(last(5), screen);
    if (a.Minutes >= 4 && !a.AtCap && !a.Intel) {
      if (cur.Gpu < 2 && a.GpuUse >= 90 && a.Fps < goal * 0.4) { to = find(cur.Cpu, 2, true); why = "only " + Math.Round(a.Fps) + " FPS with the GPU flat out, so " + cur.Name + " won't be enough plugged in either"; }      // 110 W gives about twice the FPS of 40 W: still short of the goal
      else if (cur.Cpu < 2 && a.GpuUse < 60 && a.Hot < 0.3 && a.Fps < goal * 0.6) { to = find(cur.Cpu + 1, cur.Gpu, false); why = "only " + Math.Round(a.Fps) + " FPS with the GPU " + Math.Round(a.GpuUse) + "% busy, so the CPU was holding it back"; }
    }
    if (to == null && !st.Final && (st.Screen == "" || st.Screen == screen)) {
      List<Reading> ten = Played(last(30), 10.2); a = Sum(ten, screen); if (a.Minutes < 10 || !a.Known || a.Fps < goal * 0.94) return; double topW = 0, topCpu = 0, topCpuW = 0, topUse = 0; int part = Math.Max(20, ten.Count / 10);
      for (int i = 0; i + part <= ten.Count; i += part) { Stats m = Sum(ten.GetRange(i, part), screen); if (m.Fps < a.Fps * 0.97) return; topW = Math.Max(topW, m.GpuW); topUse = Math.Max(topUse, m.GpuUse); topCpu = Math.Max(topCpu, m.CpuUse); topCpuW = Math.Max(topCpuW, m.CpuW); }
      if (cur.Gpu > 0 && topW <= 30 && topUse <= 75) { to = find(cur.Cpu, 0, false); why = a.Intel ? "it runs on the Intel graphics, so the RTX isn't used" : "a steady " + Math.Round(a.Fps) + " FPS with the GPU at " + Math.Round(topW) + " W or less"; }
      if (to == null && cur.Cpu > 0 && topCpu <= 30 && topCpuW <= 25) { to = find(cur.Cpu - 1, cur.Gpu, false); why = "a steady " + Math.Round(a.Fps) + " FPS with the CPU at " + Math.Round(topCpu) + "% and " + Math.Round(topCpuW) + " W or less"; }
    }
    if (to == null) return; Mode c2; string l2; LevelModes(game, out c2, out l2); if (!Same(l2, cur.Name)) return;                  // picked by hand this very moment
    string said = "On battery: " + to.Name + " instead of " + cur.Name + ": " + why + "."; Save(game, to.Name, false); n.Expect = to.Name; n.Since = now; n.No.Add("!battery"); st.LastSet = to.Name; st.Said = said; st.Quiet = 0; st.Final = false; WriteLearned(st); WriteNow(n); Note("  " + a); Note("tuning: " + game + ": " + said);
  }
  const double OtherBusy = 10;                                                                                                    // % of the whole processor, or of the RTX, used by everything but the game
  // ---- another program squeezes the game: extra power for now (squeezed.txt; Watcher.ps1 sets the levels) ----
  class Lifted { public string Game = "", Who = ""; public int Cpu, Gpu; public DateTime Since; }
  static string LiftFile { get { return Path.Combine(Dir, "squeezed.txt"); } }
  static Lifted ReadLift() { try { string[] p = ReadShared(LiftFile).TrimEnd('\r', '\n').Split('\t'); if (p.Length == 5) return new Lifted { Game = p[0], Cpu = Array.IndexOf(Levels, p[1]), Gpu = Array.IndexOf(Levels, p[2]), Since = new DateTime(long.Parse(p[3])), Who = p[4] }; } catch { } return null; }
  static string LiftNow(string game) { Lifted l = game == "" ? null : ReadLift(); return l == null || !Same(l.Game, game) ? null : "Another program is slowing the game down (" + l.Who + "), so it runs at CPU " + Levels[l.Cpu] + ", GPU " + Levels[l.Gpu] + " until that is done. The game's own mode stays as it is."; }
  static void DropLift() { try { if (File.Exists(LiftFile)) File.Delete(LiftFile); } catch { } }
  class Tick { public DateTime T; public double Fps, Use, W, Limit, Cpu, Gpu; public bool Play, Mine; public string TopCpu, TopGpu; }
  static void Squeeze(string csv, string game, Mode cur) {
    Lifted l = ReadLift(); if (l != null && (!Same(l.Game, game) || !OnAC || l.Cpu <= cur.Cpu && l.Gpu <= cur.Gpu)) { DropLift(); l = null; } if (!OnAC) return;
    List<string> cols; List<string> rows = TailRows(csv, 700000, out cols); int kc = cols.IndexOf("other_cpu_pct"), kg = cols.IndexOf("other_gpu_pct"); if (kc < 0 || kg < 0) return;
    List<Tick> all = new List<Tick>(); string screen = null; Func<string, int> at = cols.IndexOf; int kt = at("time"), kk = at("game_key"), ks = at("screen"), kf = at("fps"), ku = at("gpu_util_pct"), kw = at("gpu_power_w"), kl = at("gpu_power_limit_w"), ki = at("input_age_s"), kb = at("label"), km = at("razer_mode"), c1 = at("top_other_cpu"), g1 = at("top_other_gpu");
    for (int i = rows.Count - 1; i >= 0; i--) { List<string> v = CsvLine(rows[i]); DateTime t; if (v.Count != cols.Count || !DateTime.TryParse(v[kt], CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue; if (!Same(v[kk], game) || !Regex.IsMatch(v[kb], "^(stock)?$", RegexOptions.IgnoreCase)) break; if (all.Count > 0 && (all[0].T - t).TotalMinutes > 30) break; if (screen == null) screen = v[ks];
      double age = Num(v[ki]); all.Add(new Tick { T = t, Fps = Num(v[kf]), Use = Num(v[ku]), W = Num(v[kw]), Limit = Num(v[kl]), Cpu = Num(v[kc]), Gpu = Num(v[kg]), TopCpu = v[c1], TopGpu = v[g1], Mine = Same(v[km], "Custom CPU " + Levels[cur.Cpu] + " GPU " + Levels[cur.Gpu]), Play = v[ks] == screen && Num(v[kf]) > 0 && !(age >= 900) }); }
    if (all.Count == 0) return; DateTime now = all[0].T; Func<List<Tick>, Converter<Tick, double>, double> mid = delegate(List<Tick> x, Converter<Tick, double> f) { return Pct(x.ConvertAll(f), 0.5); };
    if (l != null) { List<Tick> q = all.FindAll(delegate(Tick x) { return (now - x.T).TotalSeconds <= 150; });
      if ((now - l.Since).TotalSeconds >= 150 && q.FindAll(delegate(Tick x) { return x.Cpu <= OtherBusy && !(x.Gpu > OtherBusy); }).Count >= q.Count * 0.85) { DropLift(); Note("squeezed: " + game + ": quiet again, back to " + cur.Name + "."); return; }
      if ((now - l.Since).TotalSeconds < 38) return; }                                                                         // give the last step time to show
    List<Tick> r = all.FindAll(delegate(Tick x) { return x.Play && (now - x.T).TotalSeconds <= 25; }); if (r.Count < 8) return;
    double oc = mid(r, delegate(Tick x) { return x.Cpu; }), og = mid(r, delegate(Tick x) { return x.Gpu; }), fps = mid(r, delegate(Tick x) { return x.Fps; }), use = mid(r, delegate(Tick x) { return x.Use; }); if (oc <= OtherBusy && og <= OtherBusy) return;
    List<Tick> b = all.FindAll(delegate(Tick x) { return x.Play && x.Mine && (now - x.T).TotalSeconds > 25 && x.Cpu <= OtherBusy && !(x.Gpu > OtherBusy); }); bool known = b.Count >= 40; double was = mid(b, delegate(Tick x) { return x.Fps; }), wasUse = mid(b, delegate(Tick x) { return x.Use; });
    double hz = Num(Regex.Match(screen, @"@(\d+)$").Groups[1].Value); bool cap = hz > 0 && fps >= hz * 0.94; foreach (double c in new double[] { 30, 40, 60, 72, 90, 100, 120, 144, 165, 240 }) if (Math.Abs(fps - c) <= c * 0.025) cap = true;
    bool pinned = r.FindAll(delegate(Tick x) { return x.Limit > 0 && x.W >= x.Limit - 6; }).Count >= r.Count * 0.5, intel = use < 3; if (known ? fps >= was * 0.93 : cap) return;                                                         // no FPS lost
    int cpu = l == null ? cur.Cpu : Math.Max(cur.Cpu, l.Cpu), gpu = l == null ? cur.Gpu : Math.Max(cur.Gpu, l.Gpu); string who = "";
    if (og > OtherBusy) { if (!pinned || gpu >= 2) return; gpu++; who = r[0].TopGpu + " of the RTX"; }                                       // the RTX is shared: only its power limit can be raised
    else { if (cpu >= 2 || !intel && (pinned || use >= 92 || known && use > wasUse - 4) || !known && (oc <= 20 || l != null)) return; cpu++; who = r[0].TopCpu + " of the processor"; }     // a full or unchanged RTX: the scene got heavier, not the processor busier
    File.WriteAllText(LiftFile, string.Join("\t", new string[] { game, Levels[cpu], Levels[gpu], now.Ticks.ToString(), who }));
    Note("squeezed: " + game + ": " + Math.Round(fps) + " FPS" + (known ? " instead of " + Math.Round(was) : "") + " while other programs use " + Math.Round(oc) + "% of the processor and " + Math.Round(og) + "% of the RTX (most: " + who + "). For now: CPU " + Levels[cpu] + ", GPU " + Levels[gpu] + ".");
  }
  const double FinalMinutes = 45;
  static void Restart(Learned l) {      // picked by hand, or "Tune again": what was learned on every screen goes
    try { List<Learned> all = ReadLearned(); if (all.RemoveAll(delegate(Learned x) { return Same(x.Game, l.Game) && x.Screen != l.Screen; }) > 0) WriteAll(all); } catch (Exception e) { Log(e); }
    l.LastSet = ""; l.Final = false; l.Quiet = 0; l.Locks.Clear(); }
  static string LastTime(string csv) { try { using (FileStream f = new FileStream(csv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { byte[] b = new byte[2048]; f.Position = Math.Max(0, f.Length - 2048); int n = f.Read(b, 0, b.Length); string[] l = Encoding.UTF8.GetString(b, 0, n).TrimEnd('\r', '\n').Split('\n'); return l[l.Length - 1].Split(',')[0]; } } catch { return ""; } }

  // the game closed
  static string Learn(string csv, string game) {
    DropLift();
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
