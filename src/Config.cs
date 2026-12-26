// Config.cs  -  part of BladeTune.exe: reads config.json next to the program. A missing file or value falls back to a default.
using System; using System.Collections.Generic; using System.IO;
static partial class GameMode {
  static Dictionary<string, object> config;
  static object Raw(string name) {
    if (config == null) {
      try { config = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json"))) as Dictionary<string, object>; } catch (Exception e) { if (!(e is FileNotFoundException)) Log(e); }
      if (config == null) config = new Dictionary<string, object>();
    }
    object v; return config.TryGetValue(name, out v) ? v : null;
  }
  static string Setting(string name, string fallback) { string s = Raw(name) as string; return string.IsNullOrEmpty(s) ? fallback : s.Trim(); }
  // what the GPU may draw at each level ("gpuWatts" in config.json)
  static double Watts(string level, double fallback) {
    Dictionary<string, object> w = Raw("gpuWatts") as Dictionary<string, object>; object v; if (w == null || !w.TryGetValue(level, out v)) return fallback;
    try { double d = Convert.ToDouble(v); return d > 0 ? d : fallback; } catch { return fallback; }
  }
}
