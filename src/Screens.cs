// Screens.cs  -  part of BladeTune.exe: every screen has its own modes, because the same game needs something else at 1440p 165 Hz than at 4K 60 Hz.
//   The main screen decides, by its model: two monitors of the same model on a dock are one entry, and it doesn't matter which port or cable is used. The laptop's own screen is "laptop".
//   game-profiles.txt and the files below always hold what counts right now. When the main screen changes, they are put away in screens\<model>\ and that screen's own come back:
//     games.txt = the mode of every game there, game-learned.txt and game-played.txt = what autotune learned there and its first hour, game-suggestions.txt = Claude's notes.
//   On a screen that is new, every game starts with the mode it had last. "Not a game" and locked games count everywhere.
//   screen-now.txt = whose modes are in use. screens\names.txt = "model = name" for nicer names; screens with the same name there share one set. screens-off = one set of modes for all screens.
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Text.RegularExpressions; using System.Threading; using System.Windows.Threading;

static partial class GameMode {
  [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);
  class MainScreen { public string Id = "", Model = ""; public int W, H; public double Hz; }
  // the screen at position 0,0; if it is mirrored, the one outside the laptop. null = Windows doesn't say (it is just switching)
  static MainScreen FindMain() {
    int n, m; if (GetDisplayConfigBufferSizes(2, out n, out m) != 0 || n == 0) return null; byte[] p = new byte[n * 72], q = new byte[m * 64]; if (QueryDisplayConfig(2, ref n, p, ref m, q, IntPtr.Zero) != 0) return null; MainScreen best = null;
    for (int i = 0; i < n; i++) { int o = i * 72, k = BitConverter.ToInt32(p, o + 12); if (k < 0 || k >= m) continue; k *= 64; if (BitConverter.ToInt32(q, k) != 1 || BitConverter.ToInt32(q, k + 28) != 0 || BitConverter.ToInt32(q, k + 32) != 0) continue;
      MainScreen s = new MainScreen { W = BitConverter.ToInt32(q, k + 16), H = BitConverter.ToInt32(q, k + 20) }; uint up = BitConverter.ToUInt32(p, o + 48), down = BitConverter.ToUInt32(p, o + 52), how = BitConverter.ToUInt32(p, o + 36); if (down > 0) s.Hz = Math.Round(up / (double)down);
      if (how == 0x80000000 || how == 6 || how == 11 || how == 13) { s.Id = "laptop"; if (best == null) best = s; continue; }
      byte[] t = new byte[420]; t[0] = 2; BitConverter.GetBytes(420).CopyTo(t, 4); Array.Copy(p, o + 20, t, 8, 12); if (DisplayConfigGetDeviceInfo(t) != 0) return null;
      s.Model = Encoding.Unicode.GetString(t, 36, 128).Split('\0')[0].Trim(); string id = Regex.Match(Encoding.Unicode.GetString(t, 164, 256), @"#([^#]+)#").Groups[1].Value; s.Id = Regex.Replace(id, @"[^\w-]", "_"); if (s.Id == "") return null; best = s; }
    return best;
  }
  static Func<MainScreen> mainNow = FindMain;
  static string ScreensDir { get { return Path.Combine(Dir, "screens"); } }
  static string ScreenNow { get { return ReadOr(F("screen-now.txt"), "").Trim('\uFEFF', '\r', '\n', ' '); } }
  static readonly string[] OwnFiles = { "game-learned.txt", "game-played.txt", "game-suggestions.txt" };
  // "" = one set for all
  static string ScreenName() {
    string id = Has("screens-off") ? "" : ScreenNow; if (id == "") return ""; try { foreach (string l in ReadOr(Path.Combine(ScreensDir, "names.txt"), "").Split('\n')) { int e = l.IndexOf('='); if (e > 0 && Same(l.Substring(0, e).Trim('\uFEFF', ' '), id) && l.Substring(e + 1).Trim() != "") return l.Substring(e + 1).Trim(); } } catch { }
    return id == "laptop" ? "Laptop screen" : id; }
  // screens with the same name share the set of the first one
  static string Shared(string id) {
    string name = null; List<string[]> all = new List<string[]>(); foreach (string l in ReadOr(Path.Combine(ScreensDir, "names.txt"), "").Split('\n')) { int e = l.IndexOf('='); if (e > 0) all.Add(new string[] { l.Substring(0, e).Trim('\uFEFF', ' '), l.Substring(e + 1).Trim() }); }
    foreach (string[] x in all) if (Same(x[0], id)) name = x[1]; if (string.IsNullOrEmpty(name)) return id; foreach (string[] x in all) if (Same(x[1], name)) return x[0]; return id; }
  static void NameScreen(MainScreen s) {      // the model's own name, once; it can be changed in the file
    string f = Path.Combine(ScreensDir, "names.txt"), all = ReadOr(f, ""); if (s.Id == "laptop" || s.Model == "" || Regex.IsMatch(all, @"(?im)^\s*" + Regex.Escape(s.Id) + @"\s*=")) return; Directory.CreateDirectory(ScreensDir); File.AppendAllText(f, (all == "" || all.EndsWith("\n") ? "" : "\r\n") + s.Id + " = " + s.Model + "\r\n", new UTF8Encoding(false)); }

  static Dictionary<string, string> ReadPicks(string file) { Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); if (File.Exists(file)) foreach (string l in ReadShared(file).Split('\n')) { string[] p = l.Trim('\uFEFF', '\r').Split('\t'); if (p.Length == 2) r[p[0]] = p[1]; } return r; }
  // the modes in the list as they are now
  static Dictionary<string, string> Picks() { Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); foreach (string[] g in GameList()) if (!Same(g[1], "ignore")) r[g[0]] = g[1]; return r; }
  static int PutPicks(Dictionary<string, string> want) {      // changes only the games' modes; comments, order and everything else stay
    List<string> known = new List<string> { "Balanced", "Silent" }; foreach (ModeDef d in Defs()) known.Add(d.Name); List<string> lines = new List<string>(Regex.Split(File.ReadAllText(List), "\r?\n")); string section = ""; int n = 0;
    for (int i = 0; i < lines.Count; i++) { Match m = Regex.Match(lines[i], @"^\s*\[(\w+)\]\s*$"); if (m.Success) { section = m.Groups[1].Value.ToLower(); continue; } if (section != "games" || lines[i].TrimStart().StartsWith("#")) continue;
      m = Regex.Match(lines[i], @"^\s*(.+?)\s*=\s*([^=]+?)\s*$"); string to; if (!m.Success || Same(m.Groups[2].Value, "ignore") || !want.TryGetValue(m.Groups[1].Value, out to) || Same(to, m.Groups[2].Value) || !known.Exists(delegate(string x) { return Same(x, to); })) continue; lines[i] = m.Groups[1].Value.PadRight(40) + " = " + to; n++; }
    if (n == 0) return 0; File.Copy(List, List + ".bak", true); File.WriteAllText(List, string.Join("\r\n", lines.ToArray()).TrimEnd() + "\r\n", new UTF8Encoding(false)); return n; }

  static void SwapTo(string id) {
    string old = ScreenNow, pending = Path.Combine(ScreensDir, "changing-to.txt");
    if (!File.Exists(pending)) {                                                                 // put the old screen's away. An unfinished try is undone first: it says nothing about the other screen
      Leftover(); string dir = Path.Combine(ScreensDir, old); Directory.CreateDirectory(dir); List<string> l = new List<string>(); foreach (KeyValuePair<string, string> g in Picks()) l.Add(g.Key + "\t" + g.Value); File.WriteAllLines(Path.Combine(dir, "games.txt"), l.ToArray());
      foreach (string f in OwnFiles) { if (File.Exists(F(f))) File.Copy(F(f), Path.Combine(dir, f), true); else File.Delete(Path.Combine(dir, f)); }
      File.WriteAllText(pending, id); }                                                          // from here on it can be repeated, should the PC go off in the middle
    string mine = Path.Combine(ScreensDir, id); bool seen = Directory.Exists(mine) && File.Exists(Path.Combine(mine, "games.txt")); File.Delete(NowFile);
    foreach (string f in OwnFiles) { string from = Path.Combine(mine, f); if (seen && File.Exists(from)) File.Copy(from, F(f), true); else if (seen || f != "game-suggestions.txt") File.Delete(F(f)); }
    int n = seen ? PutPicks(ReadPicks(Path.Combine(mine, "games.txt"))) : 0; File.WriteAllText(F("screen-now.txt"), id); File.Delete(pending);
    Note("screen: now " + ScreenName() + (seen ? ": its own modes are back, " + n + " of them different" : ": new, every game starts with the mode it had") + ".");
  }
  // true = done, or nothing to do
  static bool UseScreen(MainScreen s) {
    using (Mutex one = new Mutex(false, @"Local\BladeTuneTune")) using (Mutex two = new Mutex(false, @"Local\BladeTuneSuggest")) { bool a = false, b = false;
      try { try { a = one.WaitOne(3000); } catch (AbandonedMutexException) { a = true; } if (!a) return false; try { b = two.WaitOne(3000); } catch (AbandonedMutexException) { b = true; } if (!b) return false;
        NameScreen(s); string pending = ReadOr(Path.Combine(ScreensDir, "changing-to.txt"), "").Trim(); if (pending != "") SwapTo(pending);
        string old = ScreenNow; string id = Shared(s.Id); if (old == "") { File.WriteAllText(F("screen-now.txt"), id); Note("screen: " + ScreenName() + ". The modes so far count for it; other screens get their own."); } else if (!Same(old, id)) SwapTo(id); return true; }
      finally { if (b) two.ReleaseMutex(); if (a) one.ReleaseMutex(); } }
  }
  static void ScreenWatch() {      // every 2 s; a screen counts once it was the main one for 6 s, because docking and waking up shuffle them for a moment
    string last = ""; DateTime since = DateTime.MinValue; bool busy = false; DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    t.Tick += delegate { if (busy || Has("screens-off")) return; MainScreen s = null; try { s = mainNow(); } catch (Exception e) { Log(e); } if (s == null) { last = ""; return; }
      if (s.Id != last) { last = s.Id; since = DateTime.Now; return; } if ((DateTime.Now - since).TotalSeconds < 6 || Same(ScreenNow, Shared(s.Id)) && !File.Exists(Path.Combine(ScreensDir, "changing-to.txt"))) return;
      busy = true; ThreadPool.QueueUserWorkItem(delegate { try { UseScreen(s); } catch (Exception e) { Log(e); } finally { busy = false; } }); }; t.Start();
  }
  // for the question to Claude: the screen in use, by its size only
  static string ScreenAsk() { MainScreen s = null; try { s = mainNow(); } catch { } return s == null || s.W == 0 ? null : "I play on a screen with " + s.W + "x" + s.H + (s.Hz > 0 ? " at " + s.Hz.ToString(CultureInfo.InvariantCulture) + " Hz" : "") + "."; }
}
