using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Settings.Kit;

/// A sentence about a reading, and whether it is a problem.
public sealed record Said(string Text, bool Warn = false);

/// A feature that needs a look, or rests. <see cref="Cause"/> = a lost key's reason without the feature's own keys,
/// so features with one cause can be told as one; null when there is none. <see cref="Keys"/> are those keys.
public sealed record Ailing(string Name, string Label, string Reason, string? Cause = null, string? Keys = null);

/// <summary>How Mantle's features are (<c>settings.mantle</c>): Home's tile and card, the dot beside Mantle.</summary>
public sealed record Health(int Total, int On, IReadOnlyList<Ailing> Bad, IReadOnlyList<Ailing> Resting)
{
    public static Health Of(Reading mantle)
    {
        var all = mantle.List("features");
        var on = all.Where(f => f.Yes("enabled")).ToArray();
        static string Name(Reading f) => f.Text("name") ?? "";
        static string Label(Reading f) => Say.Words(f, "label") ?? Name(f);
        // a resting feature gave its keys back on purpose: that is a rest, not a fault
        var bad = on.Where(f => f.No("ok") || (Say.Words(f, "resting") == null && (f.Yes("stopped") || Say.KeysLost(f)))).Select(f =>
        {
            if (f.No("ok") || f.Yes("stopped")) return new Ailing(Name(f), Label(f), Say.Words(f, "reason") ?? "no reason came back");
            var keys = string.Join(", ", Say.Chords(f));
            var why = Say.Words(f, "keysReason");
            // every keysReason is "<keys>: <cause>", so one cause reads different on every feature
            var cause = keys.Length > 0 && why != null && why.StartsWith(keys + ": ", StringComparison.Ordinal) && why.Length > keys.Length + 2 ? why[(keys.Length + 2)..] : null;
            return new Ailing(Name(f), Label(f), "its keys are Windows' right now: " + (why ?? "no reason came back"), cause, keys.Length > 0 ? keys : null);
        }).ToArray();
        var rest = on.Where(f => Say.Words(f, "resting") != null && !f.No("ok")).Select(f => new Ailing(Name(f), Label(f), Say.Words(f, "resting")!)).ToArray();
        return new(all.Count, on.Length, bad, rest);
    }
}

/// <summary>What was read, in the words every page uses for it (ui/settings/model.js).</summary>
public static partial class Say
{
    const string None = "—";
    static string N(double n) => n.ToString("0.##########", CultureInfo.InvariantCulture);
    static double Round(double n) => Math.Floor(n + 0.5);
    /// A part's words; null when it has none ("" counts as none).
    internal static string? Words(Reading r, string path) => r.Text(path) is { Length: > 0 } s ? s : null;
    internal static IEnumerable<string> Chords(Reading f) => f.List("chords").Select(c => c.Text("") ?? "");
    /// Its keys went back to Windows. A feature that owns no keys has none to lose.
    internal static bool KeysLost(Reading f) => f.No("keys") && !(f.Has("chords") && f.List("chords").Count == 0);
    static string While(string resting) => WhileLead().Replace(resting, "");
    [GeneratedRegex(@"^while\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex WhileLead();

    public static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    public static string Plural(int n, string one, string? many = null) => n + " " + (n == 1 ? one : many ?? one + "s");
    public static string Percent(double? n) => n is { } v && double.IsFinite(v) ? N(Round(v)) + "%" : None;
    public static string OnOff(bool on) => on ? "On" : "Off";
    /// "Resting while a game runs"
    public static string Resting(string why) => "Resting while " + While(why);

    /// "2 d 3 hr", "3 hr 4 min", "4 min", "12 s"
    public static string Duration(double? ms)
    {
        if (ms is not { } v || !double.IsFinite(v) || v < 0) return None;
        var s = (long)(v / 1000);
        long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60;
        return d > 0 ? $"{d} d {h} hr" : h > 0 ? $"{h} hr {m} min" : m > 0 ? $"{m} min" : $"{s % 60} s";
    }

    /// "9 B", "1.5 KB", "120 GB"
    public static string Bytes(double? bytes)
    {
        if (bytes is not { } v) return None;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return (v >= 100 || i == 0 ? N(Round(v)) : v.ToString("0.0", CultureInfo.InvariantCulture)) + " " + units[i];
    }

    public static bool NoBattery(Reading b) => b.Ok && (b.No("present") || b.No("hasBattery"));

    /// <c>battery.get</c>
    public static Said Battery(Reading b)
    {
        if (b.IsWaiting) return new("Not read yet");
        if (!b.Ok) return new(b.Reason!, true);
        if (NoBattery(b)) return new("This PC has no battery: it always runs on mains power");
        var parts = new List<string>();
        if (b.Yes("charging")) parts.Add("charging");
        else if (b.Yes("ac")) parts.Add(b.Num("percent") >= 100 ? "plugged in, full" : "plugged in, not charging");
        else
        {
            parts.Add("on battery");
            if (b.Num("secondsLeft") is { } left) parts.Add(Duration(left * 1000) + " left");
        }
        if (b.Yes("saver")) parts.Add("energy saver on");
        return new((b.Num("percent") is { } p ? Percent(p) : "Windows does not know the percentage yet") + " · " + string.Join(" · ", parts));
    }

    /// <c>net.get</c>
    public static Said Network(Reading n)
    {
        if (n.IsWaiting) return new("Not read yet");
        if (!n.Ok) return new(n.Reason!, true);
        var online = n.Yes("internet");
        var tail = online ? "" : " · no internet";
        if (n.Text("kind") == "wifi" && n.Yes("wifi.connected"))
            return new("Connected to " + (Words(n, "wifi.ssid") ?? "Wi-Fi") + (Words(n, "wifi.band") is { } band ? " · " + band : "") + tail, !online);
        if (n.Text("kind") == "ethernet") return new("Ethernet" + tail, !online);
        if (n.Text("state") == "wifi-off" || n.No("wifi.on")) return new("Wi-Fi is off, and nothing else is connected");
        return n.Text("state") == "no-internet" ? new("Connected, but there is no internet", true) : new("Not connected");
    }

    public static string? PowerMode(string? mode) => mode switch
    {
        "efficiency" => "Best power efficiency", "balanced" => "Balanced", "performance" => "Best performance", _ => mode,
    };

    [GeneratedRegex(@"^(.*?\.(?:exe|cmd|bat|com|lnk|ps1|vbs|js))(\s+.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Exe();
    /// A start-up entry's command, short: the file's name and its arguments.
    public static string Command(string? command, int most = 48)
    {
        var s = (command ?? "").Trim();
        if (s.Length == 0) return "";
        string exe, rest;
        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            (exe, rest) = end > 0 ? (s[1..end], s[(end + 1)..]) : (s[1..], "");
        }
        else if (Exe().Match(s) is { Success: true } m) (exe, rest) = (m.Groups[1].Value, m.Groups[2].Value);
        else { var sp = s.IndexOf(' '); (exe, rest) = sp < 0 ? (s, "") : (s[..sp], s[(sp + 1)..]); }
        var o = exe[(exe.LastIndexOfAny(['\\', '/']) + 1)..] + (rest.Trim() is { Length: > 0 } a ? " " + a : "");
        return o.Length > most ? o[..(most - 1)].TrimEnd() + "…" : o;
    }

    /// "Win+Shift+S" as its caps; "Ctrl++" is Ctrl and +.
    public static IReadOnlyList<string> KeyCaps(string? keys)
    {
        var parts = (keys ?? "").Split('+');
        var caps = new List<string>();
        for (var i = 0; i < parts.Length; i++)
            if (parts[i].Length > 0) caps.Add(parts[i]);
            else if (i + 1 < parts.Length && parts[i + 1].Length == 0) { caps.Add("+"); i++; }
        return caps;
    }

    /// The letter drawn for a thing without an icon.
    public static string Letter(string? name) => (name ?? "").FirstOrDefault(char.IsAsciiLetterOrDigit) is var c && c != 0 ? char.ToUpperInvariant(c).ToString() : "?";

    /// A feature of <c>settings.mantle</c> on one line. Tone None = off, Info = resting.
    public static (Tone Tone, string Text) Feature(Reading f)
    {
        if (!f.Has("")) return (Tone.Warn, "Mantle did not report this feature");
        if (f.Text("name") == "lookaway" && f.No("enabled") && f.No("ok") && Words(f, "reason") is { } lit) return (Tone.Warn, lit);   // off, but the camera did not let go
        if (!f.Yes("enabled")) return (Tone.None, "Off");
        var why = Words(f, "reason");
        if (f.No("ok")) return (Tone.Warn, why ?? "Not healthy, and it gave no reason");
        if (Words(f, "resting") is { } rest) return (Tone.Info, Resting(rest));
        if (f.Yes("stopped")) return (Tone.Warn, "Stopped" + (why != null ? ": " + why : ""));
        if (KeysLost(f)) return (Tone.Warn, "On, but its keys are Windows' right now: " + (Words(f, "keysReason") ?? "no reason came back"));
        if (f.Text("name") == "lookaway" && why != null && why != "working") return (Tone.Ok, why);   // what the camera is doing
        var chords = string.Join(", ", Chords(f));
        return (Tone.Ok, (f.No("running") ? "On, starting" : "On") + (chords.Length > 0 ? " · " + chords : ""));
    }

    /// Why Mantle's own task manager cannot be opened, or null: it can.
    public static string? NoTaskManager(Reading mantle)
    {
        const string it = "Mantle's task manager is ";
        var f = mantle.List("features").FirstOrDefault(x => x.Text("name") == "taskmgr");
        if (f == null || !f.List("commands").Any(c => c.Text("") == "taskmgr.open")) return it + "not installed";
        if (!f.Yes("enabled")) return it + "switched off (turn it on under Mantle)";
        if (Words(f, "resting") is { } rest) return it + "resting while " + While(rest);
        var why = Words(f, "reason");
        if (f.No("ok")) return it + "not healthy: " + (why ?? "no reason came back");
        return f.No("running") || f.Yes("stopped") ? it + "not running" + (why != null ? ": " + why : "") : null;
    }

    /// What a feature's option is set to.
    public static string OptionValue(Reading o)
    {
        var (type, v) = (o.Text("type"), o.Value("value"));
        if (type == "bool") return OnOff(v.On);
        if (type == "choice") return o.List("choices").FirstOrDefault(c => c.Value("value") == v)?.Text("label") ?? v.ToString();
        if (v.ToString().Length == 0) return OptionEmpty(o);
        return v + (type == "number" && Words(o, "unit") is { } unit ? " " + unit : "");
    }

    /// What an option says while nothing is set, whatever it is set to now.
    public static string OptionEmpty(Reading o) => Words(o, "defaultLabel") ?? (o.Value("default") is { IsNone: false } d ? d.ToString() : "Not set");

    /// One screen of <c>settings.displays</c>: what and how much.
    public static IReadOnlyList<(string Name, string Value)> Display(Reading d) => new[]
    {
        ("Resolution", d.Num("width") is > 0 and { } w && d.Num("height") is > 0 and { } h ? $"{N(w)} × {N(h)}" : "Not reported"),
        ("Scale", d.Num("scalePercent") is { } s ? N(s) + "%" : "Not reported"),
        ("Refresh rate", d.Num("hz") is { } hz ? N(hz) + " Hz" : "Not reported"),
        ("Orientation", d.Num("rotation") switch { null => "Not reported", 0 => "Landscape", 90 => "Portrait", 180 => "Landscape (flipped)", 270 => "Portrait (flipped)", { } r => N(r) + "°" }),
    };
}
