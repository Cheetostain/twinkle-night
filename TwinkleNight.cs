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

// One rule: a window of time on some days, always or once the PC is idle, with a brightness and a night light.
class Rule
{
    public bool On = true;
    public string Name = "";
    // Days: one bit per day the window starts on, Sunday is 1. Idle: 0 for always, else minutes. Bright, Light: -1 leaves
    // it as is; Light 0 is off.
    public int From = 23 * 60, To = 11 * 60, Days = 127, Idle, Bright = -1, Light = -1;
    static readonly string[] Short = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };

    public bool Does { get { return Bright >= 0 || Light >= 0; } }

    // When the window that holds t started, or MinValue. A window holds its start but not its end, so 23:00 to 11:00 and
    // 11:00 to 23:00 never overlap. From == To is all day. Wall clock time, so a night with a clock change just works.
    public DateTime Began(DateTime t)
    {
        int m = t.Hour * 60 + t.Minute;
        if (From < To ? m < From || m >= To : From > To && m >= To && m < From) return DateTime.MinValue;
        var day = m < From ? t.Date.AddDays(-1) : t.Date;
        return (Days >> (int)day.DayOfWeek & 1) != 0 ? day.AddMinutes(From) : DateTime.MinValue;
    }

    public bool Covers(DateTime t) { return Began(t) != DateTime.MinValue; }

    // The end of the window that holds t.
    public DateTime Ends(DateTime t)
    {
        var d = Began(t).Date;
        return From < To ? d.AddMinutes(To) : d.AddDays(1).AddMinutes(To);
    }

    // When the next window starts after t, or MaxValue on no day.
    public DateTime Next(DateTime t)
    {
        for (int i = 0; i < 8; i++)
        {
            var s = t.Date.AddDays(i).AddMinutes(From);
            if (s > t && (Days >> (int)s.DayOfWeek & 1) != 0) return s;
        }
        return DateTime.MaxValue;
    }

    // What it does, the way a person would say it: "Mon to Fri nights, 10 PM to 8 AM: after 3 min away, brightness 0%".
    // A window that crosses midnight says nights, so the days read as the nights it starts on.
    public string Sentence()
    {
        var f = CultureInfo.CurrentCulture.DateTimeFormat;
        var a = f.AbbreviatedDayNames;
        bool night = From > To;
        string days = Days == 127 ? (night ? "Every night" : "Every day") : Days == 62 ? (night ? a[1] + " to " + a[5] + " nights" : "Weekdays")
            : Days == 65 ? (night ? a[6] + " and " + a[0] + " nights" : "Weekends") : Days == 0 ? "No days picked"
            : string.Join(", ", Enumerable.Range(0, 7).Select(j => ((int)f.FirstDayOfWeek + j) % 7).Where(d => (Days >> d & 1) != 0).Select(d => a[d])) + (night ? " nights" : "");
        string time = From != To ? Config.Short(From) + " to " + Config.Short(To) : Days == 127 || From == 0 ? "all day" : "24 hours from " + Config.Short(From);
        return days + ", " + time + ": " + (Idle > 0 ? "after " + Idle + " min away, " : "") + (Does ? Effect(true, true) : "does nothing yet");
    }

    public string Effect(bool bright, bool light)
    {
        var s = new List<string>();
        // No-break spaces, so a line never ends between the words and their value.
        if (bright && Bright >= 0) s.Add("brightness\u00a0" + Bright + "%");
        if (light && Light >= 0) s.Add(Light == 0 ? "night\u00a0light\u00a0off" : "night\u00a0light\u00a0" + Light + "%");
        return s.Count == 0 ? "changes nothing" : string.Join(" and ", s);
    }

    public Rule Copy() { return (Rule)MemberwiseClone(); }

    // rule on 23:00-11:00 days=every when=idle-3min brightness=0 light=100 name=Bed time
    public string Line()
    {
        return string.Format(CultureInfo.InvariantCulture, "rule {0} {1:00}:{2:00}-{3:00}:{4:00} days={5} when={6} brightness={7} light={8}{9}",
            On ? "on" : "off", From / 60, From % 60, To / 60, To % 60, DayText(), Idle > 0 ? "idle-" + Idle + "min" : "always",
            Bright < 0 ? "as-is" : Bright.ToString(CultureInfo.InvariantCulture), Light < 0 ? "as-is" : Light == 0 ? "off" : Light.ToString(CultureInfo.InvariantCulture),
            Name == "" ? "" : " name=" + Name);
    }

    string DayText()
    {
        if (Days == 127) return "every";
        if (Days == 62) return "weekdays";
        if (Days == 65) return "weekends";
        if (Days == 0) return "none";
        return string.Join(",", Enumerable.Range(0, 7).Where(d => (Days >> d & 1) != 0).Select(d => Short[d]));
    }

    // Null for a line that isn't a rule or has no times.
    public static Rule Parse(string line)
    {
        var r = new Rule();
        int cut = line.IndexOf(" name=");
        if (cut >= 0) { r.Name = line.Substring(cut + 6); line = line.Substring(0, cut); }
        var w = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (w.Length < 3 || w[0] != "rule") return null;
        r.On = w[1] != "off";
        var t = w[2].Split('-');
        if (t.Length != 2 || !Config.TryTime(t[0], out r.From) || !Config.TryTime(t[1], out r.To)) return null;
        foreach (var x in w.Skip(3))
        {
            int eq = x.IndexOf('='), n;
            if (eq < 0) continue;
            string k = x.Substring(0, eq), v = x.Substring(eq + 1);
            if (k == "days")
            {
                r.Days = v == "every" ? 127 : v == "weekdays" ? 62 : v == "weekends" ? 65 : 0;
                foreach (var d in v.Split(',')) if (Array.IndexOf(Short, d) >= 0) r.Days |= 1 << Array.IndexOf(Short, d);
            }
            else if (k == "when") r.Idle = v.StartsWith("idle-") && v.EndsWith("min") && int.TryParse(v.Substring(5, v.Length - 8), out n) ? Config.Clamp(n, 1, 999) : 0;
            else if (k == "brightness") r.Bright = int.TryParse(v, out n) ? Config.Clamp(n, 0, 100) : -1;
            else if (k == "light") r.Light = v == "off" ? 0 : int.TryParse(v, out n) ? Config.Clamp(n, 0, 100) : -1;
        }
        return r;
    }
}

class Config
{
    public List<Rule> Rules = new List<Rule>();
    public bool TookSchedule, Upgraded;     // Upgraded: read from the old format, so it gets saved in the new one
    public bool RuleLight;      // a rule or bed mode has night light on, so it goes off if the app starts with no rule
    public int BedLight = -1, BedSlider = -1;   // Night Light before bed mode, -1 outside it
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TwinkleNight");
    static readonly string FilePath = Path.Combine(Folder, "settings.txt");
    public static readonly string[] Defaults = {
        "rule on 23:00-11:00 days=every when=always brightness=as-is light=50",
        "rule off 23:00-11:00 days=every when=idle-5min brightness=0 light=100" };

    public static Config Load()
    {
        var lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0];
        return Parse(lines.Any(x => x.StartsWith("took-windows-schedule ")) ? lines : Defaults);   // new or damaged
    }

    public static Config Parse(IEnumerable<string> lines)
    {
        var c = new Config();
        var times = new SortedDictionary<int, int>();       // the old format, see Upgrade
        int idle = -1, minutes = 5, strength = 100;
        bool onlyWhenOn = true, dark = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("rule ")) { var r = Rule.Parse(line); if (r != null) c.Rules.Add(r); continue; }
            var w = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int m, n;
            if (w.Length == 3 && w[0] == "at" && TryTime(w[1], out m) && int.TryParse(w[2], out n)) times[m] = Clamp(n, 0, 100);
            else if (w.Length == 2 && int.TryParse(w[1], out n))
            {
                if (w[0] == "idle") idle = n != 0 ? 1 : 0;
                else if (w[0] == "idle-minutes") minutes = Clamp(n, 1, 999);
                else if (w[0] == "idle-strength") strength = Clamp(n, 0, 100);
                else if (w[0] == "idle-only-when-on") onlyWhenOn = n != 0;
                else if (w[0] == "idle-dark") dark = n != 0;
                else if (w[0] == "took-windows-schedule") c.TookSchedule = n != 0;
                else if (w[0] == "rule-light") c.RuleLight = n != 0;
                else if (w[0] == "bed-light") c.BedLight = Clamp(n, -1, 100);
                else if (w[0] == "bed-slider") c.BedSlider = Clamp(n, -1, 100);
            }
        }
        if (c.Rules.Count == 0 && (times.Count > 0 || idle >= 0)) { c.Upgrade(times, idle, minutes, strength, onlyWhenOn, dark); c.Upgraded = true; }
        return c;
    }

    // The old format had night light times ("at 23:00 50" holds until the next time) and one idle option. Each time with
    // a strength becomes an always rule up to the next time. The idle option becomes an idle rule over the same nights, or
    // all day if it didn't wait for night light to be on.
    void Upgrade(SortedDictionary<int, int> times, int idle, int minutes, int strength, bool onlyWhenOn, bool dark)
    {
        var at = times.Keys.ToList();
        int n = at.Count;
        for (int i = 0; i < n; i++)
            if (times[at[i]] > 0) Rules.Add(new Rule { From = at[i], To = at[(i + 1) % n], Light = times[at[i]] });
        if (idle < 0) return;
        Func<int, int, Rule> make = (from, to) => new Rule { On = idle == 1, From = from, To = to, Idle = minutes, Light = strength, Bright = dark ? 0 : -1 };
        if (!onlyWhenOn || !times.Values.Contains(0)) { Rules.Add(make(0, 0)); return; }
        for (int i = 0; i < n; i++)
        {
            if (times[at[i]] == 0 || times[at[(i + n - 1) % n]] > 0) continue;     // only where a night starts
            int j = i;
            while (times[at[j]] > 0) j = (j + 1) % n;
            Rules.Add(make(at[i], at[j]));
        }
    }

    public string Text()
    {
        var s = new StringBuilder();
        foreach (var r in Rules) s.Append(r.Line()).Append("\r\n");
        s.AppendFormat(CultureInfo.InvariantCulture, "took-windows-schedule {0}\r\nbed-light {1}\r\nbed-slider {2}\r\nrule-light {3}\r\n", TookSchedule ? 1 : 0, BedLight, BedSlider, RuleLight ? 1 : 0);
        return s.ToString();
    }

    public void Save() { Write(FilePath, Text()); }

    // A power cut leaves the old file or the new one, never half of one.
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".new";
        var data = Encoding.UTF8.GetBytes(text);
        using (var f = new FileStream(tmp, FileMode.Create)) { f.Write(data, 0, data.Length); f.Flush(true); }
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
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
    // "11 PM" on the hour where the clock has AM and PM, else as TimeText.
    public static string Short(int minute)
    {
        var s = TimeText(minute);
        return minute % 60 == 0 && CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains("t") ? s.Replace(":00", "") : s;
    }
    // "11:00 AM", with the day when it is a day or more away.
    public static string When(DateTime t, DateTime now) { return (t - now >= TimeSpan.FromHours(24) ? t.ToString("ddd") + " " : "") + t.ToString("t"); }
    public static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }
}

// One setting the rules decide: night light or brightness. The rules give a base value (always rules) and a top value
// (an idle rule or bed mode), -1 for none. It only acts when one of them changes, so a change made by hand stays until then.
class Channel
{
    public const int Nothing = -2, Release = -1, Recall = -3;
    int b = -2, t = -1;         // -2: not known yet, at the start
    bool stale;                 // the base changed under the top value, so what showed before it is out of date
    public bool Force;          // set the value again even if it didn't change

    // What to do: a value to set, Recall (put back what showed when the top value started), Release (no rule wants it
    // any more: give it back) or Nothing. starts: the top value starts now, so keep what shows for Recall.
    public int Step(int nb, int nt, out bool starts)
    {
        int ob = b, ot = t;
        b = nb; t = nt;
        starts = nt >= 0 && ot < 0;
        if (starts) stale = nb != ob;
        else if (nb != ob) stale = true;
        int a = Nothing;
        if (nt >= 0) { if (nt != ot) a = nt; }
        else if (ot >= 0) a = !stale ? Recall : nb >= 0 ? nb : Release;
        else if (nb != ob) a = nb >= 0 ? nb : Release;
        if (Force && a == Nothing && (nt >= 0 || nb >= 0)) a = nt >= 0 ? nt : nb;
        Force = false;
        return a;
    }

    public Channel Copy() { return (Channel)MemberwiseClone(); }
}

// Decides night light and brightness from the rules. An idle rule beats an always rule, and among the same kind the
// lower one in the list wins. Bed mode beats every rule, and it also works while the rules are paused.
class Engine
{
    public readonly Config Cfg;
    public bool Away, Bed;      // Bed: brightness 0 and night light 100% until it is switched off or the night ends
    public DateTime BedEnds, Paused = DateTime.MinValue;   // Paused: rules are off until then
    public Rule LightRule, BrightRule;      // what decided each at the last tick, null for nothing
    public string Error;
    Channel light = new Channel(), bright = new Channel();
    int under = -1, wrote = -1;     // night light when an idle rule or bed mode started; the last strength set
    bool bedOn;
    readonly Action<int> set;
    readonly Func<int> get;
    readonly Action<int, bool> screens;     // a percent, Channel.Recall or Channel.Release; true when it is a top value

    public Engine(Config cfg, Action<int> set, Func<int> get, Action<int, bool> screens)
    {
        Cfg = cfg; this.set = set; this.get = get; this.screens = screens;
        if (cfg.RuleLight) wrote = 100;     // the last run left a rule's night light on: the first tick with no rule turns it off
    }

    public bool IsPaused(DateTime now) { return now < Paused; }

    // Windows changed Night Light behind our back: set it again on the next tick.
    public void Again() { light.Force = true; }

    public void Tick(DateTime now, uint idleMs, Func<bool> fullScreen)
    {
        if (Bed != bedOn) { bedOn = Bed; if (Bed) BedEnds = NightEnd(now); }
        if (Bed && now >= BedEnds) Bed = bedOn = false;
        Rule lb = null, lt = null, bb = null, bt = null;
        bool away = false, paused = IsPaused(now);
        bool? full = null;
        foreach (var r in Cfg.Rules)
        {
            if (paused || !r.On || !r.Does || !r.Covers(now)) continue;
            if (r.Idle > 0)
            {
                if (idleMs < r.Idle * 60000u) continue;
                // A game or a film sends no mouse or keyboard input. Once idle, a full screen saver can't wake it.
                if (!Away && (full ?? (full = fullScreen()).Value)) continue;
                away = true;
            }
            if (r.Light >= 0) { if (r.Idle > 0) lt = r; else lb = r; }
            if (r.Bright >= 0) { if (r.Idle > 0) bt = r; else bb = r; }
        }
        Away = away;
        LightRule = lt ?? lb; BrightRule = bt ?? bb;
        bool starts;
        int a = bright.Step(bb == null ? -1 : bb.Bright, Bed ? 0 : bt == null ? -1 : bt.Bright, out starts);
        if (a == Channel.Recall && bb == null) a = Channel.Release;   // nothing was under it but the brightness from before the rules
        if (a != Channel.Nothing) screens(a, a >= 0 && (Bed || bt != null));
        var was = light.Copy();
        try
        {
            a = light.Step(lb == null ? -1 : lb.Light, Bed ? 100 : lt == null ? -1 : lt.Light, out starts);
            if (starts) under = get();
            if (a == Channel.Recall) a = under;
            else if (a == Channel.Release) a = wrote > 0 ? 0 : Channel.Nothing;    // off, if a rule had turned it on
            if (a >= 0) { set(a); wrote = a; }
            // Kept on disk for a restart. A strength put back with no rule and no bed mode is one set by hand.
            Cfg.RuleLight = wrote > 0 && (lb != null || lt != null || Bed);
            Error = null;
        }
        catch (Exception e) { light = was; Error = e.Message; }  // the next tick tries again
    }

    // Bed mode ends with its night: where the always rule with night light on that holds its start ends, else at 11 AM.
    DateTime NightEnd(DateTime now)
    {
        var r = Cfg.Rules.LastOrDefault(x => x.On && x.Idle == 0 && x.Light > 0 && x.Covers(now));
        if (r != null) return r.Ends(now);
        var t = now.Date.AddHours(11);
        return t > now ? t : t.AddDays(1);
    }

    // Where "Pause until" stops: when the rules running now end. When none is, it skips the coming night: the end of the
    // windows that start before the next 6 AM, or 6 AM if none does.
    public DateTime PauseEnd(DateTime now)
    {
        var ends = Cfg.Rules.Where(r => r.On && r.Does && r.Covers(now)).Select(r => r.Ends(now)).ToList();
        if (ends.Count > 0) return ends.Max();
        var t = now.Date.AddHours(6);
        if (t <= now) t = t.AddDays(1);
        return Cfg.Rules.Where(r => r.On && r.Does && r.Next(now) < t).Select(r => r.Ends(r.Next(now))).DefaultIfEmpty(t).Max();
    }

    // When a rule stops by itself, also across windows that follow on, as all day ones do. MaxValue: not this week.
    public static DateTime Until(Rule r, DateTime now)
    {
        if (!r.Covers(now)) return now;
        var t = r.Ends(now);
        for (int i = 0; i < 8; i++, t = r.Ends(t)) if (!r.Covers(t)) return t;
        return DateTime.MaxValue;
    }

    // "Night light 50% until 11:00 AM", for the tray icon and the settings window.
    public string Status(DateTime now)
    {
        if (Error != null) return Error;
        if (Bed) return "Bed mode until " + Config.When(BedEnds, now);
        if (IsPaused(now)) return "Rules paused until " + Config.When(Paused, now);
        Rule l = LightRule, b = BrightRule;
        if (l == null && b == null)
        {
            // An idle rule that covers now but isn't idle yet: the one that comes first, the lower one on a tie.
            var idle = Cfg.Rules.Where(r => r.On && r.Does && r.Idle > 0 && r.Covers(now)).Reverse().OrderBy(r => r.Idle).FirstOrDefault();
            if (idle != null)
            {
                var w = (idle.Name != "" ? idle.Name + ": " : "Ready: ") + idle.Effect(true, true) + " once you're away " + idle.Idle + " min";
                return char.ToUpper(w[0]) + w.Substring(1);
            }
            var next = Cfg.Rules.Where(r => r.On && r.Does).Select(r => r.Next(now)).DefaultIfEmpty(DateTime.MaxValue).Min();
            return next == DateTime.MaxValue ? "No rules on" : "No rule now. Next at " + Config.When(next, now);
        }
        string s = l == null ? "" : Part(l, l == b, true, now);
        if (b != null && b != l) s += (s == "" ? "" : ". ") + Part(b, true, false, now);
        return s;
    }

    static string Part(Rule r, bool bright, bool light, DateTime now)
    {
        var until = Until(r, now);
        string s = (r.Name != "" ? r.Name + ": " : r.Idle > 0 ? "Away: " : "") + r.Effect(bright, light)
            + (r.Idle > 0 ? " until you're back" : until == DateTime.MaxValue ? "" : " until " + Config.When(until, now));
        return char.ToUpper(s[0]) + s.Substring(1);
    }

    // The short note next to a slider in the panel.
    public string Note(bool forLight, DateTime now)
    {
        if (Bed) return "bed mode until " + Config.When(BedEnds, now);
        if (IsPaused(now)) return "rules paused";
        var r = forLight ? LightRule : BrightRule;
        if (r == null) return "";
        var until = Until(r, now);
        return r.Idle > 0 ? "away" : until == DateTime.MaxValue ? "" : "until " + Config.When(until, now);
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
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string id);
    [StructLayout(LayoutKind.Sequential)] struct Pad { public uint Packet; public ushort Buttons; public byte Left, Right; public short LX, LY, RX, RY; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, out Pad p);
    static readonly Pad[] pads = new Pad[4];
    static int padAt = Environment.TickCount;
    static bool noPads;

    public static uint IdleMs()
    {
        var i = new LastInput { Size = 8 };
        uint ms = GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Tick) : 0;
        return Math.Min(ms, PadIdleMs());
    }

    // Windows doesn't count a game controller as input. A button, a trigger or a stick past its dead zone counts here, so
    // a game in a window isn't idle. Small drift of a stick at rest doesn't count.
    static uint PadIdleMs()
    {
        if (!noPads)
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    Pad p, o = pads[i];
                    if (XInputGetState(i, out p) != 0) continue;
                    if (p.Buttons != o.Buttons || Math.Abs(p.Left - o.Left) > 30 || Math.Abs(p.Right - o.Right) > 30
                        || Math.Abs(p.LX - o.LX) > 8000 || Math.Abs(p.LY - o.LY) > 8000 || Math.Abs(p.RX - o.RX) > 8000 || Math.Abs(p.RY - o.RY) > 8000)
                    { pads[i] = p; padAt = Environment.TickCount; }
                }
            }
            catch (Exception) { noPads = true; }   // no xinput1_4.dll
        return unchecked((uint)(Environment.TickCount - padAt));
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
// don't answer, so all of it runs on one thread that tries again. What each monitor was at before the rules or bed mode
// changed it is kept in a file until it is back, so a crash or a power cut can't leave the screens dark for good.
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

    // The monitors and how to talk to them. The tests put pretend ones here.
    public delegate bool Reader(IntPtr h, out uint min, out uint now, out uint max);
    public static Action<Action<string, bool, IntPtr>> Monitors = All;
    public static Reader Read = GetMonitorBrightness;
    public static Func<IntPtr, uint, bool> Write = SetMonitorBrightness;
    public static int Settle = 80;
    public static string FilePath = Path.Combine(Config.Folder, "before-bed.txt");

    // Monitor id, raw brightness. before: from before the rules or bed mode, kept in the file. under: what showed under an
    // idle rule or bed mode, to put back after it.
    static readonly Dictionary<string, uint> before = new Dictionary<string, uint>(), under = new Dictionary<string, uint>();
    static readonly HashSet<string> reached = new HashSet<string>();     // got the current goal: brightness set by hand since then stays
    static readonly object io = new object(), want = new object();
    public static Action Settled;       // what is wanted is done on every screen that answers
    static readonly AutoResetEvent go = new AutoResetEvent(false);
    static int goal = Channel.Release, level = -1, gen, seen, topGen, topSeen;
    static bool top, changed;

    public static void Start()
    {
        Load();
        lock (want) changed = before.Count > 0;
        if (changed) go.Set();
        new Thread(Work) { IsBackground = true, Name = "screens" }.Start();
    }

    // What a crash left in the file. It goes back on the screens unless a rule wants them otherwise, and then it is
    // still what they get at the end.
    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var w = line.Split(new[] { ' ' }, 2);
                    uint v;
                    if (w.Length == 2 && uint.TryParse(w[0], out v)) lock (io) before[w[1]] = v;
                }
        }
        catch (Exception) { }       // unreadable: start without it
    }

    // What the rules want: a percent on every screen, Channel.Recall to put back what showed before an idle rule or bed
    // mode, or Channel.Release for the brightness from before the rules. onTop: v comes from an idle rule or bed mode, so
    // what shows under it is kept for Recall.
    public static void Want(int v, bool onTop)
    {
        lock (want) { if (onTop && !top) topGen++; goal = v; top = onTop; gen++; changed = true; }
        go.Set();
    }

    // A screen was plugged in, switched on or woke up: it may still need the goal, or its old brightness.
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
                if (!Read(h, out min, out now, out max) || max <= min) return;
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
        lock (want) { goal = Channel.Release; top = false; gen++; changed = false; level = -1; }
        try { for (int i = 0; i < 4 && !Back(before); i++) Thread.Sleep(150); } catch (Exception) { }
    }

    static void Work()
    {
        int tries = 0, wait = -1;
        while (true)
        {
            if (go.WaitOne(wait)) tries = 0;
            wait = Pass(tries >= 8) ? -1 : tries < 8 ? 400 : tries < 200 ? 5000 : 60000;
            tries++;
        }
    }

    // One go at what is wanted. False while something is left to try again. giveUp: a monitor without DDC/CI never
    // answers, so setting a level stops trying. Putting old values back never does: the screens may be asleep.
    public static bool Pass(bool giveUp)
    {
        int g, v, n, tn;
        bool c, t;
        lock (want) { g = goal; v = level; c = changed; t = top; n = gen; tn = topGen; changed = false; level = -1; }
        bool done = true, set = true;
        try
        {
            lock (io)
            {
                if (n != seen) { reached.Clear(); seen = n; }
                if (tn != topSeen) { under.Clear(); topSeen = tn; }
            }
            if (v >= 0)
                Each((id, primary, h) =>
                {
                    uint min, now, max;
                    if (!Read(h, out min, out now, out max) || !Put(h, Raw(min, max, v))) set = false;
                    else if (!t && before.Remove(id)) Keep();   // set by hand: that wins over what was there before the rules
                });
            if (c) done = g >= 0 ? To(g, t, n) : Back(g == Channel.Recall ? under : before);
            if (c && done && Settled != null) Settled();
        }
        catch (Exception) { done = !c; set = v < 0; }
        if (g >= 0 && giveUp) done = true;
        if (giveUp) set = true;
        lock (want)
        {
            if (!done) changed = true;
            if (!set && level < 0 && gen == n) level = v;
        }
        return done && set;
    }

    static uint Raw(uint min, uint max, int percent) { return min + (uint)Math.Round((max - min) * percent / 100.0); }

    // Monitors drop commands that come too fast, so look whether it took. While a slider is moving the next value is
    // already waiting and the check would only slow it down.
    static bool Put(IntPtr h, uint v)
    {
        if (!Write(h, v)) return false;
        lock (want) if (level >= 0) return true;
        Thread.Sleep(Settle);
        uint min, now, max;
        return Read(h, out min, out now, out max) && now == v;
    }

    static bool To(int g, bool t, int n)
    {
        bool all = true;
        Each((id, primary, h) =>
        {
            uint min, now, max;
            lock (want) if (gen != n) return;      // something newer waits
            if (reached.Contains(id)) return;
            if (!Read(h, out min, out now, out max)) { all = false; return; }
            uint raw = Raw(min, max, g);
            // Only the first value seen is kept: on a second try the screen may be partway there, and going from one
            // rule to the next must not keep the first rule's value, or each night would end a little darker.
            if (now != raw && !before.ContainsKey(id)) { before[id] = now; Keep(); }
            if (t && !under.ContainsKey(id)) under[id] = now;
            if (now == raw || Put(h, raw)) reached.Add(id); else all = false;
        });
        return all;
    }

    // Puts back the values in d: those from before the rules (also after a crash), or those under an idle rule or bed mode.
    static bool Back(Dictionary<string, uint> d)
    {
        lock (io)
        {
            if (d.Count == 0) return true;
            Each((id, primary, h) =>
            {
                uint v;
                if (d.TryGetValue(id, out v) && Put(h, v)) d.Remove(id);
            });
            if (d == before) Keep();
            return d.Count == 0;
        }
    }

    static void Keep()
    {
        if (before.Count == 0) File.Delete(FilePath);
        else Config.Write(FilePath, string.Join("\r\n", before.Select(x => x.Value + " " + x.Key)));
    }

    static void Each(Action<string, bool, IntPtr> f) { lock (io) Monitors(f); }

    static void All(Action<string, bool, IntPtr> f)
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
        Ink = Color.FromArgb(242, 238, 232), Soft = Color.FromArgb(176, 169, 160), Foot = Color.FromArgb(20, 19, 18), Warm = Color.FromArgb(255, 164, 72),
        Open = Color.FromArgb(38, 36, 34), Dim = Color.FromArgb(140, 134, 126), Red = Color.FromArgb(255, 130, 112);
    public static readonly Font Text = new Font("Segoe UI", 10f), Head = new Font("Segoe UI Semibold", 10f), Big = new Font("Segoe UI Semibold", 15f);
}

class Slider : Control
{
    int level;
    public int Min;
    public bool Wheel = true;   // off where the wheel should scroll the window instead
    public event Action Changed;
    public int Value
    {
        get { return level; }
        set
        {
            int v = Config.Clamp(value, Min, 100);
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
    protected override void OnMouseWheel(MouseEventArgs e) { if (Wheel) Value += notches.Add(e.Delta) * 5; else base.OnMouseWheel(e); }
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
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, on ? Look.Back : Enabled ? ForeColor : Look.Edge, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

// An on/off switch, with its words to the right when it has any.
class Switch : CheckBox
{
    public Switch() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int h = Height - 4, w = h * 9 / 5, d = h - 6, x = Checked ? w + 2 - 3 - d : 5;
        using (var p = new GraphicsPath())
        {
            p.AddArc(2, 2, h, h, 90, 180); p.AddArc(w + 2 - h, 2, h, h, 270, 180); p.CloseFigure();
            using (var b = new SolidBrush(Checked ? Look.Warm : Look.Field)) g.FillPath(b, p);
            using (var pen = new Pen(Focused && ShowFocusCues ? Look.Ink : Checked ? Look.Warm : Look.Edge, Focused && ShowFocusCues ? 2 : 1)) g.DrawPath(pen, p);
        }
        using (var b = new SolidBrush(Checked ? Look.Back : Look.Soft)) g.FillEllipse(b, x, 5, d, d);
        if (Text != "") TextRenderer.DrawText(g, Text, Font, new Rectangle(w + 12, 0, Width - w - 12, Height), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}

// One rule in the list: its label, what it does in words, and what it is doing now. Click it to open its settings.
class RuleRow : Button
{
    public string Head = "", Line = "", Now = "";
    public bool Open, On = true, Lit;      // Lit: deciding something now
    bool over;
    readonly float k;

    public RuleRow(float k) { this.k = k; Cursor = Cursors.Hand; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }

    class Acc : ButtonBaseAccessibleObject
    {
        readonly RuleRow r;
        public Acc(RuleRow r) : base(r) { this.r = r; }
        public override AccessibleStates State { get { return base.State | (r.Open ? AccessibleStates.Expanded : AccessibleStates.Collapsed); } }
    }
    protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
    protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

    public void Set(string head, string line, string now, bool on, bool lit)
    {
        if (head == Head && line == Line && now == Now && on == On && lit == Lit) return;
        Head = head; Line = line; Now = now; On = on; Lit = lit;
        Invalidate();
    }

    // The height the words need.
    public int Fit() { return Lay(null); }

    int Lay(Graphics g)
    {
        int x = (int)(70 * k), w = Width - x - (int)(64 * k), y = (int)(10 * k);
        Color ink = On ? Look.Ink : Look.Soft, soft = On ? Look.Soft : Look.Dim;
        if (Head != "") y = Part(g, Head, Look.Head, ink, x, y, w, false);
        y = Part(g, Line, Head != "" ? Look.Text : Look.Head, Head != "" ? soft : ink, x, y, w, true);
        y = Part(g, Now, Look.Text, Lit && On ? Look.Warm : soft, x, y + (int)(2 * k), w, false);
        return y + (int)(10 * k);
    }

    static int Part(Graphics g, string s, Font f, Color c, int x, int y, int w, bool wrap)
    {
        var fl = TextFormatFlags.NoPrefix | (wrap ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        int h = wrap ? TextRenderer.MeasureText(s, f, new Size(w, 9999), fl).Height : f.Height;
        if (g != null) TextRenderer.DrawText(g, s, f, new Rectangle(x, y, w, h), c, fl);
        return y + h;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        Lay(g);
        TextRenderer.DrawText(g, Open ? "Done" : "Edit", Look.Text, new Rectangle(Width - (int)(64 * k), (int)(10 * k), (int)(50 * k), Look.Head.Height),
            over || Focused ? Look.Ink : Look.Soft, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) using (var p = new Pen(Look.Warm, 2)) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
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
        bright = Row("Brightness", 14, "0%", out brightText, out brightNote, app.SetBrightness);
        light = Row("Night light", 80, "Off", out lightText, out lightNote, v => { moved = Environment.TickCount; app.SetLight(v); });
        var foot = new Panel { BackColor = Look.Foot, Location = P(0, 150), Size = S(340, 58) };
        Controls.Add(foot);
        bed = new RoundButton { Text = "Bed mode", Location = P(14, 12), Size = S(152, 34) };
        bed.Click += (o, e) => { if (!app.Engine.Bed) Away(); app.ToggleBed(); };
        var more = new RoundButton { Text = "Rules", Location = P(174, 12), Size = S(152, 34) };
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

    Slider Row(string name, int y, string zero, out Label text, out Label note, Action<int> set)
    {
        var title = new Label { Text = name, Location = P(16, y), AutoSize = true };
        Controls.Add(title);
        var n = new Label { ForeColor = Look.Soft, Location = new Point(title.Right + (int)(4 * k), title.Top), AutoSize = true };
        var t = new Label { Font = Look.Big, Location = P(262, y + 22), Size = S(66, 32), TextAlign = ContentAlignment.MiddleRight };
        var s = new Slider(name, 0) { Location = P(11, y + 24), Size = S(250, 30) };
        s.Changed += () => { t.Text = s.Value == 0 ? zero : s.Value + "%"; if (!showing) set(s.Value); };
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
        brightNote.Text = v == -1 ? "no screen answers" : app.Engine.Note(false, DateTime.Now);
        if (!light.Capture && Environment.TickCount - moved > 1000)
            try { light.Value = NightLight.Strength(); } catch (Exception) { }
        lightText.Text = light.Value == 0 ? "Off" : light.Value + "%";
        lightNote.Text = app.Engine.Note(true, DateTime.Now);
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

// A dark list that leaves the mouse wheel to the window, so scrolling past it can't change it. Windows draws the
// arrow and the frame light, so they are drawn again on top.
class Choice : ComboBox
{
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20A && !DroppedDown && Parent != null) { Native.SendMessage(Parent.Handle, m.Msg, m.WParam, m.LParam); return; }
        base.WndProc(ref m);
        if (m.Msg == 0x0F) Frame();
    }

    void Frame()
    {
        using (var g = Graphics.FromHwnd(Handle))
        {
            int w = SystemInformation.HorizontalScrollBarArrowWidth, cx = Width - w / 2 - 2, cy = Height / 2, d = Math.Max(3, Height / 7);
            using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, Width - w - 2, 1, w + 1, Height - 2);
            using (var p = new Pen(Look.Edge)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new Pen(Look.Soft, Math.Max(1.5f, Height / 16f))) g.DrawLines(p, new[] { new Point(cx - d, cy - d / 2), new Point(cx, cy + d / 2), new Point(cx + d, cy - d / 2) });
        }
    }
}

class SettingsWindow : Form
{
    readonly App app;
    Label status;
    RoundButton pause;
    readonly Label saved;
    readonly RoundButton undo;
    readonly Panel body = new Panel { AutoScroll = true }, foot = new Panel { BackColor = Look.Foot };
    readonly HashSet<Rule> picking = new HashSet<Rule>();   // rules that show a button per day
    readonly Dictionary<Rule, RuleRow> rows = new Dictionary<Rule, RuleRow>();
    readonly System.Windows.Forms.Timer calm = new System.Windows.Forms.Timer { Interval = 2000 };   // how long "Saved" shows
    readonly ToolTip tips = new ToolTip();
    Control into;               // where the helpers put what they make: the list, or the open rule's settings
    Rule open, gone;            // the rule whose settings show; the one just deleted, for Undo
    int goneAt;
    readonly float k;
    const int Lane = 30;        // the height of one line of settings
    const string Quiet = "Changes save as you make them.";

    public SettingsWindow(App app)
    {
        this.app = app;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) k = g.DpiX / 96f;
        Text = "Twinkle Night"; Icon = app.Star; Font = Look.Text; BackColor = Look.Back; ForeColor = Look.Ink;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        body.HandleCreated += (o, e) => Native.SetWindowTheme(body.Handle, "DarkMode_Explorer", null);   // a dark scroll bar
        Controls.Add(body); Controls.Add(foot);
        foot.Size = S(458, 48);
        into = foot;
        var login = Add(new Switch { Text = "Start with Windows", AccessibleName = "Start with Windows", Checked = App.AtLogin, Size = S(200, 26) }, 22, 9);
        login.CheckedChanged += (o, e) => App.AtLogin = login.Checked;
        saved = Add(new Label { Text = Quiet, ForeColor = Look.Soft, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, Size = S(222, Lane), Anchor = AnchorStyles.Top | AnchorStyles.Right }, 222, 9);
        undo = Add(new RoundButton { Text = "Undo", AccessibleName = "Undo delete", Size = S(64, 28), Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Right }, 380, 9);
        undo.Click += (o, e) => Undo();
        calm.Tick += (o, e) => { calm.Stop(); Note(null); };
        Build();
        FormClosing += (o, e) => ActiveControl = null;   // a time still being typed counts
        FormClosed += (o, e) => { calm.Dispose(); tips.Dispose(); };
    }

    Point P(int x, int y) { return new Point((int)(x * k), (int)(y * k)); }
    Size S(int w, int h) { return new Size((int)(w * k), (int)(h * k)); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref on, 4);   // dark title bar
    }

    // Escape closes the open rule.
    protected override bool ProcessCmdKey(ref Message m, Keys key)
    {
        var box = ActiveControl as ComboBox;
        if (key != Keys.Escape || open == null || (box != null && box.DroppedDown)) return base.ProcessCmdKey(ref m, key);
        var r = open;
        open = null;
        Rebuild(r, "row");
        return true;
    }

    // Each tick: what is happening now, in the line at the top and in every row.
    public void ShowStatus(string s)
    {
        if (status.Text != s) status.Text = s;
        var now = DateTime.Now;
        var e = app.Engine;
        string p = e.IsPaused(now) ? "Resume rules" : "Pause until " + Config.When(e.PauseEnd(now), now);
        if (pause.Text != p) { pause.Text = p; pause.AccessibleName = p; }
        var rules = e.Cfg.Rules;
        RuleRow row;
        for (int i = 0; i < rules.Count; i++) if (rows.TryGetValue(rules[i], out row)) { Fill(row, rules[i], i); Refit(row); }
    }

    // After a save: null when it went through.
    public void Saved(string error)
    {
        if (error == null) { calm.Stop(); calm.Start(); }
        Note(error);
    }

    void Note(string error)
    {
        undo.Visible = gone != null;
        saved.Width = (int)((gone != null ? 152 : 222) * k);
        saved.ForeColor = error != null ? Look.Red : Look.Soft;
        saved.Text = error ?? (gone != null ? "Rule deleted." : calm.Enabled ? "Saved" : Quiet);
    }

    // A change from this window. Undo only reaches back over the last one.
    void Edited() { gone = null; app.Changed(); }

    void Undo()
    {
        var c = app.Engine.Cfg;
        if (gone == null) return;
        var r = gone;
        c.Rules.Insert(Math.Min(goneAt, c.Rules.Count), r);
        open = r;
        Edited(); Note(null);
        Rebuild(r, "row");
    }

    // What the rule is doing now, for the third line of its row. lit: it decides something now.
    string Now(Rule r, out bool lit)
    {
        var e = app.Engine;
        var now = DateTime.Now;
        lit = false;
        if (!r.On) return "Off";
        if (!r.Does) return "Pick a brightness or night light for it";
        if (r.Days == 0) return "Never runs: no days picked";
        if (e.IsPaused(now)) return "Rules paused until " + Config.When(e.Paused, now);
        if (e.Bed && r.Covers(now)) return "Bed mode wins right now";
        bool l = e.LightRule == r, b = e.BrightRule == r;
        if (l || b)
        {
            lit = true;
            var until = Engine.Until(r, now);
            return "On now" + ((l || r.Light < 0) && (b || r.Bright < 0) ? "" : l ? " for night light" : " for brightness")
                + (r.Idle > 0 ? " until you're back" : until == DateTime.MaxValue ? "" : " until " + Config.When(until, now));
        }
        if (r.Covers(now))
        {
            // The rule that has what this one would set. One that waits for you to be away only loses to another such rule.
            var w = (r.Light >= 0 ? e.LightRule : null) ?? (r.Bright >= 0 ? e.BrightRule : null);
            if (r.Idle > 0 && (w == null || w.Idle == 0)) return "Ready: starts once you're away " + r.Idle + " min";
            int at = e.Cfg.Rules.IndexOf(w);
            return at < 0 ? "Another rule wins right now" : "Rule " + (at + 1) + (w.Name != "" ? " (" + w.Name + ")" : "") + " wins right now";
        }
        return "Next at " + Config.When(r.Next(now), now);
    }

    void Fill(RuleRow row, Rule r, int i)
    {
        bool lit;
        string now = Now(r, out lit), line = r.Sentence();
        row.Set(r.Name, line, now, r.On, lit);
        row.AccessibleName = "Rule " + (i + 1) + ": " + (r.Name != "" ? r.Name + ". " : "") + line + ". " + now;
    }

    // Puts c at x, y in the current place, centered in its line.
    T Add<T>(T c, int x, int y) where T : Control
    {
        into.Controls.Add(c);
        c.Location = new Point((int)(x * k), (int)(y * k) + Math.Max(0, ((int)(Lane * k) - c.Height) / 2));
        return c;
    }

    TextBox Box(string name, string id, string text, int x, int y, int w)
    {
        var t = Add(new TextBox { Text = text, Name = id, AccessibleName = name, Width = (int)(w * k), BackColor = Look.Field, ForeColor = Look.Ink, BorderStyle = BorderStyle.FixedSingle }, x, y);
        int m = (int)(4 * k);
        EventHandler pad = (o, e) => Native.SendMessage(t.Handle, 0xD3, (IntPtr)3, (IntPtr)(m | m << 16));   // room on the left, as in the lists
        t.HandleCreated += pad;
        if (t.IsHandleCreated) pad(null, null);
        t.KeyDown += (o, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SelectNextControl(t, true, true, true, true); } };
        return t;
    }

    ComboBox Pick(string name, string id, string[] items, int index, int x, int y, Action<int> set)
    {
        var b = Add(new Choice { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Look.Field, ForeColor = Look.Ink, Name = id, AccessibleName = name, Width = (int)(148 * k) }, x, y);
        b.Items.AddRange(items);
        b.SelectedIndex = index;
        b.SelectedIndexChanged += (o, e) => set(b.SelectedIndex);
        return b;
    }

    // The wheel scrolls the window here, not the slider.
    Slider Level(string name, string id, int value, int min, int x, int y, out Label text, Action<int> set)
    {
        var s = Add(new Slider(name, value) { Min = min, Wheel = false, Name = id, Size = S(116, 28) }, x, y);
        var l = Add(new Label { Text = value + "%", Size = S(46, 28), TextAlign = ContentAlignment.MiddleRight }, x + 116, y);
        s.Changed += () => { l.Text = s.Value + "%"; set(s.Value); };
        text = l;
        return s;
    }

    Label Words(string text, int x, int y) { return Add(new Label { Text = text, AutoSize = true, UseMnemonic = false }, x, y); }

    RoundButton Act(string text, string name, string id, int x, int y, int w) { return Add(new RoundButton { Text = text, AccessibleName = name, Name = id, Size = S(w, 28) }, x, y); }

    void Line(int y) { body.Controls.Add(new Label { BackColor = Look.Field, Location = P(10, y), Size = S(438, 1) }); }

    static IEnumerable<Control> All(Control c)
    {
        foreach (Control x in c.Controls)
        {
            yield return x;
            foreach (var y in All(x)) yield return y;
        }
    }

    // After a change to the list. Focus goes back to the same place in the rule, or to "Add a rule".
    void Rebuild(Rule focus, string what)
    {
        BeginInvoke((Action)(() =>
        {
            Build();
            var all = All(body).ToList();
            var f = all.FirstOrDefault(x => focus != null && x.Tag == focus && x.Name == what && x.Visible && x.Enabled)
                ?? all.FirstOrDefault(x => focus != null && x.Tag == focus && x.Name == "row")
                ?? all.FirstOrDefault(x => x.Name == "add");
            var ed = all.FirstOrDefault(x => x.Name == "editor");
            if (ed != null) body.ScrollControlIntoView(ed);
            if (f != null) { f.Focus(); body.ScrollControlIntoView(f); }
        }));
    }

    // A row's words need more or less room: it grows or shrinks where it is and what is under it moves. Nothing is
    // made again, so it can run on every key and under a slider being dragged.
    void Refit(RuleRow row)
    {
        int d = row.Fit() - row.Height, bottom = row.Bottom;
        if (d == 0 || row.IsDisposed || row.Parent != body) return;
        body.SuspendLayout();
        row.Height += d;
        foreach (Control x in body.Controls) if (x != row && x.Top >= bottom) x.Top += d;
        Room(body.AutoScrollMinSize.Height + d);
        body.ResumeLayout();
    }

    // Sizes the window to a list h pixels tall. Taller than most of the screen: the list scrolls, the line at the
    // bottom stays.
    void Room(int h)
    {
        int w = (int)(458 * k), fh = foot.Height, max = Screen.FromControl(this).WorkingArea.Height * 9 / 10 - (Height - ClientSize.Height) - fh;
        bool tall = h > max;
        body.AutoScrollMinSize = new Size(0, h);
        ClientSize = new Size(w + (tall ? SystemInformation.VerticalScrollBarWidth : 0), (tall ? max : h) + fh);
        body.Size = new Size(ClientSize.Width, ClientSize.Height - fh);
        foot.Bounds = new Rectangle(0, body.Height, ClientSize.Width, fh);
        var area = Screen.FromControl(this).WorkingArea;
        if (Visible && Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
    }

    void Shift(int from, int to)
    {
        var c = app.Engine.Cfg;
        var r = c.Rules[from];
        c.Rules[from] = c.Rules[to]; c.Rules[to] = r;
        Edited();
        Rebuild(r, to < from ? "up" : "down");
    }

    void Build()
    {
        var c = app.Engine.Cfg;
        var at = body.AutoScrollPosition;
        body.SuspendLayout();
        body.AutoScrollPosition = Point.Empty;      // new controls are placed from the top
        foreach (Control old in body.Controls.Cast<Control>().ToArray()) old.Dispose();
        rows.Clear();
        if (!c.Rules.Contains(open)) open = null;
        into = body;
        Add(new Label { Text = "Rules", Font = Look.Big, AutoSize = true }, 22, 14);
        pause = Act("", "", "pause", 272, 14, 176);
        pause.Height = (int)(30 * k);
        pause.Click += (o, e) => { var now = DateTime.Now; app.Pause(app.Engine.IsPaused(now) ? DateTime.MinValue : app.Engine.PauseEnd(now)); };
        tips.SetToolTip(pause, "Night light goes off and brightness comes back until then. Bed mode still works.");
        status = new Label { ForeColor = Look.Soft, Location = P(24, 52), Size = S(420, 40), UseMnemonic = false };
        body.Controls.Add(status);
        body.Controls.Add(new Label { Text = "Where rules overlap, the lower one in the list wins, and a rule that waits for you to be away beats one that doesn't.", ForeColor = Look.Soft, Location = P(24, 98), Size = S(420, 40) });
        int y = 150;
        for (int i = 0; i < c.Rules.Count; i++) y = Block(c, i, y);
        Line(y);
        var add = Act("Add a rule", "Add a rule", "add", 24, y + 14, 120);
        add.Click += (o, e) =>
        {
            var r = new Rule { From = 21 * 60, To = 7 * 60 };     // does nothing until you pick, and its row says so
            c.Rules.Add(r);
            open = r;
            Edited(); Rebuild(r, "from");
        };
        y += 60;
        body.Controls.Add(new Label { Text = "Click the tray icon for brightness and night light. Double-click it for bed mode: brightness 0 and night light 100%, above every rule.", ForeColor = Look.Soft, Location = P(24, y), Size = S(420, 40) });
        y += 52;
        ShowStatus(app.Status());
        Room((int)(y * k));
        body.ResumeLayout();
        body.AutoScrollPosition = new Point(-at.X, -at.Y);
    }

    // One rule: its switch and row, and when it is the open one, its settings under it.
    int Block(Config c, int i, int y)
    {
        var r = c.Rules[i];
        bool shut = r != open;
        string n = "Rule " + (i + 1), lower = "rule " + (i + 1);
        Line(y);
        var row = new RuleRow(k) { Tag = r, Name = "row", Open = !shut, BackColor = shut ? Look.Back : Look.Open, Location = P(10, y + 1), Width = (int)(438 * k) };
        var on = new Switch { Tag = r, Name = "on", AccessibleName = "Use " + lower, Checked = r.On, BackColor = row.BackColor, Size = S(42, 24) };
        rows[r] = row;
        Fill(row, r, i);
        row.Height = row.Fit();
        on.Location = new Point((int)(14 * k), (int)(10 * k) + (Look.Head.Height - on.Height) / 2);
        row.Controls.Add(on);       // the switch sits on the row, next after it with Tab
        body.Controls.Add(row);
        Action named = () => { Fill(row, r, c.Rules.IndexOf(r)); Refit(row); };     // the words changed
        Action changed = () => { named(); Edited(); };
        on.CheckedChanged += (o, e) => { r.On = on.Checked; changed(); };
        row.Click += (o, e) => { open = shut ? r : null; Rebuild(r, "row"); };
        y += 1 + (int)Math.Ceiling(row.Height / k);
        if (shut) return y;

        var ed = new Panel { BackColor = Look.Open, Location = P(10, y), Width = (int)(438 * k), Name = "editor" };
        body.Controls.Add(ed);
        into = ed;
        int ey = 2;
        Words("From", 16, ey);
        var from = Box(n + " from", "from", Config.TimeText(r.From), 104, ey, 96);
        Words("to", 208, ey);
        var to = Box(n + " to", "to", Config.TimeText(r.To), 232, ey, 96);
        var note = Words("", 336, ey);
        Action times = () =>
        {
            int m;
            bool bad = !Config.TryTime(from.Text, out m) || !Config.TryTime(to.Text, out m);
            note.ForeColor = bad ? Look.Red : Look.Soft;
            note.Text = bad ? "Not a time" : r.From == r.To ? "all day" : r.To < r.From ? "next day" : "";
        };
        times();
        from.Leave += (o, e) => { int m; if (Config.TryTime(from.Text, out m)) { from.Text = Config.TimeText(m); if (m != r.From) { r.From = m; changed(); } } times(); };
        to.Leave += (o, e) => { int m; if (Config.TryTime(to.Text, out m)) { to.Text = Config.TimeText(m); if (m != r.To) { r.To = m; changed(); } } times(); };
        ey += 34;

        Words("Starts on", 16, ey);
        int pick = picking.Contains(r) ? 3 : Array.IndexOf(new[] { 127, 62, 65 }, r.Days);
        if (pick < 0) pick = 3;
        if (pick == 3) picking.Add(r);
        Pick(n + " starts on", "days", new[] { "Every day", "Weekdays", "Weekends", "Pick days" }, pick, 104, ey, v =>
        {
            if (v == 3) { if (picking.Add(r)) Rebuild(r, "days"); return; }
            r.Days = new[] { 127, 62, 65 }[v];
            changed();
            if (picking.Remove(r)) Rebuild(r, "days");
        });
        if (pick == 3)
        {
            ey += 34;
            var f = CultureInfo.CurrentCulture.DateTimeFormat;
            for (int j = 0; j < 7; j++)
            {
                int d = ((int)f.FirstDayOfWeek + j) % 7;
                var b = Act(f.AbbreviatedDayNames[d], f.DayNames[d], "day" + d, 104 + j * 46, ey, 43);
                b.On = (r.Days >> d & 1) != 0;
                b.Click += (o, e) => { r.Days ^= 1 << d; b.On = !b.On; changed(); };
            }
        }
        ey += 34;

        Words("Waits for", 16, ey);
        TextBox min = null;
        Label minText = null;
        Pick(n + " waits for", "wait", new[] { "Nothing", "You to be away for" }, r.Idle > 0 ? 1 : 0, 104, ey, v =>
        {
            int m;
            r.Idle = v == 0 ? 0 : int.TryParse(min.Text, out m) ? Config.Clamp(m, 1, 999) : 5;
            min.Visible = minText.Visible = v == 1;
            changed();
        });
        min = Box(n + " minutes away", "min", (r.Idle > 0 ? r.Idle : 5).ToString(), 262, ey, 44);
        minText = Words("min", 310, ey);
        min.Visible = minText.Visible = r.Idle > 0;
        min.Leave += (o, e) =>
        {
            int m;
            if (r.Idle > 0 && int.TryParse(min.Text, out m) && Config.Clamp(m, 1, 999) != r.Idle) { r.Idle = Config.Clamp(m, 1, 999); changed(); }
            min.Text = (r.Idle > 0 ? r.Idle : 5).ToString();
        };
        tips.SetToolTip(min, "Away: no mouse, keyboard or controller. A full screen game or video doesn't count.");
        ey += 34;

        Words("Brightness", 16, ey);
        Slider bs = null;
        Label bl = null;
        Pick(n + " brightness", "bright", new[] { "Don't change", "Set to" }, r.Bright >= 0 ? 1 : 0, 104, ey, v =>
        {
            if (v == 1 && r.Bright < 0 && app.Brightness >= 0) bs.Value = app.Brightness;   // what shows now, so nothing jumps
            r.Bright = v == 0 ? -1 : bs.Value;
            bs.Visible = bl.Visible = v == 1;
            changed();
        });
        bs = Level(n + " brightness level", "brightlevel", r.Bright >= 0 ? r.Bright : 50, 0, 262, ey, out bl, v => { r.Bright = v; changed(); });
        bs.Visible = bl.Visible = r.Bright >= 0;
        ey += 34;

        Words("Night light", 16, ey);
        Slider ls = null;
        Label ll = null;
        Pick(n + " night light", "light", new[] { "Don't change", "Turn off", "Set to" }, r.Light < 0 ? 0 : r.Light == 0 ? 1 : 2, 104, ey, v =>
        {
            r.Light = v == 0 ? -1 : v == 1 ? 0 : ls.Value;
            ls.Visible = ll.Visible = v == 2;
            changed();
        });
        ls = Level(n + " night light strength", "lightlevel", r.Light > 0 ? r.Light : 50, 1, 262, ey, out ll, v => { r.Light = v; changed(); });
        ls.Visible = ll.Visible = r.Light > 0;
        ey += 34;

        Words("Label", 16, ey);
        var name = Box(n + " label, optional", "name", r.Name, 104, ey, 320);
        name.TextChanged += (o, e) =>
        {
            string x = name.Text.Replace("\r", "").Replace("\n", " ").Trim();
            if (x != r.Name) { r.Name = x; changed(); }
        };
        name.Leave += (o, e) => name.Text = r.Name;
        ey += 28;
        Add(new Label { Text = "Optional. Shows in bold above the words in the list.", ForeColor = Look.Soft, AutoSize = true }, 104, ey - 7);
        ey += 30;

        var del = Act("Delete", "Delete " + lower, "delete", 16, ey, 84);
        del.ForeColor = Look.Red;
        del.Click += (o, e) =>
        {
            c.Rules.RemoveAt(i); picking.Remove(r); open = null;
            Edited(); gone = r; goneAt = i; Note(null);
            Rebuild(i < c.Rules.Count ? c.Rules[i] : null, "row");
        };
        Act("Duplicate", "Duplicate " + lower, "copy", 156, ey, 86).Click += (o, e) =>
        {
            var x = r.Copy();
            c.Rules.Insert(i + 1, x);
            if (picking.Contains(r)) picking.Add(x);
            open = x;
            Edited(); Rebuild(x, "row");
        };
        var up = Act("Move up", "Move " + lower + " up", "up", 248, ey, 78);
        up.Enabled = i > 0;
        up.Click += (o, e) => Shift(i, i - 1);
        var down = Act("Move down", "Move " + lower + " down", "down", 332, ey, 92);
        down.Enabled = i < c.Rules.Count - 1;
        down.Click += (o, e) => Shift(i, i + 1);
        ey += Lane + 12;

        ed.Height = (int)(ey * k);
        foreach (Control x in ed.Controls) x.Tag = r;
        into = body;
        return y + ey;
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
    bool bed;
    DateTime pauseTo;           // what "Pause rules until" offers, worked out when the menu opens
    int asked;                  // goes up when the brightness changes, so a slow read from before can't undo it

    public App(bool quiet, EventWaitHandle show)
    {
        Engine = new Engine(Config.Load(), NightLight.Set, NightLight.Strength, Bright);
        if (Engine.Cfg.Upgraded) Save();
        ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
        Screens.Settled = () => ui.Post(x => ReadBrightness(), null);
        Screens.Start();
        SystemEvents.DisplaySettingsChanged += (o, e) => Screens.Again();
        if (Engine.Cfg.BedLight >= 0)       // the last run ended in bed mode
            try { NightLight.Set(Engine.Cfg.BedLight); LightBack(); } catch (Exception) { }
        var menu = new ContextMenuStrip();
        var bedItem = new ToolStripMenuItem("Bed mode", null, (o, e) => ToggleBed());
        menu.Items.Add(bedItem);
        var hour = new ToolStripMenuItem("Pause rules for 1 hour", null, (o, e) => Pause(DateTime.Now.AddHours(1)));
        var night = new ToolStripMenuItem("", null, (o, e) => Pause(pauseTo));
        var resume = new ToolStripMenuItem("", null, (o, e) => Pause(DateTime.MinValue));
        menu.Items.AddRange(new ToolStripItem[] { hour, night, resume });
        menu.Opening += (o, e) =>
        {
            var now = DateTime.Now;
            bool paused = Engine.IsPaused(now);
            bedItem.Checked = Engine.Bed;
            pauseTo = Engine.PauseEnd(now);
            night.Text = "Pause rules until " + Config.When(pauseTo, now);
            resume.Text = "Resume rules (paused until " + Config.When(Engine.Paused, now) + ")";
            hour.Visible = night.Visible = !paused;
            resume.Visible = paused;
        };
        menu.Items.Add("Rules", null, (o, e) => Open());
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
        later.Tick += (o, e) => { later.Stop(); var error = Save(); Tick(); if (window != null) window.Saved(error); };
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
        if (!Engine.Cfg.Rules.Any(r => r.On && r.Light >= 0) || !NightLight.WindowsSchedule) return false;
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

    // From the rules: a percent, or old values going back, read again once the screens have settled.
    void Bright(int v, bool top) { asked++; Brightness = v >= 0 ? v : -2; Screens.Want(v, top); }

    // Rules off until then, MinValue to resume. Night light goes off and brightness back, as with no rule. Bed mode stays.
    public void Pause(DateTime until) { Engine.Paused = until; Tick(); }

    void Tick()
    {
        bool took = false;
        try { took = TakeSchedule(); } catch (Exception e) { Engine.Error = e.Message; }
        // Windows turns Night Light off about a second after its schedule goes, so the strength waits for the next tick.
        bool ruleLight = Engine.Cfg.RuleLight;
        if (!took) Engine.Tick(DateTime.Now, Native.IdleMs(), Native.FullScreen);
        if (Engine.Cfg.RuleLight != ruleLight) Save();
        if (Engine.Bed != bed)
        {
            bed = Engine.Bed;
            if (!bed) LightBack();
        }
        timer.Interval = Engine.Away ? 250 : 2000;   // quick to go back when you touch the mouse
        string s = Status();
        Refill();
        if (window != null) window.ShowStatus(s);
        tray.Text = s.Length > 63 ? s.Substring(0, 63) : s;
    }

    public string Status() { return Engine.Status(DateTime.Now); }

    public void Changed() { later.Stop(); later.Start(); }

    // Null when it saved, else what went wrong.
    string Save()
    {
        try { Engine.Cfg.Save(); return null; } catch (Exception e) { return Engine.Error = "Could not save: " + e.Message; }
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

        Func<string, DateTime> T = s => DateTime.Parse(s, CultureInfo.InvariantCulture);
        Func<string, string, string> W = (a, b) => Config.When(T("2026-12-" + a), T("2026-12-" + b));
        Func<string, string[]> lines = s => s.Split(new[] { "\r\n" }, StringSplitOptions.None);

        // Settings: the old format becomes rules, and the new one comes back exactly.
        var franco = Config.Parse(new[] { "at 11:00 0", "at 23:00 50", "idle 1", "idle-minutes 3", "idle-strength 100", "idle-only-when-on 1", "took-windows-schedule 1", "bed-light -1", "bed-slider -1", "idle-dark 1" });
        Is("old settings become rules", franco.Text(), "rule on 23:00-11:00 days=every when=always brightness=as-is light=50\r\nrule on 23:00-11:00 days=every when=idle-3min brightness=0 light=100\r\ntook-windows-schedule 1\r\nbed-light -1\r\nbed-slider -1\r\nrule-light 0\r\n");
        Is("and get saved in the new format", franco.Upgraded + " " + Config.Parse(lines(franco.Text())).Upgraded, "True False");
        Is("a rule says what it does", franco.Rules[1].Sentence(), "Every night, " + Config.Short(23 * 60) + " to " + Config.Short(11 * 60) + ": after 3 min away, brightness\u00a00% and night\u00a0light\u00a0100%");
        var da = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedDayNames;
        Is("weekdays over midnight are nights", Rule.Parse("rule on 22:00-08:00 days=weekdays when=always brightness=as-is light=50").Sentence(), da[1] + " to " + da[5] + " nights, " + Config.Short(22 * 60) + " to " + Config.Short(8 * 60) + ": night\u00a0light\u00a050%");
        Is("all day, and a new rule that does nothing", Rule.Parse("rule on 00:00-00:00 days=every when=always brightness=as-is light=as-is").Sentence(), "Every day, all day: does nothing yet");
        var old = Config.Parse(new[] { "at 23:00 50", "at 02:00 70", "at 11:00 0", "idle 0", "idle-minutes 7", "idle-strength 0", "idle-only-when-on 0", "idle-dark 0" });
        Is("two night times, idle off, idle all day", string.Join(" | ", old.Rules.Select(x => x.Line())),
            "rule on 02:00-11:00 days=every when=always brightness=as-is light=70 | rule on 23:00-02:00 days=every when=always brightness=as-is light=50 | rule off 00:00-00:00 days=every when=idle-7min brightness=as-is light=off");
        Is("idle only when on covers the whole night", Config.Parse(new[] { "at 23:00 50", "at 02:00 70", "at 11:00 0", "idle 1", "idle-minutes 4" }).Rules.Last().Line(),
            "rule on 23:00-11:00 days=every when=idle-4min brightness=as-is light=100");
        var fresh = Config.Parse(Config.Defaults);
        Is("a new install: the night rule, and an idle one to switch on", fresh.Rules.Count + " " + fresh.Rules[0].On + " " + fresh.Rules[1].On + " " + fresh.Upgraded, "2 True False False");
        var rich = Config.Parse(new[] { "rule off 07:30-09:00 days=mon,wed,fri when=always brightness=40 light=off name=Morning  coffee",
            "rule on 12:00-12:00 days=weekends when=idle-12min brightness=as-is light=as-is", "rule on 21:00-07:00 days=none when=always brightness=100 light=1",
            "rule on 25:00-07:00 days=every when=always", "junk", "took-windows-schedule 0", "bed-light 30", "bed-slider 45" });
        Is("rules come back exactly", Config.Parse(lines(rich.Text())).Text(), rich.Text());
        Is("a rule with a bad time is skipped", rich.Rules.Count, 3);
        Is("names keep their spaces", rich.Rules[0].Name, "Morning  coffee");
        Is("days are read", rich.Rules[0].Days, 2 | 8 | 32);
        Is("the rest is kept", rich.TookSchedule + " " + rich.BedLight + " " + rich.BedSlider, "False 30 45");
        Is("old lines in a new file are left out", Config.Parse(new[] { "rule on 23:00-11:00 days=every when=always light=50", "at 12:00 20", "took-windows-schedule 0" }).Rules.Count, 1);

        // Windows of time.
        var night = franco.Rules[0];
        Is("a window crosses midnight", night.Covers(T("2026-12-16 02:00")), true);
        Is("it holds its start", night.Covers(T("2026-12-15 23:00")), true);
        Is("but not its end", night.Covers(T("2026-12-16 11:00")) + " " + night.Covers(T("2026-12-16 10:59")), "False True");
        Is("nor the day", night.Covers(T("2026-12-16 15:00")), false);
        Is("it ends at 11 AM the next day", night.Ends(T("2026-12-15 23:30")), T("2026-12-16 11:00"));
        var friday = Rule.Parse("rule on 23:00-11:00 days=fri when=always brightness=as-is light=50");
        Is("a Friday night rule still holds at 2 AM Saturday", friday.Covers(T("2026-12-19 02:00")), true);
        Is("but not on Saturday night", friday.Covers(T("2026-12-19 23:30")), false);
        Is("and 2 AM Friday is Thursday's night", friday.Covers(T("2026-12-18 02:00")), false);
        Is("the next one starts a week later", friday.Next(T("2026-12-19 12:00")), T("2026-12-25 23:00"));
        var allDay = Rule.Parse("rule on 12:00-12:00 days=every when=always brightness=as-is light=20");
        Is("from = to is all day", allDay.Covers(T("2026-12-16 11:59")) + " " + allDay.Ends(T("2026-12-16 11:59")), "True " + T("2026-12-16 12:00"));
        Is("and never ends by itself", Engine.Until(allDay, T("2026-12-16 13:00")), DateTime.MaxValue);
        Is("the wall clock counts on the night clocks change", night.Covers(T("2026-03-08 02:30")) + " " + night.Ends(T("2026-03-08 03:30")), "True " + T("2026-03-08 11:00"));

        // Night light from rules, with idle on top.
        var c = Config.Parse(new[] { "at 23:00 50", "at 11:00 0", "junk", "idle 1", "idle-minutes x" });
        Is("settings file comes back", Config.Parse(lines(c.Text())).Text(), c.Text());
        int level = 0, writes = 0;
        bool game = false;
        var shown = new List<string>();
        var engine = new Engine(c, v => { level = v; writes++; }, () => level, (v, top) => shown.Add(v + (top ? " top" : "")));
        Action<string, uint> at = (t, idle) => engine.Tick(T("2026-12-15 " + t), idle * 60000, () => game);
        at("22:59", 0); Is("no rule before 11 PM: left alone", level + " " + writes, "0 0");
        at("22:59", 30); Is("idle in the evening changes nothing", level, 0);
        at("23:00", 0); Is("50% at 11 PM", level, 50);
        Is("the status says until when", engine.Status(T("2026-12-15 23:00")), "Night\u00a0light\u00a050% until " + W("16 11:00", "15 23:00"));
        at("23:10", 4); Is("4 minutes is not idle", level, 50);
        at("23:11", 5); Is("100% after 5 idle minutes", level, 100);
        Is("and the status says idle", engine.Status(T("2026-12-15 23:11")), "Away: night\u00a0light\u00a0100% until you're back");
        at("23:12", 0); Is("back to 50% on input", level, 50);
        level = 70; at("23:30", 0); Is("a change by hand is kept", level, 70);
        at("23:40", 5); at("23:41", 0); Is("and comes back after idle", level, 70);
        game = true; at("23:50", 20); Is("a full screen game is not idle", level, 70);
        game = false; at("23:51", 20); Is("idle once the game closes", level, 100);
        at("03:00", 200); Is("still 100% at 3 AM", level, 100);
        at("11:00", 600); Is("off at 11 AM even if idle: the last night light rule ended", level, 0);
        at("11:05", 0); Is("stays off on input", level, 0);
        int had = writes; at("12:00", 0); at("12:01", 0); Is("no writes when nothing changes", writes, had);
        Is("the status says what comes next", engine.Status(T("2026-12-15 12:01")), "No rule now. Next at " + W("15 23:00", "15 12:01"));
        level = 30; at("12:02", 0); Is("no rule: a strength set by hand stays", level, 30);
        at("23:05", 0); level = 0; engine.Again(); at("23:06", 0); Is("set again after Windows changed it", level, 50);
        Is("night light rules leave brightness alone", string.Join(",", shown), "-1");
        c.Rules.Clear(); at("23:07", 0); Is("rules removed at night: night light off", level, 0);
        had = writes; at("23:08", 0); at("23:09", 0); Is("no rules: leaves it alone", writes, had);

        // A restart in the day after a night the app didn't see end: night light goes off, but only if a rule put it on.
        var night1 = Config.Parse(lines(franco.Text()));
        level = 0;
        new Engine(night1, v => level = v, () => level, (v, top) => { }).Tick(T("2026-12-15 23:30"), 0, () => false);
        Is("a rule's night light is kept on disk", level + " " + night1.RuleLight + " " + night1.Text().Contains("rule-light 1"), "50 True True");
        var day1 = Config.Parse(lines(night1.Text()));
        new Engine(day1, v => level = v, () => level, (v, top) => { }).Tick(T("2026-12-16 13:00"), 0, () => false);
        Is("a restart at 1 PM turns it off", level + " " + day1.RuleLight, "0 False");
        level = 30;
        new Engine(Config.Parse(lines(day1.Text())), v => level = v, () => level, (v, top) => { }).Tick(T("2026-12-16 14:00"), 0, () => false);
        Is("one set by hand stays after a restart", level, 30);

        // Which rule wins.
        level = 0;
        var pr = new Engine(Config.Parse(new[] {
            "rule on 00:00-00:00 days=every when=idle-5min brightness=as-is light=90",
            "rule on 20:00-08:00 days=every when=always brightness=as-is light=40",
            "rule on 22:00-06:00 days=every when=always brightness=as-is light=60",
            "rule off 21:00-09:00 days=every when=always brightness=as-is light=10" }), v => level = v, () => level, (v, top) => { });
        Action<string, uint> pt = (t, idle) => pr.Tick(T("2026-12-" + t), idle * 60000, () => false);
        pt("15 21:00", 0); Is("one rule", level, 40);
        pt("15 21:30", 0); Is("a rule that is off is ignored", level, 40);
        pt("15 22:00", 0); Is("the lower rule wins where they overlap", level, 60);
        pt("15 22:10", 5); Is("an idle rule beats always rules, even from the top", level, 90);
        pt("15 22:11", 0); Is("input: back to the lower rule", level, 60);
        pt("16 06:00", 0); Is("back to the upper rule when the lower one ends", level, 40);
        pt("16 08:00", 0); Is("night light off when the last rule ends", level, 0);
        pt("16 12:00", 10); Is("an all day idle rule works in the day too", level, 90);
        pt("16 12:01", 0); Is("and puts back what showed", level, 0);
        Is("an idle rule that waits says so", pr.Status(T("2026-12-16 12:01")), "Ready: night\u00a0light\u00a090% once you're away 5 min");
        var sep = new Engine(Config.Parse(new[] {
            "rule on 22:00-06:00 days=every when=always brightness=30 light=50",
            "rule on 23:00-01:00 days=every when=always brightness=as-is light=80" }), v => level = v, () => level, (v, top) => shown.Add("b" + v));
        shown.Clear();
        sep.Tick(T("2026-12-15 23:30"), 0, () => false);
        Is("brightness and night light are decided apart", level + " " + string.Join(",", shown), "80 b30");
        Is("and the status names both", sep.Status(T("2026-12-15 23:30")), "Night\u00a0light\u00a080% until " + W("16 01:00", "15 23:30") + ". Brightness\u00a030% until " + W("16 06:00", "15 23:30"));

        // Brightness on two pretend monitors; the second one counts 0 to 50.
        var mons = new[] { new uint[] { 0, 80, 100 }, new uint[] { 0, 40, 50 } };
        Screens.FilePath = Path.Combine(Path.GetTempPath(), "twinkle-night-test-" + Environment.TickCount + ".txt");
        Screens.Settle = 0;
        Screens.Monitors = f => { for (int i = 0; i < mons.Length; i++) f("m" + i, i == 0, (IntPtr)i); };
        Screens.Read = (IntPtr h, out uint lo, out uint now, out uint hi) => { var x = mons[(int)h]; lo = x[0]; now = x[1]; hi = x[2]; return true; };
        Screens.Write = (h, v) => { mons[(int)h][1] = v; return true; };
        Func<string> screens = () => mons[0][1] + " " + mons[1][1];
        Action<uint, uint> put = (a, b) => { mons[0][1] = a; mons[1][1] = b; };
        Action<int, bool> want = (v, top) => { Screens.Want(v, top); Screens.Pass(false); };
        Action<int> hand = v => { Screens.Set(v); Screens.Pass(false); };

        var idler = new Engine(Config.Parse(lines(franco.Text())), v => level = v, () => level, want);
        Action<string, uint> it = (t, idle) => idler.Tick(T("2026-12-" + t), idle * 60000, () => false);
        it("15 22:00", 0); Is("no rule: screens as they are", screens(), "80 40");
        it("15 23:00", 0); it("15 23:05", 3); Is("idle at night: brightness 0 on every screen", screens(), "0 0");
        Is("with the old values in the file", File.ReadAllText(Screens.FilePath), "80 m0\r\n40 m1");
        it("15 23:06", 0); Is("input: the old brightness is back, the file gone", screens() + " " + File.Exists(Screens.FilePath), "80 40 False");
        hand(60); it("15 23:10", 3); it("15 23:11", 0); Is("a brightness set by hand comes back after idle", screens(), "60 30");

        put(80, 40);
        var dim = new Engine(Config.Parse(new[] {
            "rule on 23:00-11:00 days=every when=always brightness=30 light=as-is",
            "rule on 23:00-11:00 days=every when=idle-3min brightness=0 light=as-is" }), v => level = v, () => level, want);
        Action<string, uint> dt = (t, idle) => dim.Tick(T("2026-12-" + t), idle * 60000, () => false);
        dt("15 22:00", 0); dt("15 23:00", 0); Is("a rule sets the brightness", screens(), "30 15");
        dt("15 23:10", 3); Is("an idle rule on top of it", screens(), "0 0");
        dt("15 23:11", 0); Is("input: back to the rule's brightness", screens(), "30 15");
        hand(60); dt("15 23:20", 3); dt("15 23:21", 0); Is("a change by hand comes back after idle", screens(), "60 30");
        dt("16 11:00", 0); Is("and wins over the old brightness when the window ends", screens() + " " + File.Exists(Screens.FilePath), "60 30 False");

        put(80, 40);
        var steps = new Engine(Config.Parse(new[] {
            "rule on 23:00-02:00 days=every when=always brightness=50 light=as-is",
            "rule on 02:00-11:00 days=every when=always brightness=0 light=as-is" }), v => level = v, () => level, want);
        Action<string> st = t => steps.Tick(T("2026-12-" + t), 0, () => false);
        st("15 23:00"); st("16 02:00"); Is("from one rule to the next", screens(), "0 0");
        st("16 11:00"); Is("the window ends: back to the brightness from before, not the first rule's", screens(), "80 40");

        put(0, 0);
        Config.Write(Screens.FilePath, "80 m0\r\n40 m1");
        Screens.Load();
        var crash = new Engine(Config.Parse(new[] { "rule on 23:00-11:00 days=every when=always brightness=30 light=as-is" }), v => level = v, () => level, want);
        crash.Tick(T("2026-12-15 23:30"), 0, () => false); Is("after a crash a rule still sets its brightness", screens(), "30 15");
        crash.Tick(T("2026-12-16 11:00"), 0, () => false); Is("and the brightness from before the crash comes back", screens(), "80 40");
        put(0, 0);
        Config.Write(Screens.FilePath, "80 m0\r\n40 m1");
        Screens.Load();
        want(Channel.Release, false); Is("a crash with no rule now: the screens come back at the start", screens() + " " + File.Exists(Screens.FilePath), "80 40 False");

        // Pause.
        put(80, 40); level = 0;
        var pz = new Engine(Config.Parse(new[] { "rule on 23:00-11:00 days=every when=always brightness=30 light=50" }), v => level = v, () => level, want);
        Action<string> zt = t => pz.Tick(T("2026-12-" + t), 0, () => false);
        zt("15 23:30"); Is("before the pause", level + " " + screens(), "50 30 15");
        pz.Paused = T("2026-12-16 00:30"); zt("15 23:31"); Is("paused: night light off and brightness back", level + " " + screens(), "0 80 40");
        Is("the status says until when", pz.Status(T("2026-12-15 23:31")), "Rules paused until " + W("16 00:30", "15 23:31"));
        pz.Bed = true; zt("15 23:40"); Is("bed mode still works while paused", level + " " + screens(), "100 0 0");
        pz.Bed = false; zt("15 23:41"); Is("and ends back in the pause", level + " " + screens(), "0 80 40");
        zt("16 00:30"); Is("rules come back when the pause ends", level + " " + screens(), "50 30 15");
        Is("pause until the end of the night", pz.PauseEnd(T("2026-12-16 01:00")), T("2026-12-16 11:00"));
        Is("in the evening it skips the night to come", pz.PauseEnd(T("2026-12-15 22:00")), T("2026-12-16 11:00"));
        Is("and from noon too", pz.PauseEnd(T("2026-12-16 12:00")), T("2026-12-17 11:00"));
        var morning = new Engine(Config.Parse(new[] { "rule on 07:00-09:00 days=every when=always brightness=40 light=as-is" }), v => { }, () => 0, (v, top) => { });
        Is("or until 6 AM when no night starts before it", morning.PauseEnd(T("2026-12-16 12:00")), T("2026-12-17 06:00"));
        File.Delete(Screens.FilePath);

        // Bed mode.
        level = -1;
        var bed = new Engine(Config.Parse(new[] { "at 23:00 50", "at 11:00 0" }), v => { level = v; writes++; }, () => level, (v, top) => { });
        Action<string> tick = t => bed.Tick(T("2026-12-" + t), 0, () => false);
        tick("15 22:00"); bed.Bed = true; tick("15 22:00:02"); Is("bed mode is 100% before the night starts", level, 100);
        Is("and says when it ends", bed.Status(T("2026-12-15 22:00:02")), "Bed mode until " + W("16 11:00", "15 22:00:02"));
        tick("15 23:00"); Is("and stays on when it starts", level + " " + bed.Bed, "100 True");
        tick("16 10:59:59"); Is("and until the night ends", level + " " + bed.Bed, "100 True");
        tick("16 11:00:01"); Is("off at 11 AM", level + " " + bed.Bed, "0 False");
        tick("16 11:30"); bed.Bed = true; tick("16 11:30:02"); tick("16 22:00"); Is("on after 11 AM: lasts the day", level + " " + bed.Bed, "100 True");
        bed.Bed = false; tick("16 22:00:02"); Is("off by hand: back to what was showing", level, 0);
        tick("16 23:00"); level = 65; bed.Bed = true; tick("17 00:10"); bed.Bed = false; tick("17 00:11"); Is("back to a strength set by hand", level, 65);
        bed.Bed = true; tick("17 00:12"); tick("20 09:00"); Is("off if the PC slept through 11 AM", level + " " + bed.Bed, "65 False");
        had = writes; tick("20 09:01"); Is("then no more writes", writes, had);
        var early = new Engine(Config.Parse(new[] { "rule on 20:00-07:00 days=every when=always brightness=as-is light=40" }), v => level = v, () => level, (v, top) => { });
        early.Tick(T("2026-12-15 21:00"), 0, () => false); early.Bed = true; early.Tick(T("2026-12-16 01:00"), 0, () => false);
        Is("bed mode ends with the night rule it started in", early.BedEnds, T("2026-12-16 07:00"));
        early.Tick(T("2026-12-16 07:00"), 0, () => false); Is("and night light goes off with it", level + " " + early.Bed, "0 False");


        var wheel = new Notches();
        Is("a full notch counts once", wheel.Add(120) + " " + wheel.Add(-120), "1 -1");
        Is("small steps add up", wheel.Add(50) + " " + wheel.Add(50) + " " + wheel.Add(50) + " " + wheel.Add(90), "0 0 1 1");

        bool fail = true; level = 0;
        var broken = new Engine(Config.Parse(new[] { "at 00:00 50" }), v => { if (fail) throw new Exception("no"); level = v; }, () => level, (v, top) => { });
        broken.Tick(DateTime.Now, 0, () => false); Is("a failed write is reported", broken.Error, "no");
        fail = false; broken.Tick(DateTime.Now, 0, () => false); Is("and tried again", level + " " + broken.Error, "50 ");
        Console.WriteLine(bad == 0 ? "all passed" : bad + " failed");
        return bad;
    }
}
