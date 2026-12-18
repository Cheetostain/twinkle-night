// Twinkle Night: a tray icon for monitor brightness and Windows' own Night Light. Double-click it for bed mode.
// One file, builds with the C# compiler that ships with Windows (build.cmd).
// The idea and the name come from Twinkle Tray, github.com/xanderfrangos/twinkle-tray (MIT). No code is shared.
// Registry format and write rules: github.com/kvnxiao/win-nightlight-cli, docs/nightlight-registry-format.md (MIT).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Twinkle Night")]
[assembly: AssemblyProduct("Twinkle Night")]
[assembly: AssemblyVersion("1.0.0.0")]

// One Bond CompactBinary v1 struct, kept as raw fields so anything unknown is written back untouched.
class Bond
{
    public const int Bool = 2, U64 = 6, Struct = 10, List = 11, I8 = 14, I16 = 15, I32 = 16;
    public static readonly byte[] Magic = { 0x43, 0x42, 0x01, 0x00 };
    readonly SortedDictionary<int, KeyValuePair<int, byte[]>> fields = new SortedDictionary<int, KeyValuePair<int, byte[]>>();

    public static Bond Parse(byte[] d, ref int p)
    {
        var b = new Bond();
        while (true)
        {
            int head = d[p++], type = head & 31, id = head >> 5;
            if (type == 0) return b;
            if (type == 1) throw new FormatException("unexpected base struct");
            if (id == 6) id = d[p++];
            else if (id == 7) { id = d[p] | d[p + 1] << 8; p += 2; }
            int start = p;
            Skip(d, ref p, type);
            b.Set(id, type, d.Skip(start).Take(p - start).ToArray());
        }
    }

    static void Skip(byte[] d, ref int p, int type)
    {
        switch (type)
        {
            case 2: case 3: case 14: p++; break;
            case 4: case 5: case 6: case 15: case 16: case 17: ReadVar(d, ref p); break;
            case 7: p += 4; break;
            case 8: p += 8; break;
            case 9: { int n = (int)ReadVar(d, ref p); p = checked(p + n); break; }
            case 18: { int n = (int)ReadVar(d, ref p); p = checked(p + 2 * n); break; }
            case 10: Parse(d, ref p); break;
            case 11: case 12: { int t = d[p++]; for (ulong n = ReadVar(d, ref p); n > 0; n--) Skip(d, ref p, t); break; }
            case 13: { int k = d[p++], v = d[p++]; for (ulong n = ReadVar(d, ref p); n > 0; n--) { Skip(d, ref p, k); Skip(d, ref p, v); } break; }
            default: throw new FormatException("unknown type " + type);
        }
        if (p > d.Length) throw new FormatException("value runs past the end");
    }

    public static ulong ReadVar(byte[] d, ref int p)
    {
        ulong v = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            byte b = d[p++];
            v |= (ulong)(b & 127) << shift;
            if (b < 128) return v;
        }
        throw new FormatException("number too long");
    }

    public static byte[] Var(ulong v)
    {
        var o = new List<byte>();
        for (; v > 127; v >>= 7) o.Add((byte)(v & 127 | 128));
        o.Add((byte)v);
        return o.ToArray();
    }

    public bool Has(int id) { return fields.ContainsKey(id); }
    public void Remove(int id) { fields.Remove(id); }
    public void Set(int id, int type, byte[] raw) { fields[id] = new KeyValuePair<int, byte[]>(type, raw); }
    public byte[] Get(int id, int type)
    {
        KeyValuePair<int, byte[]> f;
        if (!fields.TryGetValue(id, out f) || f.Key != type) throw new FormatException("field " + id + " is missing");
        return f.Value;
    }

    public byte[] Bytes()
    {
        var o = new List<byte>();
        foreach (var f in fields)
        {
            if (f.Key <= 5) o.Add((byte)(f.Key << 5 | f.Value.Key));
            else if (f.Key <= 255) { o.Add((byte)(0xC0 | f.Value.Key)); o.Add((byte)f.Key); }
            else { o.Add((byte)(0xE0 | f.Value.Key)); o.Add((byte)f.Key); o.Add((byte)(f.Key >> 8)); }
            o.AddRange(f.Value.Value);
        }
        o.Add(0);
        return o.ToArray();
    }
}

// One Night Light registry value: an envelope with a timestamp around the fields that matter.
class Record
{
    readonly Bond outer, box, wrap;
    public readonly Bond Data;
    public ulong Stamp;

    public Record(byte[] d)
    {
        int p = Header(d);
        outer = Bond.Parse(d, ref p);
        if (p != d.Length) throw new FormatException("extra bytes at the end");
        p = 0; box = Bond.Parse(outer.Get(1, Bond.Struct), ref p);
        p = 0; Stamp = Bond.ReadVar(box.Get(0, Bond.U64), ref p);
        p = 0; wrap = Bond.Parse(box.Get(1, Bond.Struct), ref p);
        byte[] list = wrap.Get(1, Bond.List);
        p = 1; Bond.ReadVar(list, ref p);
        byte[] inner = list.Skip(p).ToArray();
        p = Header(inner);
        Data = Bond.Parse(inner, ref p);
        if (!Bytes().SequenceEqual(d)) throw new FormatException("This Windows stores Night Light in a format the app doesn't know.");
    }

    static int Header(byte[] d)
    {
        if (!d.Take(4).SequenceEqual(Bond.Magic)) throw new FormatException("unknown header");
        return 4;
    }

    public byte[] Bytes()
    {
        byte[] inner = Bond.Magic.Concat(Data.Bytes()).ToArray();
        wrap.Set(1, Bond.List, new byte[] { Bond.I8 }.Concat(Bond.Var((ulong)inner.Length)).Concat(inner).ToArray());
        box.Set(0, Bond.U64, Bond.Var(Stamp));
        box.Set(1, Bond.Struct, wrap.Bytes());
        outer.Set(1, Bond.Struct, box.Bytes());
        return Bond.Magic.Concat(outer.Bytes()).ToArray();
    }
}

static class NightLight
{
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.";
    const string Settings = Root + @"settings\windows.data.bluelightreduction.settings";
    const string State = Root + @"bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";
    const int Enabled = 0, Kelvin = 40, Previewing = 70;   // settings fields
    static readonly Dictionary<string, ulong> highest = new Dictionary<string, ulong>();

    static Record Read(string key)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(key))
        {
            var d = k == null ? null : k.GetValue("Data") as byte[];
            if (d == null) throw new InvalidOperationException("Turn Night Light on once in Windows Settings, then it works here.");
            return new Record(d);
        }
    }

    // Windows ignores a write whose timestamp is not above the last one it applied. The first settings write jumps
    // further ahead because an earlier run, or the Settings app, may have left that mark in the future.
    static void Write(string key, Record r)
    {
        ulong now = (ulong)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds, top;
        bool known = highest.TryGetValue(key, out top);
        r.Stamp = Math.Max(now, Math.Max(r.Stamp + (known || key == State ? 2ul : 699ul), top + 2));
        using (var k = Registry.CurrentUser.OpenSubKey(key, true)) k.SetValue("Data", r.Bytes(), RegistryValueKind.Binary);
        highest[key] = r.Stamp;
    }

    public static int ToKelvin(int strength) { return 6500 - 53 * strength; }   // the Windows slider: 0 = 6500 K, 100 = 1200 K

    public static bool IsOn() { return Read(State).Data.Has(0); }

    // 0 when off, else the slider position.
    [MethodImpl(MethodImplOptions.Synchronized)]
    public static int Strength() { return IsOn() ? Slider : 0; }

    // Where the Windows slider stands, also while Night Light is off.
    public static int Slider
    {
        get
        {
            var s = Read(Settings).Data;
            if (!s.Has(Kelvin)) return 48;
            int p = 0;
            ulong z = Bond.ReadVar(s.Get(Kelvin, Bond.I16), ref p);
            int kelvin = (int)(z >> 1) ^ -(int)(z & 1);
            return Config.Clamp((int)Math.Round((6500 - kelvin) / 53.0), 1, 100);
        }
        [MethodImpl(MethodImplOptions.Synchronized)]
        set
        {
            var r = Read(Settings);
            r.Data.Set(Kelvin, Bond.I16, Bond.Var((ulong)ToKelvin(value) << 1));
            Write(Settings, r);
        }
    }

    public static bool WindowsSchedule
    {
        get { return Read(Settings).Data.Has(Enabled); }
        [MethodImpl(MethodImplOptions.Synchronized)]
        set
        {
            var r = Read(Settings);
            if (r.Data.Has(Enabled) == value) return;
            if (value) r.Data.Set(Enabled, Bond.Bool, new byte[] { 1 }); else r.Data.Remove(Enabled);
            Write(Settings, r);
        }
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    public static void Set(int strength)
    {
        if (strength <= 0) { Switch(false); return; }
        var r = Read(Settings);
        r.Data.Set(Kelvin, Bond.I16, Bond.Var((ulong)ToKelvin(Math.Min(100, strength)) << 1));
        if (!IsOn()) { r.Data.Remove(Previewing); Write(Settings, r); Switch(true); r = Read(Settings); }
        // Same thing the Windows slider does: a short preview makes the new strength show at once.
        r.Data.Set(Previewing, Bond.Bool, new byte[] { 1 });
        Write(Settings, r);
        Thread.Sleep(60);
        r = Read(Settings);
        if (r.Data.Has(Previewing)) { r.Data.Remove(Previewing); Write(Settings, r); }
    }

    static void Switch(bool on)
    {
        var r = Read(State);
        if (r.Data.Has(0) == on) return;
        if (on) r.Data.Set(0, Bond.I32, new byte[] { 0 }); else r.Data.Remove(0);
        r.Data.Set(10, Bond.I32, new byte[] { 2 });   // changed by hand, not by Windows' schedule
        r.Data.Set(20, Bond.U64, Bond.Var((ulong)DateTime.UtcNow.ToFileTimeUtc()));
        Write(State, r);
    }
}

class Slot { public int Minute, Strength; }

class Config
{
    public List<Slot> Slots = new List<Slot>();
    public bool Idle, IdleOnlyWhenOn = true, IdleDark, TookSchedule;
    public int IdleMinutes = 5, IdleStrength = 100;
    public int BedLight = -1, BedSlider = -1;   // Night Light before bed mode, -1 outside it
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TwinkleNight");
    static readonly string FilePath = Path.Combine(Folder, "settings.txt");

    public static Config Load()
    {
        var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0];
        return Parse(lines.Any(x => x.StartsWith("idle ")) ? lines : new[] { "at 23:00 50", "at 11:00 0" });   // new or damaged
    }

    public static Config Parse(IEnumerable<string> lines)
    {
        var c = new Config();
        foreach (var line in lines)
        {
            var w = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int m, n;
            if (w.Length == 3 && w[0] == "at" && TryTime(w[1], out m) && int.TryParse(w[2], out n)) c.Slots.Add(new Slot { Minute = m, Strength = Clamp(n, 0, 100) });
            else if (w.Length == 2 && int.TryParse(w[1], out n))
            {
                if (w[0] == "idle") c.Idle = n != 0;
                else if (w[0] == "idle-minutes") c.IdleMinutes = Clamp(n, 1, 999);
                else if (w[0] == "idle-strength") c.IdleStrength = Clamp(n, 0, 100);
                else if (w[0] == "idle-only-when-on") c.IdleOnlyWhenOn = n != 0;
                else if (w[0] == "idle-dark") c.IdleDark = n != 0;
                else if (w[0] == "took-windows-schedule") c.TookSchedule = n != 0;
                else if (w[0] == "bed-light") c.BedLight = Clamp(n, -1, 100);
                else if (w[0] == "bed-slider") c.BedSlider = Clamp(n, -1, 100);
            }
        }
        return c;
    }

    public string Text()
    {
        var s = new StringBuilder();
        foreach (var x in Slots) s.AppendFormat(CultureInfo.InvariantCulture, "at {0:00}:{1:00} {2}\r\n", x.Minute / 60, x.Minute % 60, x.Strength);
        s.AppendFormat(CultureInfo.InvariantCulture, "idle {0}\r\nidle-minutes {1}\r\nidle-strength {2}\r\nidle-only-when-on {3}\r\nidle-dark {7}\r\ntook-windows-schedule {4}\r\nbed-light {5}\r\nbed-slider {6}\r\n",
            Idle ? 1 : 0, IdleMinutes, IdleStrength, IdleOnlyWhenOn ? 1 : 0, TookSchedule ? 1 : 0, BedLight, BedSlider, IdleDark ? 1 : 0);
        return s.ToString();
    }

    public void Save() { Write(FilePath, Text()); }

    // A power cut leaves the old file or the new one, never half of one.
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Folder);
        string tmp = path + ".new";
        var data = Encoding.UTF8.GetBytes(text);
        using (var f = new FileStream(tmp, FileMode.Create)) { f.Write(data, 0, data.Length); f.Flush(true); }
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    // The slot running now: the latest one that has started, or yesterday's last one before the first. Null without slots.
    public Slot Current(int minute)
    {
        return Slots.Where(x => x.Minute <= minute).OrderBy(x => x.Minute).LastOrDefault() ?? Slots.OrderBy(x => x.Minute).LastOrDefault();
    }

    public Slot Next(int minute)
    {
        return Slots.Where(x => x.Minute > minute).OrderBy(x => x.Minute).FirstOrDefault() ?? Slots.OrderBy(x => x.Minute).FirstOrDefault();
    }

    // Did a time with strength 0, the end of the night, pass after a and up to b?
    public bool NightEnded(DateTime a, DateTime b)
    {
        return Slots.Any(x =>
        {
            var t = b.Date.AddMinutes(x.Minute);
            return x.Strength == 0 && (t > b ? t.AddDays(-1) : t) > a;
        });
    }

    public static bool TryTime(string text, out int minute)
    {
        minute = 0;
        string s = text.Trim().ToUpperInvariant().Replace(" ", "").Replace("A.M.", "AM").Replace("P.M.", "PM");
        if (s.EndsWith("A") || s.EndsWith("P")) s += "M";
        DateTime t;
        if (!DateTime.TryParseExact(s, new[] { "H:mm", "h:mmtt", "htt", "%H" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out t)
            && !DateTime.TryParseExact(text.Trim(), "t", CultureInfo.CurrentCulture, DateTimeStyles.None, out t)) return false;
        minute = t.Hour * 60 + t.Minute;
        return true;
    }

    public static string TimeText(int minute) { return DateTime.Today.AddMinutes(minute).ToString("t"); }
    public static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }
}

// Decides the strength. It only acts when the answer changes, so a change made by hand in Windows stays until then.
class Engine
{
    public readonly Config Cfg;
    public bool Away, Bed;      // Bed: full strength until it is switched off or the night ends
    public string Error;
    int schedule = -1, before = -1;
    bool inBed;
    DateTime last = DateTime.MaxValue;
    readonly Action<int> set;
    readonly Func<int> get;

    public Engine(Config cfg, Action<int> set, Func<int> get) { Cfg = cfg; this.set = set; this.get = get; }

    // Brightness 0: in bed mode, and while idle if that is set to dim the screens too.
    public bool Dark { get { return Bed || (Away && Cfg.IdleDark); } }

    // Windows changed Night Light behind our back: set it again on the next tick.
    public void Again() { schedule = -1; }

    public void Tick(DateTime now, uint idleMs, Func<bool> fullScreen)
    {
        var slot = Cfg.Current(now.Hour * 60 + now.Minute);
        int s = slot == null ? schedule : slot.Strength;
        if (Bed && Cfg.NightEnded(last, now)) Bed = false;
        last = now;
        try
        {
            bool away = Cfg.Idle && idleMs >= Cfg.IdleMinutes * 60000u && (Away || !fullScreen());
            if (away && Cfg.IdleOnlyWhenOn) away = s != schedule ? s > 0 : Away || get() > 0;
            if (s == schedule && away == Away && Bed == inBed) return;
            if (s != schedule) before = s;          // a new time slot wins over anything set by hand
            else if ((away || Bed) && !Away && !inBed) before = get();   // remember what was showing
            int level = Bed ? 100 : away ? Cfg.IdleStrength : before;
            if (level >= 0) set(level);
            schedule = s; Away = away; inBed = Bed; Error = null;
        }
        catch (Exception e) { Error = e.Message; }  // the next tick tries again
    }
}

static class Native
{
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Tick; }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, int what);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);

    public static uint IdleMs()
    {
        var i = new LastInput { Size = 8 };
        return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Tick) : 0;
    }

    // A game or a full screen video. Controllers and films send no mouse or keyboard input, so they would look idle.
    // Looks at whatever is on top in the middle of each monitor.
    public static bool FullScreen() { return Screen.AllScreens.Any(x => Covers(x.Bounds)); }

    static IntPtr Top(Point p, out string kind)
    {
        IntPtr h = GetAncestor(WindowFromPoint(p), 2);
        var name = new StringBuilder(64);
        GetClassName(h, name, 64);
        kind = name.ToString();
        return h;
    }

    // The taskbar, or the box of hidden icons above it.
    public static bool OnTaskbar(Point p)
    {
        string kind;
        Top(p, out kind);
        return kind.StartsWith("Shell_") || kind == "NotifyIconOverflowWindow" || kind == "TopLevelWindowForOverflowXamlIsland";
    }

    // True with the taskbar's place when p is on the taskbar itself.
    public static bool Taskbar(Point p, out Rectangle bar)
    {
        string kind;
        Rect r = new Rect();
        bool yes = GetWindowRect(Top(p, out kind), out r) && (kind == "Shell_TrayWnd" || kind == "Shell_SecondaryTrayWnd");
        bar = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        return yes;
    }

    static bool Covers(Rectangle m)
    {
        string kind;
        IntPtr h = Top(new Point(m.Left + m.Width / 2, m.Top + m.Height / 2), out kind);
        Rect r;
        if (h == IntPtr.Zero || !GetWindowRect(h, out r)) return false;
        if (kind == "Progman" || kind == "WorkerW") return false;
        if ((GetWindowLong(h, -16) & 0x00C00000) == 0x00C00000) return false;   // has a title bar: only maximized
        return r.L <= m.Left && r.T <= m.Top && r.R >= m.Right && r.B >= m.Bottom;
    }
}

// Monitor brightness over DDC/CI, the same channel the buttons on the monitor use. Monitors are slow and sometimes
// don't answer, so all of it runs on one thread that tries again. What each monitor was at before bed mode is kept in
// a file until it is back, so a crash or a power cut can't leave the screens dark for good.
static class Screens
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Physical { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name; }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Info { public int Size; public Rect All, Work; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Device { public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text; public uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id, Key; }
    delegate bool Found(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, Found f, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref Info i);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string name, uint n, ref Device d, uint flags);
    [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr m, out uint n);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr m, uint n, [Out] Physical[] p);
    [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr h);
    [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint now, out uint max);
    [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint v);

    static readonly string FilePath = Path.Combine(Config.Folder, "before-bed.txt");
    static readonly Dictionary<string, uint> before = new Dictionary<string, uint>();   // monitor id, raw brightness
    static readonly HashSet<string> dimmed = new HashSet<string>();     // done in this bed mode: brightness set by hand stays
    static readonly object io = new object(), want = new object();
    public static Action Settled;       // bed mode is on, or over, on every screen that answers
    static readonly AutoResetEvent go = new AutoResetEvent(false);
    static bool dark, changed;
    static int level = -1;

    public static void Start()
    {
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var w = line.Split(new[] { ' ' }, 2);
                    uint v;
                    if (w.Length == 2 && uint.TryParse(w[0], out v)) before[w[1]] = v;
                }
        }
        catch (Exception) { }       // unreadable: start without it
        changed = before.Count > 0;
        if (changed) go.Set();
        new Thread(Work) { IsBackground = true, Name = "screens" }.Start();
    }

    public static void Bed(bool on)
    {
        lock (io) dimmed.Clear();
        lock (want) { dark = on; changed = true; level = -1; }
        go.Set();
    }

    // A screen was plugged in, switched on or woke up: it may still need dimming, or its old brightness.
    public static void Again() { lock (want) changed = true; go.Set(); }

    public static void Set(int percent) { lock (want) level = percent; go.Set(); }

    // The main monitor's brightness in percent, or -1 if no monitor answers. Slow: call it off the window's thread.
    public static int Get()
    {
        int main = -1, any = -1;
        try
        {
            Each((id, primary, h) =>
            {
                uint min, now, max;
                if (!GetMonitorBrightness(h, out min, out now, out max) || max <= min) return;
                any = (int)Math.Round((now - min) * 100.0 / (max - min));
                if (primary) main = any;
            });
        }
        catch (Exception) { }
        return main >= 0 ? main : any;
    }

    // On the way out: one last try to bring the screens back. The file covers the rest at the next start.
    public static void Leave()
    {
        lock (want) { dark = false; changed = false; level = -1; }
        try { for (int i = 0; i < 4 && !Back(); i++) Thread.Sleep(150); } catch (Exception) { }
    }

    static void Work()
    {
        int tries = 0, wait = -1;
        while (true)
        {
            if (go.WaitOne(wait)) tries = 0;
            bool d, c;
            int v;
            lock (want) { d = dark; c = changed; v = level; changed = false; level = -1; }
            bool done = true, set = true;
            try
            {
                if (v >= 0)
                {
                    Each((id, primary, h) =>
                    {
                        uint min, now, max;
                        if (!GetMonitorBrightness(h, out min, out now, out max) || !Put(h, min + (uint)Math.Round((max - min) * v / 100.0))) set = false;
                        else if (!d && before.Remove(id)) Keep();       // set by hand: that wins over what was there before bed
                    });
                }
                if (c) done = d ? Dim() : Back();
                if (c && done && Settled != null) Settled();
            }
            catch (Exception) { done = !c; set = v < 0; }
            // A monitor without DDC/CI never answers, so dimming gives up. Coming back never does: the screens may be asleep.
            if (d && tries >= 8) done = true;
            if (tries >= 8) set = true;
            lock (want)
            {
                if (!done) changed = true;
                if (!set && level < 0 && dark == d) level = v;
            }
            wait = done && set ? -1 : tries < 8 ? 400 : tries < 200 ? 5000 : 60000;
            tries++;
        }
    }

    // Monitors drop commands that come too fast, so look whether it took. While a slider is moving the next value is
    // already waiting and the check would only slow it down.
    static bool Put(IntPtr h, uint v)
    {
        if (!SetMonitorBrightness(h, v)) return false;
        lock (want) if (level >= 0) return true;
        Thread.Sleep(80);
        uint min, now, max;
        return GetMonitorBrightness(h, out min, out now, out max) && now == v;
    }

    static bool Dim()
    {
        bool all = true;
        Each((id, primary, h) =>
        {
            uint min, now, max;
            lock (want) if (!dark) return;
            if (dimmed.Contains(id)) return;
            if (!GetMonitorBrightness(h, out min, out now, out max)) { all = false; return; }
            // On a second try the screen may be halfway down, so the first value seen is the one to keep.
            if (now != min && !before.ContainsKey(id)) { before[id] = now; Keep(); }
            if (now == min || Put(h, min)) dimmed.Add(id); else all = false;
        });
        return all;
    }

    static bool Back()
    {
        lock (io)
        {
            if (before.Count == 0) return true;
            Each((id, primary, h) =>
            {
                uint v;
                if (before.TryGetValue(id, out v) && Put(h, v)) before.Remove(id);
            });
            Keep();
            return before.Count == 0;
        }
    }

    static void Keep()
    {
        if (before.Count == 0) File.Delete(FilePath);
        else Config.Write(FilePath, string.Join("\r\n", before.Select(x => x.Value + " " + x.Key)));
    }

    static void Each(Action<string, bool, IntPtr> f)
    {
        lock (io)
        {
            var all = new List<IntPtr>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (m, dc, r, data) => { all.Add(m); return true; }, IntPtr.Zero);
            foreach (var m in all)
            {
                var info = new Info { Size = Marshal.SizeOf(typeof(Info)) };
                var dev = new Device { Size = Marshal.SizeOf(typeof(Device)) };
                uint n;
                if (!GetMonitorInfo(m, ref info) || !EnumDisplayDevices(info.Device, 0, ref dev, 1) || !GetNumberOfPhysicalMonitorsFromHMONITOR(m, out n) || n == 0) continue;
                var p = new Physical[n];
                if (!GetPhysicalMonitorsFromHMONITOR(m, n, p)) continue;
                for (int i = 0; i < n; i++)
                    try { f(dev.Id + "|" + i, (info.Flags & 1) != 0, p[i].Handle); } finally { DestroyPhysicalMonitor(p[i].Handle); }
            }
        }
    }
}

// Adds up wheel movement: touchpads and fine wheels send many small steps, 120 make a notch.
class Notches
{
    int sum;
    public int Add(int delta)
    {
        sum += delta;
        int n = sum / 120;
        sum -= n * 120;
        return n;
    }
}

// Scrolling on the tray icon. Windows sends an icon mouse moves but no wheel, so this listens for the wheel only while
// the pointer rests on the icon.
class Wheel
{
    [StructLayout(LayoutKind.Sequential)] struct Hit { public int X, Y; public int Data; public uint Flags, Time; public IntPtr Extra; }
    delegate IntPtr Proc(int code, IntPtr w, ref Hit l);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc p, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, ref Hit l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

    readonly Proc proc;
    readonly Notches notches = new Notches();
    readonly System.Windows.Forms.Timer leave = new System.Windows.Forms.Timer { Interval = 100 };
    IntPtr hook;
    Point spot;

    public Wheel(NotifyIcon icon, Action enter, Action<int> turn)
    {
        proc = (int code, IntPtr w, ref Hit l) =>
        {
            if (code >= 0 && (int)w == 0x20A)
            {
                int n = notches.Add(l.Data >> 16);
                if (n != 0) turn(n);
            }
            return CallNextHookEx(hook, code, w, ref l);
        };
        icon.MouseMove += (o, e) =>
        {
            spot = Cursor.Position;
            if (hook != IntPtr.Zero || !Native.OnTaskbar(spot)) return;
            hook = SetWindowsHookEx(14, proc, GetModuleHandle(null), 0);
            leave.Start();
            enter();
        };
        leave.Tick += (o, e) => { if (Cursor.Position != spot || !Native.OnTaskbar(spot)) Off(); };
    }

    public void Off()
    {
        leave.Stop();
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
    }
}

static class Look
{
    public static readonly Color Back = Color.FromArgb(28, 27, 26), Field = Color.FromArgb(46, 44, 42), Edge = Color.FromArgb(92, 88, 84),
        Ink = Color.FromArgb(242, 238, 232), Soft = Color.FromArgb(176, 169, 160), Foot = Color.FromArgb(20, 19, 18), Warm = Color.FromArgb(255, 164, 72);
    public static readonly Font Text = new Font("Segoe UI", 10f), Big = new Font("Segoe UI Semibold", 15f);
}

class Slider : Control
{
    int level;
    public event Action Changed;
    public int Value
    {
        get { return level; }
        set
        {
            int v = Config.Clamp(value, 0, 100);
            if (v == level) return;
            level = v;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            if (Changed != null) Changed();
        }
    }

    public Slider(string name, int start)
    {
        level = start; AccessibleName = name; AccessibleRole = AccessibleRole.Slider; TabStop = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
    }

    class Acc : ControlAccessibleObject
    {
        readonly Slider s;
        public Acc(Slider s) : base(s) { this.s = s; }
        public override string Value { get { return s.Value + "%"; } set { int v; if (int.TryParse(value.TrimEnd('%'), out v)) s.Value = v; } }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }

    int R { get { return Height / 3; } }
    void From(int x) { Value = (int)Math.Round((x - R) * 100.0 / Math.Max(1, Width - 2 * R)); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); if (e.Button == MouseButtons.Left) From(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) From(e.X); }
    readonly Notches notches = new Notches();
    protected override void OnMouseWheel(MouseEventArgs e) { Value += notches.Add(e.Delta) * 5; }
    protected override bool IsInputKey(Keys k) { return (k >= Keys.PageUp && k <= Keys.Down) || base.IsInputKey(k); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Value--;
        else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Value++;
        else if (e.KeyCode == Keys.PageDown) Value -= 10;
        else if (e.KeyCode == Keys.PageUp) Value += 10;
        else if (e.KeyCode == Keys.Home) Value = 0;
        else if (e.KeyCode == Keys.End) Value = 100;
        base.OnKeyDown(e);
    }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    void Line(Graphics g, Color c, int x1, int x2)
    {
        using (var p = new Pen(c, Math.Max(3, Height / 7f)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, x1, Height / 2, x2, Height / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = R, y = Height / 2, x = r + (Width - 2 * r) * level / 100;
        Line(g, Enabled ? Look.Edge : Look.Field, r, Width - r);
        if (level > 0) Line(g, Enabled ? Look.Warm : Look.Edge, r, x);
        using (var b = new SolidBrush(Enabled ? Look.Ink : Look.Edge)) g.FillEllipse(b, x - r + 2, y - r + 2, 2 * r - 4, 2 * r - 4);
        if (Focused && ShowFocusCues) using (var p = new Pen(Look.Warm, 2)) g.DrawEllipse(p, x - r + 1, y - r + 1, 2 * r - 2, 2 * r - 2);
    }
}

// Does slow work for a slider on its own thread. Values that come in meanwhile are skipped, except the last one.
class Latest
{
    readonly object gate = new object();
    int value = -1;

    public Latest(Action<int> work)
    {
        new Thread(() =>
        {
            while (true)
            {
                int v;
                lock (gate)
                {
                    while (value < 0) Monitor.Wait(gate);
                    v = value; value = -1;
                }
                try { work(v); } catch (Exception) { }
            }
        }) { IsBackground = true }.Start();
    }

    public void Set(int v) { lock (gate) { value = v; Monitor.Pulse(gate); } }
    public void Drop() { lock (gate) value = -1; }
}

class RoundButton : Button
{
    bool on, over;
    public bool On { get { return on; } set { if (on == value) return; on = value; Invalidate(); AccessibilityNotifyClients(AccessibleEvents.StateChange, -1); } }

    public RoundButton() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

    class Acc : ButtonBaseAccessibleObject
    {
        readonly RoundButton b;
        public Acc(RoundButton b) : base(b) { this.b = b; }
        public override AccessibleStates State { get { return base.State | (b.on ? AccessibleStates.Checked : 0); } }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
    protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Height / 3;
        using (var p = new GraphicsPath())
        {
            p.AddArc(1, 1, d, d, 180, 90); p.AddArc(Width - d - 2, 1, d, d, 270, 90);
            p.AddArc(Width - d - 2, Height - d - 2, d, d, 0, 90); p.AddArc(1, Height - d - 2, d, d, 90, 90);
            p.CloseFigure();
            using (var b = new SolidBrush(on ? Look.Warm : over ? Look.Edge : Look.Field)) g.FillPath(b, p);
            if (Focused && ShowFocusCues) using (var pen = new Pen(on ? Look.Ink : Look.Warm, 2)) g.DrawPath(pen, p);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, on ? Look.Back : Look.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

// The panel that opens next to the tray icon. It closes when you click anywhere else.
class Flyout : Form
{
    readonly App app;
    readonly float k;
    readonly Slider bright, light;
    readonly Label brightText, brightNote, lightText, lightNote;
    readonly RoundButton bed;
    bool showing;               // sliders are being filled in, not moved by hand
    int moved;
    public int HidAt = Environment.TickCount - 100000;

    public Flyout(App app)
    {
        this.app = app;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        Text = "Twinkle Night"; Icon = app.Star; Font = Look.Text; BackColor = Look.Back; ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false; TopMost = true;
        ClientSize = S(340, 208);
        bright = Row("Brightness", 14, out brightText, out brightNote, app.SetBrightness);
        light = Row("Night light", 80, out lightText, out lightNote, v => { moved = Environment.TickCount; app.SetLight(v); });
        var foot = new Panel { BackColor = Look.Foot, Location = P(0, 150), Size = S(340, 58) };
        Controls.Add(foot);
        bed = new RoundButton { Text = "Bed mode", Location = P(14, 12), Size = S(152, 34) };
        bed.Click += (o, e) => { if (!app.Engine.Bed) Away(); app.ToggleBed(); };
        var more = new RoundButton { Text = "More settings", Location = P(174, 12), Size = S(152, 34) };
        more.Click += (o, e) => { Away(); app.Open(); };
        foot.Controls.Add(bed); foot.Controls.Add(more);
        var tip = new ToolTip();
        tip.SetToolTip(bed, "Brightness 0 and night light 100%. Double-clicking the tray icon does the same.");
        Deactivate += (o, e) => Away();
    }

    Point P(int x, int y) { return new Point((int)(x * k), (int)(y * k)); }
    Size S(int w, int h) { return new Size((int)(w * k), (int)(h * k)); }

    protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x80; return c; } }   // not in Alt+Tab

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);     // Windows 11 corners and shadow
    }

    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        if (key != Keys.Escape) return base.ProcessCmdKey(ref m, key);
        Away();
        return true;
    }

    Slider Row(string name, int y, out Label text, out Label note, Action<int> set)
    {
        var title = new Label { Text = name, Location = P(16, y), AutoSize = true };
        Controls.Add(title);
        var n = new Label { ForeColor = Look.Soft, Location = new Point(title.Right + (int)(4 * k), title.Top), AutoSize = true };
        var t = new Label { Font = Look.Big, Location = P(262, y + 22), Size = S(66, 32), TextAlign = ContentAlignment.MiddleRight };
        var s = new Slider(name, 0) { Location = P(11, y + 24), Size = S(250, 30) };
        s.Changed += () => { t.Text = s.Value + "%"; if (!showing) set(s.Value); };
        Controls.Add(n); Controls.Add(t); Controls.Add(s);
        text = t; note = n;
        return s;
    }

    // Fills in what is true now. A slider that is in use is left alone.
    public void Fill()
    {
        showing = true;
        int v = app.Brightness;
        bright.Enabled = v >= 0;
        if (v >= 0 && !bright.Capture) bright.Value = v;
        brightText.Text = v >= 0 ? bright.Value + "%" : "";
        brightNote.Text = v == -1 ? "no screen answers" : "";
        if (!light.Capture && Environment.TickCount - moved > 1000)
            try { light.Value = NightLight.Strength(); } catch (Exception) { }
        lightText.Text = light.Value + "%";
        lightNote.Text = app.Until();
        bed.On = app.Engine.Bed;
        showing = false;
    }

    public void Open()
    {
        Fill();
        // Over the end of the taskbar, where Windows opens its own panels.
        Rectangle bar;
        bool known = Native.Taskbar(Cursor.Position, out bar);
        var a = (known ? Screen.FromPoint(Cursor.Position) : Screen.PrimaryScreen).WorkingArea;
        int gap = (int)(12 * k), x = a.Right - Width - gap, y = a.Bottom - Height - gap;
        if (known && bar.Width > bar.Height)
        {
            if (bar.Top > a.Top + a.Height / 2) y = Math.Min(a.Bottom, bar.Top) - Height - gap;
            else y = Math.Max(a.Top, bar.Bottom) + gap;
        }
        else if (known)
        {
            if (bar.Left > a.Left + a.Width / 2) x = Math.Min(a.Right, bar.Left) - Width - gap;
            else x = Math.Max(a.Left, bar.Right) + gap;
        }
        Location = new Point(x, y);
        ActiveControl = bright.Enabled ? bright : light;
        Show();
        Activate();
    }

    public void Away()
    {
        if (!Visible) return;
        HidAt = Environment.TickCount;
        Hide();
    }
}

class SettingsWindow : Form
{
    readonly App app;
    Label status;
    readonly Panel body = new Panel();
    readonly float k;

    public SettingsWindow(App app)
    {
        this.app = app;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        Text = "Twinkle Night"; Icon = app.Star; Font = Look.Text; BackColor = Look.Back; ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        body.Location = P(0, 16);
        Controls.Add(body);
        Build();
        FormClosing += (o, e) => ActiveControl = null;   // a time still being typed counts
    }

    Point P(int x, int y) { return new Point((int)(x * k), (int)(y * k)); }
    Size S(int w, int h) { return new Size((int)(w * k), (int)(h * k)); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref on, 4);   // dark title bar
    }

    public void ShowStatus(string s) { if (status.Text != s) status.Text = s; }

    TextBox Box(string name, string text, int x, int y, int w)
    {
        var t = new TextBox { Text = text, AccessibleName = name, Location = P(x, y), Width = (int)(w * k), BackColor = Look.Field, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle, TextAlign = HorizontalAlignment.Center };
        t.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SelectNextControl(t, true, true, true, true); } };
        body.Controls.Add(t);
        return t;
    }

    Button Flat(string text, string name, int x, int y, int w)
    {
        var b = new Button { Text = text, AccessibleName = name, Location = P(x, y), Size = S(w, 28), FlatStyle = FlatStyle.Flat, ForeColor = Look.Soft };
        b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Look.Field; b.FlatAppearance.MouseDownBackColor = Look.Edge;
        body.Controls.Add(b);
        return b;
    }

    CheckBox Check(string text, bool on, int x, int y, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = on, Location = P(x, y), AutoSize = true };
        c.CheckedChanged += (o, e) => set(c.Checked);
        body.Controls.Add(c);
        return c;
    }

    Slider Level(string name, int value, int y, Action<int> set)
    {
        var s = new Slider(name, value) { Location = P(124, y), Size = S(204, 28) };
        var l = new Label { Text = value + "%", Location = P(332, y), Size = S(48, 28), TextAlign = ContentAlignment.MiddleRight };
        s.Changed += () => { l.Text = s.Value + "%"; set(s.Value); };
        body.Controls.Add(s); body.Controls.Add(l);
        return s;
    }

    void Rule(int y) { body.Controls.Add(new Label { BackColor = Look.Field, Location = P(24, y), Size = S(390, 1) }); }
    // After adding or removing a row. Focus goes to the new row's time, or to "Add a time".
    void Rebuild(Slot focus)
    {
        BeginInvoke((Action)(() =>
        {
            Build();
            foreach (Control x in body.Controls) if (focus != null ? x.Tag == focus : x.Text == "Add a time") { x.Focus(); break; }
        }));
    }

    void Build()
    {
        var c = app.Engine.Cfg;
        body.SuspendLayout();
        foreach (Control old in body.Controls.Cast<Control>().ToArray()) old.Dispose();
        int y = 0;
        body.Controls.Add(new Label { Text = "Night light", Font = Look.Big, Location = P(20, y), AutoSize = true });
        y += 32;
        status = new Label { Text = app.Status(), ForeColor = Look.Soft, Location = P(22, y), Size = S(392, 38) };
        body.Controls.Add(status);
        y += 40;
        c.Slots.Sort((a, b) => a.Minute.CompareTo(b.Minute));
        foreach (var each in c.Slots)
        {
            var slot = each;
            string at = Config.TimeText(slot.Minute);
            var time = Box("Time", at, 24, y + 1, 88);
            time.Tag = slot;
            var level = Level("Strength from " + at, slot.Strength, y, v => { slot.Strength = v; app.Changed(); });
            var remove = Flat("\u00D7", "Remove " + at, 386, y, 30);
            remove.Click += (o, e) => { c.Slots.Remove(slot); app.Changed(); Rebuild(null); };
            time.Leave += (o, e) =>
            {
                int m;
                if (Config.TryTime(time.Text, out m) && m != slot.Minute && c.Slots.All(x => x.Minute != m)) { slot.Minute = m; app.Changed(); }
                time.Text = Config.TimeText(slot.Minute);
                level.AccessibleName = "Strength from " + time.Text; remove.AccessibleName = "Remove " + time.Text;
            };
            y += 38;
        }
        Flat("Add a time", "Add a time", 18, y, 88).Click += (o, e) =>
        {
            int m = 21 * 60;
            while (c.Slots.Any(x => x.Minute == m)) m = (m + 30) % 1440;
            var now = c.Current(m);
            var slot = new Slot { Minute = m, Strength = now == null ? 50 : now.Strength };
            c.Slots.Add(slot); app.Changed(); Rebuild(slot);
        };
        y += 44;
        Rule(y);
        y += 16;

        var idle = new List<Control>();
        Check("When the PC is idle for", c.Idle, 24, y, v => { c.Idle = v; foreach (var x in idle) x.Enabled = v; app.Changed(); });
        y += 34;
        var min = Box("Idle minutes", c.IdleMinutes.ToString(), 42, y + 1, 36);
        body.Controls.Add(new Label { Text = "min", Location = P(82, y), Size = S(40, 28), TextAlign = ContentAlignment.MiddleLeft });
        min.Leave += (o, e) =>
        {
            int n;
            if (int.TryParse(min.Text, out n) && n != c.IdleMinutes) { c.IdleMinutes = Config.Clamp(n, 1, 999); app.Changed(); }
            min.Text = c.IdleMinutes.ToString();
        };
        idle.Add(min); idle.Add(Level("Strength when idle", c.IdleStrength, y, v => { c.IdleStrength = v; app.Changed(); }));
        y += 36;
        Check("Only while night light is already on", c.IdleOnlyWhenOn, 42, y, v => { c.IdleOnlyWhenOn = v; app.Changed(); });   // stays enabled: Windows draws disabled text black
        y += 34;
        Check("Brightness 0 too", c.IdleDark, 42, y, v => { c.IdleDark = v; app.Changed(); });
        foreach (var x in idle) x.Enabled = c.Idle;
        y += 38;
        Rule(y);
        y += 16;
        Check("Start with Windows", App.AtLogin, 24, y, v => App.AtLogin = v);
        y += 36;
        body.Controls.Add(new Label { Text = "Click the tray icon for brightness. Double-click it for bed mode: brightness 0 and night light 100%.", ForeColor = Look.Soft, Location = P(22, y), Size = S(392, 40) });
        y += 50;
        body.Size = S(438, y);
        ClientSize = new Size(body.Width, body.Top + body.Height);
        body.ResumeLayout();
    }
}

class App : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "TwinkleNight";
    public readonly Icon Star = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
    public int Brightness = -2;         // percent, -1 when no monitor answers, -2 not read yet
    public readonly Engine Engine;
    readonly NotifyIcon tray;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer(), later = new System.Windows.Forms.Timer { Interval = 200 },
        click = new System.Windows.Forms.Timer { Interval = SystemInformation.DoubleClickTime };
    readonly SynchronizationContext ui;
    readonly Wheel wheel;
    readonly Flyout panel;
    readonly Latest lightJob = new Latest(NightLight.Set);
    SettingsWindow window;
    bool bed, dark;
    int asked;                  // goes up when the brightness changes, so a slow read from before can't undo it

    public App(bool quiet, EventWaitHandle show)
    {
        Engine = new Engine(Config.Load(), NightLight.Set, NightLight.Strength);
        ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        Screens.Settled = () => ui.Post(x => ReadBrightness(), null);
        Screens.Start();
        SystemEvents.DisplaySettingsChanged += (o, e) => Screens.Again();
        if (Engine.Cfg.BedLight >= 0)       // the last run ended in bed mode
            try { NightLight.Set(Engine.Cfg.BedLight); LightBack(); } catch (Exception) { }
        var menu = new ContextMenuStrip();
        var bedItem = new ToolStripMenuItem("Bed mode", null, (o, e) => ToggleBed());
        menu.Items.Add(bedItem);
        menu.Opening += (o, e) => bedItem.Checked = Engine.Bed;
        menu.Items.Add("Settings", null, (o, e) => Open());
        menu.Items.Add("Quit", null, (o, e) => Quit());
        tray = new NotifyIcon { Icon = new Icon(Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico"), SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
        panel = new Flyout(this);
        tray.MouseClick += (o, e) =>
        {
            // A click outside closes the panel, also when that click is on the icon: then it was meant to close it.
            if (e.Button != MouseButtons.Left || Environment.TickCount - panel.HidAt < 400) return;
            // From the box of hidden icons the panel would cover the icon, so wait until it can't be a double-click.
            Rectangle bar;
            if (Native.Taskbar(Cursor.Position, out bar)) panel.Open(); else click.Start();
        };
        tray.MouseDoubleClick += (o, e) => { if (e.Button == MouseButtons.Left) { click.Stop(); panel.Away(); ToggleBed(); } };
        click.Tick += (o, e) => { click.Stop(); panel.Open(); };
        wheel = new Wheel(tray, ReadBrightness, turn => { if (Brightness >= 0) { SetBrightness(Config.Clamp(Brightness + 5 * turn, 0, 100)); tray.Text = "Brightness " + Brightness + "%"; Refill(); } });
        timer.Tick += (o, e) => Tick();
        later.Tick += (o, e) => { later.Stop(); Save(); Tick(); };
        SystemEvents.SessionEnded += (o, e) => { LeaveBed(); if (!AtLogin) GiveBack(); };
        // Starting the app a second time opens this one's window.
        ThreadPool.RegisterWaitForSingleObject(show, (o, late) => ui.Post(x => Open(), null), null, -1, false);
        Tick();
        timer.Start();
        ReadBrightness();
        if (!quiet) Open();
    }

    // Two schedules would fight, so Windows' own one is off while this runs. Quit gives it back.
    bool TakeSchedule()
    {
        if (Engine.Cfg.Slots.Count == 0 || !NightLight.WindowsSchedule) return false;
        NightLight.WindowsSchedule = false;
        Engine.Cfg.TookSchedule = true;
        Save();
        Engine.Again();
        return true;
    }

    void Refill() { if (panel.Visible) panel.Fill(); }
    public void SetLight(int v) { lightJob.Set(v); }

    public void ToggleBed()
    {
        lightJob.Drop();
        Engine.Bed = !Engine.Bed;
        if (Engine.Bed)
            try { Engine.Cfg.BedLight = NightLight.Strength(); Engine.Cfg.BedSlider = NightLight.Slider; Save(); } catch (Exception) { }
        Tick();
    }

    // Bed mode moved the Windows slider to 100%. If Night Light is off again, put it where it was for next time.
    void LightBack()
    {
        var c = Engine.Cfg;
        try { if (c.BedSlider > 0 && !NightLight.IsOn()) NightLight.Slider = c.BedSlider; } catch (Exception) { }
        c.BedLight = c.BedSlider = -1;
        Save();
    }

    void LeaveBed()
    {
        if (Engine.Bed) { Engine.Bed = false; Tick(); }
        Screens.Leave();
    }

    void ReadBrightness()
    {
        int mine = asked;
        ThreadPool.QueueUserWorkItem(x =>
        {
            int v = Screens.Get();
            ui.Post(y => { if (mine != asked) return; Brightness = v; Refill(); }, null);
        });
    }

    public void SetBrightness(int v) { asked++; Brightness = v; Screens.Set(v); }

    void Tick()
    {
        bool took = false;
        try { took = TakeSchedule(); } catch (Exception e) { Engine.Error = e.Message; }
        // Windows turns Night Light off about a second after its schedule goes, so the strength waits for the next tick.
        if (!took) Engine.Tick(DateTime.Now, Native.IdleMs(), Native.FullScreen);
        if (Engine.Dark != dark)
        {
            dark = Engine.Dark;
            asked++;
            Brightness = dark ? 0 : -2;         // read again once the screens have settled
            Screens.Bed(dark);
        }
        if (Engine.Bed != bed)
        {
            bed = Engine.Bed;
            if (!bed) LightBack();
        }
        timer.Interval = Engine.Away ? 250 : 2000;   // quick to go back when you touch the mouse
        string s = Status();
        Refill();
        if (window != null) window.ShowStatus(s);
        s = "Night light: " + s;
        tray.Text = s.Length > 63 ? s.Substring(0, 63) : s;
    }

    // "until 11:00 AM": when what is showing now changes by itself.
    public string Until()
    {
        int m = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        Slot now = Engine.Cfg.Current(m), next = Engine.Cfg.Next(m);
        if (Engine.Bed) next = Engine.Cfg.Slots.Where(x => x.Strength == 0).OrderBy(x => (x.Minute - m + 1439) % 1440).FirstOrDefault();
        return next == null || (next == now && !Engine.Bed) ? "" : "until " + Config.TimeText(next.Minute);
    }

    public string Status()
    {
        if (Engine.Error != null) return Engine.Error;
        Slot now = Engine.Cfg.Current(DateTime.Now.Hour * 60 + DateTime.Now.Minute);
        if (now == null && !Engine.Bed) return "No times set";
        return ((Engine.Bed ? "Bed mode" : now.Strength == 0 ? "Off" : now.Strength + "%") + " " + Until()).Trim();
    }

    public void Changed() { later.Stop(); later.Start(); }

    void Save()
    {
        try { Engine.Cfg.Save(); } catch (Exception e) { Engine.Error = "Could not save: " + e.Message; }
    }

    public void Open()
    {
        if (window == null)
        {
            window = new SettingsWindow(this);
            window.FormClosed += (o, e) => window = null;
            window.Show();
        }
        window.Activate();
    }

    void GiveBack()
    {
        timer.Stop(); later.Stop();
        if (Engine.Cfg.TookSchedule)
            try { NightLight.WindowsSchedule = true; Engine.Cfg.TookSchedule = false; } catch (Exception) { }
        Save();
    }

    void Quit()
    {
        if (window != null) window.Close();
        wheel.Off();
        LeaveBed();
        GiveBack();
        tray.Dispose();
        ExitThread();
    }

    public static bool AtLogin
    {
        get { using (var r = Registry.CurrentUser.OpenSubKey(RunKey)) return r != null && r.GetValue(RunName) != null; }
        set
        {
            using (var r = Registry.CurrentUser.CreateSubKey(RunKey))
                if (value) r.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray"); else r.DeleteValue(RunName, false);
        }
    }
}

static class Program
{
    [STAThread]
    static int Main(string[] a)
    {
        if (a.Contains("--selftest")) return Test.Run();
        bool first;
        using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TwinkleNight.Show", out first))
        {
            if (!first) { show.Set(); return 0; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new App(a.Contains("--tray"), show));
            return 0;
        }
    }
}

static class Test
{
    static int bad;
    static void Is(string what, object got, object want)
    {
        bool ok = Equals(got, want);
        if (!ok) bad++;
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what + (ok ? "" : ": got " + got + ", want " + want));
    }

    static byte[] Hex(string s) { return Enumerable.Range(0, s.Length / 2).Select(i => Convert.ToByte(s.Substring(i * 2, 2), 16)).ToArray(); }

    public static int Run()
    {
        // Two values in the format of Windows 11 build 26300, with made-up times: a schedule at 1200 K, and Night Light on.
        byte[] settings = Hex("434201000A0201002A06ECA0F4BE062A2B0E28434201000201C20A00CA140E1500CA1E0E072E0F00CF28E012CA320E132E1700CA3C0E072E0C0000000000");
        byte[] state = Hex("434201000A0201002A06ECA0F4BE062A2B0E12434201001000C614B09FD1E6F89FAFEE0100000000");
        Is("settings come back byte for byte", new Record(settings).Bytes().SequenceEqual(settings), true);
        Is("state comes back byte for byte", new Record(state).Bytes().SequenceEqual(state), true);
        Is("state is on", new Record(state).Data.Has(0), true);
        foreach (int cut in new[] { 0, 3, 20, 60 })
        {
            bool refused = false;
            try { new Record(settings.Take(cut).ToArray()); } catch (Exception) { refused = true; }
            Is("cut at " + cut + " is refused", refused, true);
        }
        Is("100% is 1200 K", NightLight.ToKelvin(100), 1200);
        Is("50% is 3850 K", NightLight.ToKelvin(50), 3850);

        int m;
        foreach (var pair in new[] { "11:00 PM=1380", "11pm=1380", "23:00=1380", "11p=1380", "12am=0", "7=420", "11:00 a.m.=660" })
        {
            var w = pair.Split('=');
            Is("time " + w[0], Config.TryTime(w[0], out m) ? m : -1, int.Parse(w[1]));
        }
        Is("25:00 is refused", Config.TryTime("25:00", out m), false);

        var c = Config.Parse(new[] { "at 23:00 50", "at 11:00 0", "junk", "idle 1", "idle-minutes x" });
        Is("settings file comes back", Config.Parse(c.Text().Split(new[] { "\r\n" }, StringSplitOptions.None)).Text(), c.Text());

        int level = -1, writes = 0;
        bool game = false;
        var engine = new Engine(c, v => { level = v; writes++; }, () => level);
        Action<string, uint> at = (t, idle) => engine.Tick(DateTime.Parse("2026-12-15 " + t, CultureInfo.InvariantCulture), idle * 60000, () => game);
        at("22:59", 0); Is("off before 11 PM", level, 0);
        at("22:59", 30); Is("idle in the evening changes nothing", level, 0);
        at("23:00", 0); Is("50% at 11 PM", level, 50);
        at("23:10", 4); Is("4 minutes is not idle", level, 50);
        at("23:11", 5); Is("100% after 5 idle minutes", level, 100);
        at("23:12", 0); Is("back to 50% on input", level, 50);
        level = 70; at("23:30", 0); Is("a change by hand is kept", level, 70);
        at("23:40", 5); at("23:41", 0); Is("and comes back after idle", level, 70);
        game = true; at("23:50", 20); Is("a full screen game is not idle", level, 70);
        game = false; at("23:51", 20); Is("idle once the game closes", level, 100);
        at("03:00", 200); Is("still 100% at 3 AM", level, 100);
        at("11:00", 600); Is("off at 11 AM even if idle", level, 0);
        at("11:05", 0); Is("stays off on input", level, 0);
        int had = writes; at("12:00", 0); at("12:01", 0); Is("no writes when nothing changes", writes, had);
        at("23:02", 0); level = 0; at("23:03", 30); Is("turned off by hand: idle leaves it off", level, 0);
        level = 50; at("23:04", 30); Is("turned on by hand: idle works", level, 100);
        at("23:05", 0); level = 0; engine.Again(); at("23:06", 0); Is("set again after Windows changed it", level, 50);
        had = writes; c.Slots.Clear(); at("12:02", 0); Is("no times: leaves it alone", writes, had);

        var dim = new Engine(Config.Parse(new[] { "at 23:00 50", "at 11:00 0", "idle 1", "idle-minutes 3", "idle-strength 100", "idle-dark 1" }), v => { level = v; }, () => level);
        Action<string, uint> dt = (t, idle) => dim.Tick(DateTime.Parse("2026-12-15 " + t, CultureInfo.InvariantCulture), idle * 60000, () => false);
        dt("22:00", 30); Is("idle before 11 PM: screens stay lit", dim.Dark, false);
        dt("23:00", 0); dt("23:05", 3); Is("idle at night: brightness 0 and 100%", dim.Dark + " " + level, "True 100");
        dt("23:06", 0); Is("input: lit again at 50%", dim.Dark + " " + level, "False 50");
        dim.Cfg.IdleDark = false; dt("23:10", 3); Is("brightness option off: only the strength", dim.Dark + " " + level, "False 100");
        Is("idle-dark is saved", Config.Parse(dim.Cfg.Text().Split(new[] { "\r\n" }, StringSplitOptions.None)).IdleDark, false);

        level = -1;
        var bed = new Engine(Config.Parse(new[] { "at 23:00 50", "at 11:00 0" }), v => { level = v; writes++; }, () => level);
        Action<string> tick = t => bed.Tick(DateTime.Parse("2026-12-" + t, CultureInfo.InvariantCulture), 0, () => false);
        tick("15 22:00"); bed.Bed = true; tick("15 22:00:02"); Is("bed mode is 100% before the night starts", level, 100);
        tick("15 23:00"); Is("and stays on when it starts", level + " " + bed.Bed, "100 True");
        tick("16 10:59:59"); Is("and until the night ends", level + " " + bed.Bed, "100 True");
        tick("16 11:00:01"); Is("off at 11 AM", level + " " + bed.Bed, "0 False");
        tick("16 11:30"); bed.Bed = true; tick("16 11:30:02"); tick("16 22:00"); Is("on after 11 AM: lasts the day", level + " " + bed.Bed, "100 True");
        bed.Bed = false; tick("16 22:00:02"); Is("off by hand: back to what was showing", level, 0);
        tick("16 23:00"); level = 65; bed.Bed = true; tick("17 00:10"); bed.Bed = false; tick("17 00:11"); Is("back to a strength set by hand", level, 65);
        bed.Bed = true; tick("17 00:12"); tick("20 09:00"); Is("off if the PC slept through 11 AM", level + " " + bed.Bed, "65 False");
        had = writes; tick("20 09:01"); Is("then no more writes", writes, had);

        var wheel = new Notches();
        Is("a full notch counts once", wheel.Add(120) + " " + wheel.Add(-120), "1 -1");
        Is("small steps add up", wheel.Add(50) + " " + wheel.Add(50) + " " + wheel.Add(50) + " " + wheel.Add(90), "0 0 1 1");

        bool fail = true; level = 0;
        var broken = new Engine(Config.Parse(new[] { "at 00:00 50" }), v => { if (fail) throw new Exception("no"); level = v; }, () => level);
        broken.Tick(DateTime.Now, 0, () => false); Is("a failed write is reported", broken.Error, "no");
        fail = false; broken.Tick(DateTime.Now, 0, () => false); Is("and tried again", level + " " + broken.Error, "50 ");
        Console.WriteLine(bad == 0 ? "all passed" : bad + " failed");
        return bad;
    }
}
