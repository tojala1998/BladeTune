// SynapseNote.cs  -  part of BladeTune.exe: closes Synapse's "Screen Refresh Rate" message while the laptop's own screen is off.
//   Synapse shows it whenever the charger goes in or out, also when only a TV or monitor is in use, where the message says nothing useful.
//   Synapse writes to its log which message it is about to show. Only that one is closed; if the log doesn't say, nothing is.
//   Files: synapse-note-off = leave Synapse's message alone.
using System; using System.Collections.Generic; using System.Diagnostics; using System.Globalization; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Text.RegularExpressions; using System.Threading; using System.Windows.Threading;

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
  static string noteLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Razer\RazerAppEngine\User Data\Logs\notification-manager.log");
  static string noteApp = "RazerAppEngine"; static Func<bool?> noteScreen = OwnScreen;

  // the messages Synapse announced in the last two seconds: true = only the screen rate, false = another one too, null = none
  static bool? OnlyRate(string log, DateTime now) {
    string text; using (FileStream s = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { s.Seek(-Math.Min(s.Length, 32768), SeekOrigin.End); using (StreamReader r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd(); }
    bool? only = null;
    foreach (Match m in Regex.Matches(text, @"^\[(\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\.\d{3})\] info: showNotification (\S+)", RegexOptions.Multiline)) {
      DateTime t; if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy/MM/dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) || Math.Abs((now - t).TotalSeconds) > 2) continue;
      if (m.Groups[2].Value != "switch-screen-refresh-rate") return false; only = true;
    }
    return only;
  }
  static void NoteShown(IntPtr h) {
    if (Has("synapse-note-off") || noteScreen() != false) return; DateTime now = DateTime.Now;
    for (int i = 0; i < 15; i++) { bool? only = null; try { only = OnlyRate(noteLog, now); } catch (IOException) { } if (only == true) ShowWindowAsync(h, 0); if (only != null) return; Thread.Sleep(20); }
  }
  static NoteProc noteProc; static IntPtr noteHook; static int notePid;
  static void NoteWatch() {      // looks every 5 s whether Synapse is (still) there; its message itself is reported by Windows
    noteProc = delegate(IntPtr k, uint ev, IntPtr h, int obj, int child, uint thread, uint time) { if (obj == 0 && child == 0 && h != IntPtr.Zero && h == FindWindowW(null, "Notification-manager")) Background(delegate { NoteShown(h); }); };
    DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) }; EventHandler look = delegate {
      try {
        int pid = 0; IntPtr h = FindWindowW(null, "Notification-manager"); if (h != IntPtr.Zero) NoteOwner(h, out pid); if (pid == notePid) return;
        if (noteHook != IntPtr.Zero) UnhookWinEvent(noteHook); noteHook = IntPtr.Zero; notePid = pid; if (pid == 0) return;
        using (Process p = Process.GetProcessById(pid)) if (p.ProcessName.Equals(noteApp, StringComparison.OrdinalIgnoreCase)) noteHook = SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, noteProc, pid, 0, 0);
      } catch (ArgumentException) { notePid = 0; } catch (Exception e) { Log(e); }
    }; t.Tick += look; look(null, null); t.Start();
  }
}
