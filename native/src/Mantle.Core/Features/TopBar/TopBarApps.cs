using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.AppPower;

namespace Mantle.Core.Features.TopBar;

/// <summary>One state mark on a row: the leaf (Efficiency mode), a plain one, or a limit (Cap = drawn in the accent).</summary>
public sealed record AppMark(string Text, bool Cap = false, bool Leaf = false);
/// <summary>A line under a row. Bad = warn colour and read out as an alert; Status = read out politely.</summary>
public sealed record AppLine(string Text, bool Bad = false, bool Status = false);
public enum AppPartKind { Switch, Chips, Button, Label, Help, Remember, Reset }
/// <summary>One part of a panel, top to bottom. Off = drawn but not usable now; Hidden = kept in place, not drawn.</summary>
public sealed record AppPart(AppPartKind Kind, string Field, string Text, string? Help = null, string? Aside = null, bool Warn = false,
    IReadOnlyList<(string Value, string Text)>? Options = null, string? Picked = null, bool On = false, bool Off = false, bool Hidden = false);
/// <summary>A place the keyboard can be in a panel: a control, and for a chip group which chip.</summary>
public readonly record struct AppStop(string Field, string? Value = null);

/// <summary>What one row shows now.</summary>
public sealed record AppRow(string Id, string? Key, string Name, string Label, string Value, bool Ctl, string? Why, string? Deny, AppPowerSet Set,
    bool HasRule, bool Remember, bool? Shared, bool Test, bool Stale, AppLine? Note)
{
    /// TOP-112: the row's own words for a screen reader and the tooltip.
    public string Spoken => Ctl ? Name : Name + ": " + (Why ?? "");
    public IReadOnlyList<AppLine> Lines
    {
        get
        {
            if (!Ctl) return new[] { new AppLine(Why ?? "Mantle leaves this one alone") };
            var l = new List<AppLine>();
            if (Note != null) l.Add(Note);
            if (Deny != null && Note?.Text != Deny) l.Add(new AppLine(Deny, true));
            return l;
        }
    }
}

/// <summary>
/// App power in the CPU / RAM / GPU dropdowns (TOP-111..135, ui/topbar/apppower.js): which rows there are and in which
/// order, what each says, what its panel holds, what a press or a key does, and the four apppower commands. The surface
/// only draws it. Everything runs on the surface's thread. It has no timer: what expires is judged when it is read.
/// </summary>
public sealed class TopBarApps
{
    public const int OpenMs = 200, GrowWaitMs = 160, NoteMs = 20000, OverMs = 3000, ForgetMs = 60000;
    /// TOP-116: two lines of spare window under the dropdown, so a row growing a line never blinks the menu.
    public const double RoomDip = 44, WLight = 364, WDark = 384;
    public const string NoAnswer = "Mantle didn’t answer, so nothing changed", NothingFreed = "Mantle didn’t answer, so nothing was freed";
    public const string ListName = "Top apps", TestWords = "This is a test copy of Mantle: it shows each change but leaves the app as it is.";
    const long MB = AppPowerRules.MB, GB = 1024 * MB;
    static readonly (string, string)[] Prios = { ("low", "Low"), ("belownormal", "Below normal"), ("normal", "Normal"), ("abovenormal", "Above normal") };
    static readonly (string, string)[] CpuCaps = { ("0", "No limit"), ("75", "75%"), ("50", "50%"), ("25", "25%"), ("10", "10%") };
    static readonly (string, string)[] MemCaps = new[] { 0, 512 * MB, GB, 2 * GB, 4 * GB }.Select(b => (b.ToString(CultureInfo.InvariantCulture), b == 0 ? "Off" : AppPowerRules.Bytes(b))).ToArray();
    static readonly (string, string)[] GpuPrefs = { ("default", "Let Windows decide"), ("saving", "Power saving"), ("performance", "High performance") };
    static readonly AppPowerCaps Any = new(2, true, null, true);

    readonly Func<double> _now;
    readonly Func<string, JsonObject, Task<JsonObject?>> _call;
    readonly Action _changed;
    readonly Dictionary<string, (JsonObject E, string Value, double At)> _last = new();
    readonly Dictionary<string, (JsonObject Row, double At)> _over = new();
    readonly Dictionary<string, Dictionary<string, (JsonNode? V, long Seq)>> _pend = new();
    readonly Dictionary<string, (AppLine Line, double At)> _note = new();
    readonly Dictionary<string, string> _freed = new();
    readonly Dictionary<string, bool> _rem = new();
    readonly Dictionary<string, string> _busy = new();
    List<string> _order = new();
    HashSet<string> _seen = new();
    AppPowerCaps _caps = new();
    long _seq;

    /// <param name="call">one apppower command; null = no answer came back.</param>
    /// <param name="changed">an answer arrived: draw again.</param>
    public TopBarApps(Func<double> now, Func<string, JsonObject, Task<JsonObject?>> call, Action changed) { _now = now; _call = call; _changed = changed; }

    public string? Kind { get; private set; }
    /// The row whose panel is open: one at a time.
    public string? Open { get; private set; }
    /// The highlighted row (pointer or arrow keys).
    public string? Hot { get; private set; }
    /// The hot row came from the keyboard.
    public bool Keyboard { get; private set; }
    /// The pointer is over the rows.
    public bool Inside { get; private set; }
    /// Where the keyboard is inside the open panel; null = on a row (or nowhere).
    public AppStop? At { get; private set; }
    public IReadOnlyList<string> Order => _order;

    // ------------------------------------------------------------------ which rows
    /// TOP-111: App power decorated this sample (any top entry has a true / false ctl); otherwise the plain rows stay.
    public static bool Owns(string? kind, JsonObject? d)
        => kind is "cpu" or "mem" or "gpu" && d?["top"] is JsonArray top && top.OfType<JsonObject>().Any(e => Bool(e["ctl"]) != null);

    static string IdOf(JsonObject e) => S(e, "key") is { Length: > 0 } k ? "k:" + k : "x:" + (S(e, "label") ?? S(e, "name") ?? "?");
    static string Reading(string kind, JsonObject e) => kind == "mem" ? TopBarModel.Gb(D(e["bytes"])) + " GB" : TopBarModel.Pct(D(e["pct"]));

    /// A dropdown opened: sorted by use again, every panel folded. Notes, answers and changes in flight are per app and stay
    /// (a change made in CPU a moment ago shows in RAM).
    public void Start(string kind)
    {
        Kind = kind; Open = null; Hot = null; Keyboard = false; Inside = false; At = null;
        _order.Clear(); _seen.Clear(); _last.Clear();
    }

    /// <summary>TOP-117: one sample. The rows re-sort by use, unless a panel is open, the pointer is over them or a key
    /// holds one: then the order holds and the held row stays even when it left the list.</summary>
    public void Sample(JsonObject? stats)
    {
        if (Kind == null) return;
        var now = _now();
        _caps = AppPowerCaps.From(stats?["apppower"] as JsonObject);
        var seen = new List<string>();
        foreach (var e in ((stats?[Kind] as JsonObject)?["top"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            var id = IdOf(e);
            if (seen.Contains(id)) continue;
            seen.Add(id);
            _last[id] = (e, Reading(Kind, e), now);
        }
        _seen = new HashSet<string>(seen);
        var order = seen;
        if ((Open != null || Inside || (Keyboard && Hot != null)) && _order.Count > 0)
        {
            order = _order.Where(id => _seen.Contains(id) || ((id == Open || id == Hot) && _last.ContainsKey(id))).ToList();
            order.AddRange(seen.Where(id => !order.Contains(id)).ToList());
        }
        _order = order;
        foreach (var id in _last.Where(l => !order.Contains(l.Key) && now - l.Value.At > ForgetMs).Select(l => l.Key).ToList()) _last.Remove(id);
        if (Open != null && (!order.Contains(Open) || !Row(Open)!.Ctl)) Fold();   // TOP-132: Windows or Mantle took it out of reach; the row says why
        if (Hot != null && !order.Contains(Hot)) { Hot = null; Keyboard = false; }
    }

    // ------------------------------------------------------------------ what a row shows
    /// TOP-131: the sample, then an answer no sample has shown yet (at most 3 s), then what is in flight.
    public AppRow? Row(string id)
    {
        if (!_last.TryGetValue(id, out var l)) return null;
        var (e, now) = (l.E, _now());
        if (_over.TryGetValue(id, out var ov) && (now - ov.At > OverMs
            || (AppPowerRules.Normalize(e["set"]) == AppPowerRules.Normalize(ov.Row["set"]) && (Bool(e["remembered"]) ?? false) == (Bool(ov.Row["remembered"]) ?? false))))
            _over.Remove(id);
        var o = _over.TryGetValue(id, out ov) ? ov.Row : null;
        JsonNode? G(string k) => o != null && o.ContainsKey(k) ? o[k] : e[k];
        string? T(string k) => (G(k) as JsonValue)?.TryGetValue<string>(out var s) == true && s.Length > 0 ? s : null;
        var saved = AppPowerRules.Normalize(G("set"));
        var set = saved;
        if (_pend.TryGetValue(id, out var pd))
            foreach (var (f, p) in pd) set = AppPowerRules.Apply(set, new JsonObject { [f] = p.V?.DeepClone() }, Any).Set ?? set;
        bool rule = !saved.IsDefault;
        if (_note.TryGetValue(id, out var n) && now - n.At > NoteMs && Open != id) _note.Remove(id);
        double count = D(G("n")) ?? 1;
        string name = T("label") is { } lb ? lb + (count > 1 ? $" ({count.ToString("0", CultureInfo.InvariantCulture)})" : "") : T("name") ?? "";
        return new AppRow(id, S(e, "key"), name, T("label") ?? S(e, "name") ?? "This app", l.Value, S(e, "key") is { Length: > 0 } && Bool(G("ctl")) == true, T("why"), T("deny"), set,
            rule, _rem.TryGetValue(id, out var box) ? box : !rule || Bool(G("remembered")) == true, Bool(G("shared")), Bool(G("test")) == true, !_seen.Contains(id),
            _note.TryGetValue(id, out n) ? n.Line : null);
    }

    /// TOP-113: the marks of this dropdown's kind; the leaf shows in all three.
    public static IReadOnlyList<AppMark> Marks(string kind, AppPowerSet s)
    {
        var m = new List<AppMark>();
        if (s.Eco) m.Add(new("Efficiency mode", Leaf: true));
        if (kind == "cpu")
        {
            if (s.Priority is "low" or "belownormal") m.Add(new("CPU ↓"));
            if (s.Priority == "abovenormal") m.Add(new("CPU ↑"));
            if (s.CpuCap != 0) m.Add(new($"CPU {s.CpuCap}%", Cap: true));
        }
        else if (kind == "mem")
        {
            if (s.MemLow) m.Add(new("RAM ↓"));
            if (s.MemCap != 0) m.Add(new("RAM " + AppPowerRules.Bytes(s.MemCap), Cap: true));
        }
        else
        {
            if (s.GpuLow) m.Add(new("GPU ↓"));
            if (s.GpuPref == "saving") m.Add(new("GPU saver"));
            if (s.GpuPref == "performance") m.Add(new("GPU max"));
        }
        return m;
    }

    /// TOP-113: the marks' tooltip, every setting whichever dropdown made it.
    public static string Summary(AppPowerSet s)
    {
        var o = new List<string>();
        if (s.Eco) o.Add("Efficiency mode");
        if (s.Priority is { } p) o.Add("Priority: " + Prios.First(x => x.Item1 == p).Item2);
        if (s.CpuCap != 0) o.Add($"CPU limit {s.CpuCap}%");
        if (s.MemLow) o.Add("Lower memory priority");
        if (s.MemCap != 0) o.Add("Memory limit " + AppPowerRules.Bytes(s.MemCap));
        if (s.GpuLow) o.Add("Lower graphics priority");
        if (s.GpuPref != "default") o.Add(s.GpuPref == "saving" ? "Graphics: Power saving" : "Graphics: High performance");
        return string.Join(" · ", o);
    }

    // ------------------------------------------------------------------ the panel
    static string GpuLowWhy(AppPowerCaps c)
        => c.GpuLowWhy is { Length: > 0 } w ? "Not available here: " + char.ToLowerInvariant(w[0]) + w[1..]
         : c.Gpus == null ? "Not available yet: Mantle is still checking what this PC’s graphics allow"
         : "Not available here: Windows doesn’t let Mantle change it on this PC";

    /// TOP-119..130: the parts of a row's panel, top to bottom.
    public IReadOnlyList<AppPart> Panel(AppRow v)
    {
        var s = v.Set;
        var p = new List<AppPart>();
        string? busy = _busy.GetValueOrDefault(v.Id);
        void Shared(bool capped) => p.Add(new(AppPartKind.Help, "shared", $"Applies fully after {v.Label} restarts", Hidden: !(capped && v.Shared == false)));   // TOP-125
        if (Kind == "cpu")
        {
            p.Add(new(AppPartKind.Switch, "eco", "Efficiency mode", "Runs it on less power, so the apps you’re using come first", On: s.Eco));
            p.Add(new(AppPartKind.Chips, "priority", "Priority", Options: Prios, Picked: s.Priority ?? (s.Eco ? "low" : "normal")));
            p.Add(new(AppPartKind.Chips, "cpuCap", "CPU limit", Aside: "of your whole CPU", Options: CpuCaps, Picked: s.CpuCap.ToString(CultureInfo.InvariantCulture)));
            Shared(s.CpuCap != 0);
        }
        else if (Kind == "mem")
        {
            p.Add(new(AppPartKind.Switch, "memLow", "Lower memory priority", "When memory runs short, Windows takes it from this app first", On: s.MemLow));
            p.Add(new(AppPartKind.Button, "trim", busy == "trim" ? "Freeing up…" : "Free up memory", _freed.GetValueOrDefault(v.Id), Off: busy == "trim"));
            p.Add(new(AppPartKind.Chips, "memCap", "Memory limit", $"If {v.Label} needs more, it may close or crash", Warn: true, Options: MemCaps, Picked: s.MemCap.ToString(CultureInfo.InvariantCulture)));
            Shared(s.MemCap != 0);
        }
        else
        {
            if (_caps.GpuLow) p.Add(new(AppPartKind.Switch, "gpuLow", "Lower graphics priority", "Other apps get the graphics chip first", On: s.GpuLow));
            else p.Add(new(AppPartKind.Label, "gpuLowWhy", "Lower graphics priority", GpuLowWhy(_caps)));
            if (_caps.GpuPref) p.Add(new(AppPartKind.Chips, "gpuPref", "Graphics preference", Options: GpuPrefs, Picked: s.GpuPref));
            p.Add(new(AppPartKind.Help, "honest", "Windows can’t put a hard limit on graphics use."));
        }
        p.Add(new(AppPartKind.Remember, "remember", "Remember for this app", On: v.Remember, Off: busy == "remember"));
        p.Add(new(AppPartKind.Reset, "reset", "Back to normal", Off: busy == "reset", Hidden: !v.HasRule));
        if (v.Test) p.Add(new(AppPartKind.Help, "test", TestWords));
        return p;
    }

    /// Two panels of the same shape are drawn in place: the control with the keyboard survives every sample.
    public static string Shape(IReadOnlyList<AppPart> parts) => string.Join("|", parts.Select(p => (int)p.Kind + p.Field + (p.Kind is AppPartKind.Chips ? p.Help : p.Kind == AppPartKind.Label ? p.Help : null)));

    static List<AppStop> Stops(IReadOnlyList<AppPart> parts)
        => parts.Where(p => !p.Hidden && !p.Off && p.Kind is not (AppPartKind.Label or AppPartKind.Help))
                .Select(p => p.Kind != AppPartKind.Chips ? new AppStop(p.Field) : new AppStop(p.Field, p.Options!.Any(o => o.Value == p.Picked) ? p.Picked : p.Options![0].Value)).ToList();

    // ------------------------------------------------------------------ pointer and keys
    public void Enter() => Inside = true;
    public void Leave() { Inside = false; if (!Keyboard) Hot = null; }
    public void Hover(string id) { Keyboard = false; Hot = id; }
    /// The keyboard landed on a control (a click put it there), or left the panel (null).
    public void Landed(AppStop? at) => At = Open == null ? null : at;

    void Fold() { Open = null; At = null; }

    /// TOP-114: a press on a row. keys = a screen reader or Enter pressed it, so the first control takes the keyboard.
    public void Toggle(string id, bool keys = false)
    {
        if (Row(id) is not { Ctl: true } v) return;
        Keyboard = keys;
        Hot = id;
        if (Open == id) { Fold(); return; }
        Open = id;
        At = keys ? Stops(Panel(v)).Cast<AppStop?>().FirstOrDefault() : null;
    }

    /// <summary>TOP-133, TOP-134: one key while the dropdown is open; true = the rows took it, false = the menu's own.</summary>
    public bool Key(string k, bool shift = false)
    {
        if (Kind == null || _order.Count == 0) return false;
        if (Open is { } id && At is { } at)
        {
            var parts = Panel(Row(id)!);
            var stops = Stops(parts);
            int i = stops.FindIndex(s => s.Field == at.Field);
            void Step(int dir, bool wrap)
            {
                int j = i < 0 ? 0 : i + dir;
                if (j < 0 && !wrap) { At = null; Hot = id; Keyboard = true; return; }   // up from the first: back on the row
                if (stops.Count > 0) At = stops[wrap ? (j + stops.Count) % stops.Count : Math.Min(j, stops.Count - 1)];
            }
            switch (k)
            {
                case "Enter": case " ": Press(id, at.Field, at.Value); return true;
                case "Tab": Step(shift ? -1 : 1, true); return true;
                case "ArrowDown": Step(1, false); return true;
                case "ArrowUp": Step(-1, false); return true;
                case "ArrowLeft": case "ArrowRight":
                    if (parts.FirstOrDefault(p => p.Field == at.Field) is { Kind: AppPartKind.Chips } g)
                    {
                        int c = g.Options!.ToList().FindIndex(o => o.Value == at.Value) + (k == "ArrowRight" ? 1 : -1);
                        if (c >= 0) { if (c < g.Options!.Count) At = new AppStop(at.Field, g.Options[c].Value); return true; }
                    }
                    if (k == "ArrowLeft") goto case "Escape";
                    return true;
                case "Escape": Fold(); Keyboard = true; Hot = id; return true;
                default: return false;
            }
        }
        switch (k)
        {
            case "ArrowDown": case "ArrowUp":
            {
                int dir = k == "ArrowDown" ? 1 : -1, i = Hot == null ? -1 : _order.IndexOf(Hot);
                Hot = _order[i < 0 ? (dir > 0 ? 0 : _order.Count - 1) : (i + dir + _order.Count) % _order.Count];
                Keyboard = true;
                return true;
            }
            case "Tab":
                if (Open != null) At = Stops(Panel(Row(Open)!)).Cast<AppStop?>().FirstOrDefault();
                return true;
            case "Enter": case " ": case "ArrowRight":
                if (Hot is not { } hot) return false;
                if (Row(hot) is not { Ctl: true } hv) return true;
                if (Open == hot && k == "ArrowRight") At = Stops(Panel(hv)).Cast<AppStop?>().FirstOrDefault();
                else Toggle(hot, true);
                return true;
            case "Escape": case "ArrowLeft":
                if (Open is not { } o) return false;
                Fold(); Keyboard = true; Hot = o;
                return true;
            default: return false;
        }
    }

    // ------------------------------------------------------------------ the commands
    /// <summary>A press on one control of a row's panel; value = the chip. The task ends when the answer is in.</summary>
    public Task Press(string id, string field, string? value = null)
    {
        if (Row(id) is not { Ctl: true } v || Panel(v).FirstOrDefault(p => p.Field == field) is not { Off: false, Hidden: false } part) return Task.CompletedTask;
        return part.Kind switch
        {
            AppPartKind.Remember => RememberAsync(v, !part.On),
            AppPartKind.Button => TrimAsync(v),
            AppPartKind.Reset => ResetAsync(v),
            AppPartKind.Switch => ChangeAsync(v, field, JsonValue.Create(!part.On)),
            AppPartKind.Chips when value != null && value != part.Picked && part.Options!.Any(o => o.Value == value)
                => ChangeAsync(v, field, field is "cpuCap" or "memCap" ? JsonValue.Create(long.Parse(value, CultureInfo.InvariantCulture)) : JsonValue.Create(value)),
            _ => Task.CompletedTask,
        };
    }

    async Task ChangeAsync(AppRow v, string field, JsonNode val)
    {
        long seq = ++_seq;
        if (!_pend.TryGetValue(v.Id, out var pd)) _pend[v.Id] = pd = new();
        pd[field] = (val, seq);
        if (!v.HasRule) _rem[v.Id] = v.Remember;   // the box keeps what it shows while the first change is in flight
        Note(v.Id, null);
        _changed();
        var r = await Ask("apppower.set", new JsonObject { ["key"] = v.Key, ["change"] = new JsonObject { [field] = val.DeepClone() }, ["remember"] = v.Remember }).ConfigureAwait(true);
        if (_pend.TryGetValue(v.Id, out pd) && pd.TryGetValue(field, out var p) && p.Seq == seq) { pd.Remove(field); if (pd.Count == 0) _pend.Remove(v.Id); }
        bool ok = Ok(r);
        Note(v.Id, ok ? S(r, "reason") : Words(r, NoAnswer), !ok);   // applied but (say) not saved for next time: said quietly
        if (Take(v.Id, r?["row"]) && ok) _rem.Remove(v.Id);
        _changed();
    }

    async Task RememberAsync(AppRow v, bool on)
    {
        _rem[v.Id] = on;
        if (!v.HasRule) { _changed(); return; }   // TOP-128: nothing set yet, the next change carries it
        _busy[v.Id] = "remember";
        Note(v.Id, null);
        _changed();
        var r = await Ask("apppower.remember", new JsonObject { ["key"] = v.Key, ["on"] = on }).ConfigureAwait(true);
        _busy.Remove(v.Id); _rem.Remove(v.Id);
        if (!Ok(r)) Note(v.Id, Words(r, NoAnswer), true);
        Take(v.Id, r?["row"]);
        _changed();
    }

    async Task TrimAsync(AppRow v)
    {
        _busy[v.Id] = "trim";
        _freed.Remove(v.Id);
        Note(v.Id, null);
        _changed();
        var r = await Ask("apppower.trim", new JsonObject { ["key"] = v.Key }).ConfigureAwait(true);
        _busy.Remove(v.Id);
        if (!Ok(r)) Note(v.Id, Words(r, NothingFreed), true);
        else
        {
            _freed[v.Id] = S(r, "text") is { Length: > 0 } t ? t : D(r!["freed"]) is double b && b >= MB ? "Freed " + AppPowerRules.Bytes(b) : "Nothing more to free right now";
            Note(v.Id, S(r, "reason"), true);
        }
        _changed();
    }

    async Task ResetAsync(AppRow v)
    {
        _busy[v.Id] = "reset";
        Note(v.Id, null);
        _changed();
        var r = await Ask("apppower.reset", new JsonObject { ["key"] = v.Key }).ConfigureAwait(true);
        _busy.Remove(v.Id);
        if (!Ok(r)) Note(v.Id, Words(r, NoAnswer), true);
        else
        {
            if (!Take(v.Id, r!["row"])) _over[v.Id] = (new JsonObject { ["set"] = AppPowerSet.Default.ToJson(), ["remembered"] = false }, _now());
            _rem.Remove(v.Id); _freed.Remove(v.Id);
        }
        _changed();
    }

    /// A command that threw is a command that did not answer: the row says so.
    async Task<JsonObject?> Ask(string verb, JsonObject args)
    {
        try { return await _call(verb, args).ConfigureAwait(true); }
        catch (Exception) { return null; }
    }

    void Note(string id, string? text, bool bad = false)
    {
        if (string.IsNullOrEmpty(text)) _note.Remove(id);
        else _note[id] = (new AppLine(text, bad, !bad), _now());
    }
    bool Take(string id, JsonNode? row)
    {
        if (row is not JsonObject o || o["set"] is not JsonObject) return false;
        _over[id] = (o, _now());
        return true;
    }
    static bool Ok(JsonObject? r) => r != null && Bool(r["ok"]) != false;
    static string Words(JsonObject? r, string dflt) => S(r, "reason") is { Length: > 0 } a ? a : S(r, "error") is { Length: > 0 } b ? b : dflt;
    static string? S(JsonObject? o, string k) => o?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    static double? D(JsonNode? n) => n is not JsonValue v ? null : v.TryGetValue<double>(out var d) ? d : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : null;
}
