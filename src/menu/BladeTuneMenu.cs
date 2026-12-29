// BladeTuneMenu.cs  -  "BladeTune Menu.exe": opens or closes BladeTune's mode menu. Meant for a keyboard program such as Razer Synapse
// (Launch > Launch Program), so the game does not get a key press. It only tells the BladeTune in its own folder and ends.
using System; using System.Diagnostics; using System.IO; using System.Threading;
static class BladeTuneMenu {
  static int Main() {
    string dir = AppDomain.CurrentDomain.BaseDirectory, here = Math.Abs(dir.ToLowerInvariant().GetHashCode()).ToString(); EventWaitHandle there;
    if (EventWaitHandle.TryOpenExisting(@"Local\BladeTuneMenu" + here, out there)) { there.Set(); return 0; }
    string app = Path.Combine(dir, "BladeTune.exe"); if (!File.Exists(app)) return 1;
    Process.Start(new ProcessStartInfo(app, "-menu") { UseShellExecute = false, WorkingDirectory = dir }); return 0;   // BladeTune is not running: just the menu
  }
}
