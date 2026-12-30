using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.AppPower;

/// <summary>An app the meters have shown: the panel's calls must name one of these (or a rule).</summary>
public sealed record AppPowerKnown(string Exe, string? Path, string Label, string? Access = null, long N = 0);

/// <summary>What the helper did for one rule. <paramref name="Shared"/>: false = a limit counts per process until the
/// app starts again, true = for the whole app, null = not said.</summary>
public sealed record AppPowerStatus(long Applied, IReadOnlyList<AppPowerDenied> Denied, bool? Shared);

/// <summary>
/// App power's live state (lib/apppower-core.js createLive): the rules, what the helper did with them, and the apps
/// the meters have shown. The feature owns it; the top bar reads it through <see cref="Decorate"/>, so each CPU, RAM
/// and GPU row says which app it is and whether it may be changed. Host thread only.
/// <para>A decorated row keeps its own fields and gains: <c>key</c> (null = no app can be named), <c>label</c>,
/// <c>n</c>, <c>ctl</c> (may be changed), <c>why</c> (why not), <c>deny</c> (what Windows refused), <c>set</c>,
/// <c>remembered</c>, <c>shared</c>, <c>test</c>. The sample gains <c>apppower</c> {gpus, gpuLow, gpuLowWhy, gpuPref, test}.</para>
/// </summary>
public sealed class AppPowerLive
{
    /// The running Mantle's. The tests make their own.
    public static AppPowerLive Shared { get; } = new();

    const int KnownMax = 300;
    static readonly string[] Meters = { "cpu", "mem", "gpu" };
    readonly OrderedDictionary<string, AppPowerKnown> _known = new(StringComparer.Ordinal);

    /// The feature is on and its helper has answered.
    public bool Running
    {
        get => _running;
        set { if (_running == value) return; _running = value; RunningChanged?.Invoke(); }
    }
    bool _running;
    /// Its rows can be drawn from now on, or no more: a menu that is open already is drawn again at once.
    public event Action? RunningChanged;
    /// Every write is a dry run.
    public bool Test { get; set; }
    public string? OwnExe { get; set; } = Environment.ProcessPath;
    /// The user's rules: remembered, or for this session only. In the order they were made.
    public OrderedDictionary<string, AppPowerRule> Rules { get; } = new(StringComparer.Ordinal);
    public IReadOnlyList<JsonNode?> Auto { get; private set; } = Array.Empty<JsonNode?>();
    public Dictionary<string, AppPowerStatus> Status { get; } = new(StringComparer.Ordinal);
    public AppPowerCaps Caps { get; set; } = new();
    /// The feature: send the table again.
    public Action? OnChange { get; set; }

    public int KnownCount => _known.Count;
    public AppPowerKnown? Known(string key) => _known.TryGetValue(key, out var k) ? k : null;

    /// The app a key means: what the meters showed, else its rule.
    public AppPowerKnown? Find(string key) => Known(key) ?? (Rules.TryGetValue(key, out var r) ? new(r.Exe, r.Path, r.Label) : null);

    public void Remember(string key, AppPowerKnown info)
    {
        _known.Remove(key);
        _known.Add(key, info);
        if (_known.Count > KnownMax) _known.RemoveAt(0);
    }

    /// One app's state as the panel draws it; null for an app nobody has seen.
    public JsonObject? Row(string key, long n = 0, string? access = null)
    {
        if (Find(key) is not { } info) return null;
        var rule = Rules.TryGetValue(key, out var r) ? r : null;
        var st = Status.TryGetValue(key, out var s) ? s : null;
        var label = rule?.Label ?? info.Label;
        var why = AppPowerRules.ProtectedWhy(info.Exe, info.Path, access, label, OwnExe);
        return Fields(key, label, n > 0 ? n : info.N > 0 ? info.N : 1, why,
            st != null && why == null ? AppPowerRules.DenyWords(label, st.Applied, st.Denied) : null,
            rule?.Set ?? AppPowerSet.Default, rule is { Remember: true }, rule is { Set.Capped: true } ? st?.Shared : null);
    }

    JsonObject Fields(string? key, string label, long n, string? why, string? deny, AppPowerSet set, bool remembered, bool? shared) => new()
    {
        ["key"] = key, ["label"] = label, ["n"] = n, ["ctl"] = why == null, ["why"] = why, ["deny"] = deny,
        ["set"] = set.ToJson(), ["remembered"] = remembered, ["shared"] = shared, ["test"] = Test,
    };

    /// <summary>The meters' sample with every CPU, RAM and GPU row's state on it: a copy, or the sample itself while
    /// App power is not running.</summary>
    public JsonObject? Decorate(JsonObject? sample)
    {
        if (!Running || sample == null) return sample;
        var o = (JsonObject)sample.DeepClone();
        foreach (var meter in Meters)
            if (o[meter]?["top"] is JsonArray top)
                foreach (var row in top.OfType<JsonObject>()) DecorateRow(row);
        o["apppower"] = new JsonObject
        {
            ["gpus"] = Caps.Gpus, ["gpuLow"] = Caps.GpuLow, ["gpuLowWhy"] = Caps.GpuLowWhy, ["gpuPref"] = Caps.GpuPref, ["test"] = Test,
        };
        return o;
    }

    void DecorateRow(JsonObject row)
    {
        var name = AppPowerRules.Text(row["name"]);
        var exe = AppPowerRules.ExeOf(AppPowerRules.Text(row["exe"]), name);
        var path = AppPowerRules.Text(row["path"]) is { Length: > 0 } p ? p : null;
        var access = AppPowerRules.Text(row["access"]);
        var n = AppPowerRules.CountOf(AppPowerRules.Int(row["n"]), name);
        var label = AppPowerRules.FriendlyName(exe, path, OwnExe);
        JsonObject fields;
        if (AppPowerRules.KeyFor(exe, path) is { } key)
        {
            Remember(key, new(exe, path, label, access, n));
            fields = Row(key, n, access)!;
        }
        else fields = Fields(null, label, n, AppPowerRules.ProtectedWhy(exe, null, access, exe, OwnExe) ?? AppPowerRules.UnknownAppWords, null, AppPowerSet.Default, false, null);
        foreach (var (k, v) in fields.ToArray()) { fields.Remove(k); row[k] = v; }
    }

    /// The table the helper enforces.
    public List<AppPowerRule> Table() => AppPowerRules.Merge(Rules.Values, Auto);

    /// PHASE 2 (Auto mode) plugs in here: its rules now, under the user's own.
    public void SetAuto(IEnumerable<JsonNode?>? list)
    {
        Auto = list?.Select(x => x?.DeepClone()).ToArray() ?? Array.Empty<JsonNode?>();
        OnChange?.Invoke();
    }
}
