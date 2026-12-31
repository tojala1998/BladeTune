// Talks to the laptop's own controller (the EC) over its USB HID control interface: 90-byte feature reports, the same protocol bhelper uses.
// Command numbers: razer-ctl by Tarek Dakhran and sqmagellan (MIT), measured there on this model (Blade 16 2023, PID 029F).
// Ask() only ever sends commands whose number has the 0x80 bit set: those read. Tell() is the one place that writes, and only the commands listed in it.
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Threading;
static class Ec {
  [StructLayout(LayoutKind.Sequential)] struct IfData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
  [StructLayout(LayoutKind.Sequential)] struct Attr { public int Size; public ushort Vid, Pid, Ver; }
  [StructLayout(LayoutKind.Sequential)] struct Caps { public ushort Usage, UsagePage, InLen, OutLen, FeatureLen; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest; }
  [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
  [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, ref Attr a);
  [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr d);
  [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr d);
  [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr d, out Caps c);
  [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetFeature(IntPtr h, byte[] b, int n);
  [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(IntPtr h, byte[] b, int n);
  [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr w, int f);
  [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref IfData r);
  [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref IfData r, IntPtr p, int n, out int need, IntPtr d);
  [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string p, uint a, uint s, IntPtr sec, uint c, uint f, IntPtr t);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  static readonly IntPtr None = new IntPtr(-1);
  static readonly object gate = new object(); static string path; static readonly Random rnd = new Random();
  static List<string> Paths() { Guid g; HidD_GetHidGuid(out g); List<string> r = new List<string>(); IntPtr s = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); if (s == None) return r;
    try { for (int i = 0; ; i++) { IfData d = new IfData(); d.Size = Marshal.SizeOf(typeof(IfData)); if (!SetupDiEnumDeviceInterfaces(s, IntPtr.Zero, ref g, i, ref d)) break; int need;
        SetupDiGetDeviceInterfaceDetailW(s, ref d, IntPtr.Zero, 0, out need, IntPtr.Zero); if (need <= 0) continue; IntPtr p = Marshal.AllocHGlobal(need);
        try { Marshal.WriteInt32(p, IntPtr.Size == 8 ? 8 : 6); int n2; if (SetupDiGetDeviceInterfaceDetailW(s, ref d, p, need, out n2, IntPtr.Zero)) r.Add(Marshal.PtrToStringUni(new IntPtr(p.ToInt64() + 4))); } finally { Marshal.FreeHGlobal(p); } } }
    finally { SetupDiDestroyDeviceInfoList(s); } return r; }
  static IntPtr Open(string p) { return CreateFileW(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); }
  // The control interface is the one of the laptop's own keyboard device with 91-byte feature reports that answers a harmless read.
  static string Find() { foreach (string p in Paths()) { string l = p.ToLowerInvariant(); if (l.IndexOf("vid_1532") < 0) continue; bool ours = false; foreach (string id in Pids) if (l.IndexOf("pid_" + id) >= 0) ours = true; if (!ours) continue;
      IntPtr h = Open(p); if (h == None) continue; try { IntPtr d; if (!HidD_GetPreparsedData(h, out d)) continue; Caps c; int ok = HidP_GetCaps(d, out c); HidD_FreePreparsedData(d); if (ok != 0x110000 || c.FeatureLen != 91) continue;
        byte[] a = Once(h, 0x0d82, new byte[] { 0, 1, 0, 0 }); if (a == null) { Thread.Sleep(20); a = Once(h, 0x0d82, new byte[] { 0, 1, 0, 0 }); } if (a != null) return p; } finally { CloseHandle(h); } } return null; }
  public static string[] Pids = { "029f", "029d" };   // Blade 16 (2023), Blade 14 (2023)
  public static byte[] Packet(byte id, int cmd, byte[] args) { byte[] b = new byte[91]; b[2] = id; b[6] = (byte)args.Length; b[7] = (byte)(cmd >> 8); b[8] = (byte)cmd; Array.Copy(args, 0, b, 9, args.Length); byte crc = 0; for (int i = 3; i < 89; i++) crc ^= b[i]; b[89] = crc; return b; }
  // The answer's 80 argument bytes, or null when the laptop didn't confirm this very request.
  static byte[] Once(IntPtr h, int cmd, byte[] args) { byte id; lock (rnd) id = (byte)rnd.Next(1, 255); byte[] q = Packet(id, cmd, args); if (!HidD_SetFeature(h, q, 91)) return null;
    Thread.Sleep(3); byte[] r = new byte[91]; if (!HidD_GetFeature(h, r, 91)) return null; if (r[1] != 2 || r[2] != id || r[7] != q[7] || r[8] != q[8]) return null; byte[] a = new byte[80]; Array.Copy(r, 9, a, 0, 80); return a; }
  public static Func<int, byte[], byte[]> Stand;      // tests put a stand-in for the laptop here
  static byte[] Send(int cmd, byte[] args, int tries) { if (Stand != null) return Stand(cmd, args); lock (gate) { if (path == null) path = Find(); if (path == null) return null; IntPtr h = Open(path); if (h == None) { path = null; return null; }
      try { for (int i = 0; i < tries; i++) { byte[] a = Once(h, cmd, args); if (a != null) return a; Thread.Sleep(25 + 25 * i); } return null; } finally { CloseHandle(h); } } }
  public static byte[] Ask(int cmd, params byte[] args) { if ((cmd & 0x80) == 0) throw new ArgumentException("not a read"); return Send(cmd, args, 4); }
  // Real speed of one fan (1 or 2) in RPM from its own sensor, in steps of 100; -1 = no answer.
  public static int Rpm(int fan) { byte[] a = Ask(0x0d88, 0, (byte)fan, 0); return a == null || a[1] != fan ? -1 : a[2] * 100; }
  // Both fans. One fan at 0 while the other turns is a known misread (about 3 in 10), so that is asked again.
  public static int[] Rpms() { int[] r = { -1, -1 }; for (int i = 0; i < 6; i++) { r = new int[] { Rpm(1), Rpm(2) }; if (r[0] > 0 && r[1] > 0) return r; Thread.Sleep(120); } return r; }
  // { mode (0 balanced, 5 silent, 4 custom), fan (0 or 2 = the laptop's own curve, 1 = a set speed) }; null = no answer.
  public static int[] Mode(int zone) { byte[] a = Ask(0x0d82, 0, (byte)zone, 0, 0); return a == null ? null : new int[] { a[2], a[3] }; }
  // The speed that was asked for by hand (fan 2's: the laptop may raise fan 1's by itself).
  public static int SetPoint() { byte[] a = Ask(0x0d81, 0, 2, 0); return a == null || a[1] != 2 ? -1 : a[2] * 100; }
  // ---- writing. Everything goes to both fan zones, keeps the performance mode that is on, and is read back. ----
  static bool Tell(int cmd, params byte[] args) { if (cmd != 0x0d01 && cmd != 0x0d02 && cmd != 0x0d07) throw new ArgumentException("not a fan command"); byte[] a = Send(cmd, args, 3); if (a == null) return false; for (int i = 0; i < args.Length; i++) if (a[i] != args[i]) return false; return true; }
  // Sending the mode again makes the laptop forget the power levels of Custom (it then holds the graphics at 110 W although it still reports the level), so those are
  // always sent after it. Giving the fans back sends them even when the fans are on automatic already: an earlier try may have been cut off between the two.
  static bool owed = true;      // the levels still have to be sent; true at the start, because an earlier run may have been cut off
  static bool SetFanMode(bool byHand) { int[][] m = { Mode(1), Mode(2) }; if (m[0] == null || m[1] == null || byHand && m[0][0] != m[1][0]) return false; bool custom = m[0][0] == 4 || m[1][0] == 4, right = byHand ? m[0][1] == 1 && m[1][1] == 1 : m[0][1] != 1 && m[1][1] != 1;
    if (right && !(custom && (owed || !byHand))) { owed = false; return true; }
    byte[] c = null, g = null; if (custom) { c = Ask(0x0d87, 0, 1, 0); g = Ask(0x0d87, 0, 2, 0); if (c == null || g == null || c[1] != 1 || g[1] != 2) { owed = true; if (byHand) return false; c = null; } }
    bool ok = true; if (!right) { owed = custom; for (int z = 0; z < 2; z++) ok &= Tell(0x0d02, 1, (byte)(z + 1), (byte)m[z][0], (byte)(byHand ? 1 : 0)); }
    if (custom) { bool sent = c != null && Tell(0x0d07, 0, 1, c[2]) & Tell(0x0d07, 0, 2, g[2]); owed = !sent; ok &= sent; } return ok; }
  public const int Low = 2000, High = 5000;
  static byte Step(int rpm) { return (byte)(Math.Max(Low, Math.Min(High, rpm)) / 100); }
  // Both fans at a speed of their own. false = the laptop didn't confirm it.
  public static bool ByHand(int one, int two) { return SetFanMode(true) && (Tell(0x0d01, 0, 1, Step(one)) & Tell(0x0d01, 0, 2, Step(two))); }
  public static bool Auto() { return SetFanMode(false); }
}
