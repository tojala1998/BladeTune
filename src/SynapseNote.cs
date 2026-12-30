// SynapseNote.cs  -  part of BladeTune.exe: closes Synapse's "Screen Refresh Rate" message while the laptop's own screen is off.
//   Synapse shows it whenever the charger goes in or out, also when only a TV or monitor is in use, where the message says nothing useful.
//   Synapse sets the screen's rate at the same moment, and its main log says so right away (the log that names the message is written up to
//   10 seconds late). A message without that line stays, and so does one that comes later.
//   Files: synapse-note-off = leave Synapse's message alone.
using System; using System.Collections.Generic; using System.Diagnostics; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Threading; using System.Windows.Threading;

static partial class GameMode {
  delegate void NoteProc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
  [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr mod, NoteProc p, int pid, uint tid, uint flags);
  [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string title);
  [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] static extern int NoteOwner(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
  [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out int paths, out int modes);
  [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref int paths, byte[] p, ref int modes, byte[] m, IntPtr topology);

  // is the laptop's own screen part of the picture? null = Windows doesn't say
  static bool? OwnScreen() {
    int n, m; if (GetDisplayConfigBufferSizes(2, out n, out m) != 0 || n == 0) return null; byte[] p = new byte[n * 72], q = new byte[m * 64]; if (QueryDisplayConfig(2, ref n, p, ref m, q, IntPtr.Zero) != 0 || n == 0) return null;
    for (int i = 0; i < n; i++) { uint how = BitConverter.ToUInt32(p, i * 72 + 36); if (how == 0x80000000 || how == 6 || how == 11 || how == 13) return true; } return false;      // how it is connected: built in, LVDS, or the DisplayPort and UDI kinds for built-in screens
  }
  static string noteLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Razer\RazerAppEngine\User Data\Logs\main.log");
  static string noteApp = "RazerAppEngine"; static Func<bool?> noteScreen = OwnScreen;

  // the log stays open: opening it right after Synapse wrote to it can take a tenth of a second. Synapse may still rename or replace it; then the new one is opened.
  static FileStream noteFile; static readonly object noteLock = new object();
  static void OpenNoteLog() {
    lock (noteLock) try { FileInfo f = new FileInfo(noteLog); if (noteFile != null && f.Exists && f.Length >= noteFile.Length) return; if (noteFile != null) noteFile.Dispose(); noteFile = null; if (f.Exists) noteFile = new FileStream(noteLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1); } catch (IOException) { } catch (UnauthorizedAccessException) { }
  }
  // did Synapse set the screen's rate when this message appeared?
  static bool RateSet(DateTime shown) {
    byte[] b = new byte[32768]; int n = 0, k; lock (noteLock) { if (noteFile == null) return false; noteFile.Seek(-Math.Min(noteFile.Length, b.Length), SeekOrigin.End); while (n < b.Length && (k = noteFile.Read(b, n, b.Length - n)) > 0) n += k; }
    string text = Encoding.ASCII.GetString(b, 0, n); const string Set = "arg.action: SetScreenRefreshRate";
    for (int at = text.LastIndexOf(Set, StringComparison.Ordinal); at > 0; at = text.LastIndexOf(Set, at - 1, StringComparison.Ordinal)) {      // from the newest line back
      int line = text.LastIndexOf('\n', at) + 1; DateTime t; if (at - line < 23 || !DateTime.TryParseExact(text.Substring(line, 23), "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) continue;
      double ms = (t - shown).TotalMilliseconds; if (ms > -150 && ms < 500) return true; if (ms <= -150) return false;
    }
    return false;
  }
  static void NoteShown(IntPtr h, DateTime shown) {
    Thread.CurrentThread.Priority = ThreadPriority.Highest; if (Has("synapse-note-off") || noteScreen() != false) return; Stopwatch w = Stopwatch.StartNew();
    while (w.ElapsedMilliseconds < 700) { bool rate = false; try { rate = RateSet(shown); } catch (IOException) { } if (rate) { ShowWindowAsync(h, 0); WatchLog("closed Synapse's screen rate message after " + w.ElapsedMilliseconds + " ms: the laptop's screen is off"); return; } Thread.Sleep(5); }
    WatchLog("a Synapse message without a screen rate change: left alone");
  }
  static NoteProc noteProc; static IntPtr noteHook; static int notePid; static bool noteWarm;
  static void NoteWatch() {      // looks every 5 s whether Synapse is (still) there; its message itself is reported by Windows
    noteProc = delegate(IntPtr k, uint ev, IntPtr h, int obj, int child, uint thread, uint time) { if (obj == 0 && child == 0 && h != IntPtr.Zero && h == FindWindowW(null, "Notification-manager")) { DateTime now = DateTime.Now; Background(delegate { NoteShown(h, now); }); } };
    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; EventHandler look = delegate {
      try {
        int pid = 0; IntPtr h = FindWindowW(null, "Notification-manager"); if (h != IntPtr.Zero) NoteOwner(h, out pid); if (pid != notePid) {
        if (noteHook != IntPtr.Zero) UnhookWinEvent(noteHook); noteHook = IntPtr.Zero; notePid = pid; if (pid != 0)
        using (Process p = Process.GetProcessById(pid)) if (p.ProcessName.Equals(noteApp, StringComparison.OrdinalIgnoreCase)) noteHook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, noteProc, pid, 0, 0); }
      } catch (ArgumentException) { notePid = 0; } catch (Exception e) { Log(e); }
      Background(delegate { OpenNoteLog(); if (!noteWarm) { noteWarm = true; noteScreen(); RateSet(DateTime.Now); } });      // once now, so the first real one is quick
    }; t.Tick += look; look(null, null); t.Start();
  }
}
