using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Settings;

/// <summary>
/// Round 3a (SETM, Core half): Mantle Settings' service, ported for FUNCTION from Electron master 6f5735bb
/// lib/features/settings.js (never its look). It is the read and write road for every feature's switch and options
/// (autopause, topbar, corners, gamemode and the rest): <c>settings.mantle</c> reads them, <c>settings.enable</c> and
/// <c>settings.option</c> write them through the host (FeatureHost.TrySetEnabled / SetOptionAsync, logged "by Mantle
/// Settings"), <c>settings.switcher</c> and <c>settings.keepReady</c> pass to the switcher and keep-ready, and a switch,
/// option or health change anywhere (the tray, a card, a game) pushes ONE <c>settings.changed</c> 120 ms later while
/// a window is up.
///
/// Round 3a, App half: in the catalog now, with Win+I. Win+I toggles the island (open: at Home, or where a link asked;
/// up: closed). The App hands <see cref="Host.Show"/> and <see cref="Host.Hide"/> (the island, Surfaces/Settings) through
/// <see cref="Configure"/>; with no Show the feature is unhealthy with <see cref="NoSurface"/>, so the host hands Win+I
/// back to Windows instead of swallowing it. A rest (a game), a stop or the switch going off closes the island.
/// </summary>
[Feature("settings", "Mantle Settings (Win+I)", true, Chords = new[] { "Win+I" }, Rest = true)]
public sealed partial class SettingsFeature : IFeature
{
    public const string Name = "settings";
    public const string Label = "Mantle Settings (Win+I)";
    public const string ChangedEvent = "settings.changed";
    public const string NavEvent = "settings.nav";
    public const string NoSurface = "Mantle Settings is not drawn in native Mantle yet, so Win+I stays Windows' own";
    public const string StoppedWords = "Mantle Settings is stopped";
    public const string OffWords = "Mantle Settings is switched off (the tray menu, or Mantle Settings > Mantle)";
    public const string NoSwitcher = "Mantle's switcher settings are not reachable from here";
    public const string NoKeepReady = "the keep-ready switches are not reachable from here";
    public const string NoDialogInTest = "a test run never opens a folder dialog";
    public const string NotOpen = "the Settings window is not open";
    public const string OnMustBeBool = "on must be true or false";
    /// <summary>PKG-048: Win+I whose window has not said it is up (settings.shown) after this long opens Windows Settings instead,
    /// and Mantle's own is closed, also when it still comes later. Only the key does this; a test run only says it.</summary>
    public const int ShownWaitMs = 1000;
    public const string NoWindowsOpener = "this build cannot open Windows Settings yet";

    /// <summary>What the feature is given. <paramref name="Show"/> opens or fronts the window at a place (null = it is up,
    /// else why not); <paramref name="Call"/> is the command bus (switcher.settings / switcher.set);
    /// <paramref name="KeepReady"/> the keep-ready switches; <paramref name="OpenWindows"/> opens an ms-settings: page
    /// (null = opened, else why not). <paramref name="Hide"/> closes the island (Win+I while it is up, a rest, the switch
    /// going off), with why; null = it is closing, else why not. <paramref name="PickFolder"/> opens Windows' folder dialog
    /// over the island (its title, the folder it starts in). <paramref name="LogFile"/> is this run's log file (null = About says it does not know);
    /// <paramref name="OpenFolder"/> opens its folder (null = Windows' shell does; null from it = opened, else why not).
    /// <paramref name="Ended"/>: this run of the feature is over, so what was made over its <see cref="Road"/> goes, while a last call still gets out.
    /// <paramref name="Glass"/>: what the window is painted with, as its glass says it (<see cref="GlassOf"/>); called on the host thread, null = no window.</summary>
    public sealed record Host(Func<JsonObject, string?>? Show = null, Func<string, JsonObject?, ValueTask<CommandResult>>? Call = null,
        KeepReady? KeepReady = null, Func<string, string?>? OpenWindows = null, HostClock? Clock = null, Func<string, string?>? Hide = null,
        Func<string, string?, Task<FolderPick>>? PickFolder = null, Action? Gone = null, string? LogFile = null, Func<string, Task<string?>>? OpenFolder = null, Func<bool>? Behind = null,
        Action? Ended = null, Func<string?>? Glass = null);

    /// What the folder dialog gave: the folder, or why it did not open; neither = cancelled.
    public readonly record struct FolderPick(string? Path, string? Reason);

    /// The descriptor a test loads it with (the same mark the catalog's has).
    public static FeatureDescriptor Descriptor(Host? host = null) =>
        FeatureDescriptor.Of(new FeatureAttribute(Name, Label, true) { Chords = new[] { SettingsModel.Chord }, Rest = true }, () => new SettingsFeature(host ?? new Host()));

    static Host? _configured;
    /// The App's wiring (before the host loads its features): the island's Show and Hide, the bus.
    public static void Configure(Host h) => _configured = h;

    /// The live instance (the launcher's "Mantle Settings" row opens through it, on the host thread).
    public static SettingsFeature? Current { get; private set; }

    /// Tests: forget the module scope between runs.
    internal static void ResetModule() { _configured = null; Current = null; }

    readonly Host? _given;
    Host _h = null!;
    /// The catalog's: the App's <see cref="Configure"/> wiring, read at install.
    public SettingsFeature() { }
    public SettingsFeature(Host h) { _given = h ?? throw new ArgumentNullException(nameof(h)); }

    IFeatureContext _ctx = null!;
    IFeatureDirectory? _features;
    IDisposable? _changeTimer, _lateTimer;   // _lateTimer: Win+I waits for the window's word
    bool _handedOver;                        // Windows Settings was opened instead: a window that still comes goes again
    HostClock _clock = null!;
    bool _stopped, _windowUp, _failed;
    const string Ready = "Win+I opens Mantle Settings";
    public static string DidNotOpen(string why) => $"Mantle Settings did not open ({why}). Win+I opens Windows Settings until it does; Mantle Settings in the tray menu tries again";
    int _seq;
    JsonObject _nav = SettingsModel.Home(0);
    string? _lastWhat;

    /// The place the next window opens at (tests, and the screen).
    public JsonObject Nav => (JsonObject)_nav.DeepClone();

    /// <summary>The screen says when its window is up or gone: <c>settings.changed</c> is pushed only while it is up
    /// (Electron: only while <c>win</c> exists).</summary>
    public void WindowUp(bool up) { _windowUp = up; if (!up) { _changeTimer?.Dispose(); _changeTimer = null; } }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _features = (ctx as IFeatureHostAccess)?.Features;
        _clock = _h.Clock ?? new HostClock();   // made on the host thread, so its callbacks come back there
        Ended();         // a run that failed never stopped: nothing may go on over its road
        Current = this;
        ctx.Command("hello", Sync(_ => Hello()));
        ctx.Command("open", Sync(c => Open(c.Args, Str(c.Args, "via") is string v ? Cut(v, 60) : "a page")));
        ctx.Command("mantle", c => Guard(() => MantleAsync()));
        ctx.Command("enable", c => Guard(() => new ValueTask<CommandResult>(Enable(c.Args))));
        ctx.Command("option", c => Guard(() => OptionAsync(c.Args)));
        ctx.Command("pickFolder", c => Guard(() => PickFolderAsync(c.Args)));
        ctx.Command("switcher", c => Guard(() => SwitcherAsync(c.Args)));
        ctx.Command("keepReady", c => Guard(() => KeepReadyAsync(c.Args)));
        ctx.Command("about", Sync(_ => About()));
        ctx.Command("openLogs", c => Guard(OpenLogsAsync));
        ctx.Command("openWindows", Sync(c => OpenWindows(c.Args)));
        // the island says when it went away by itself (Esc, a click outside, Close), so the next Win+I opens it again
        // {failed} = it never came up: the feature says why, and as an unhealthy feature gives Win+I back to Windows, until an
        // open from the tray, the desktop or the bar works
        ctx.Command("closed", Sync(c =>
        {
            bool asked = _lateTimer != null;   // the key still waits for this window
            NoLate();
            WindowUp(false);
            _h.Gone?.Invoke();
            if (Str(c.Args, "failed") is { } why)
            {
                _failed = true; ctx.Health(false, DidNotOpen(why));
                if (asked) WindowsInstead("it did not open");
            }
            return Plain(true, null);
        }));
        ctx.Command("shown", Sync(_ => { CameUp(); return Plain(true, null); }));   // the island is on the screen
        // where the window was left: {x,y,w,h} in DIP after a move or resize; nothing = the saved place
        ctx.Command("place", c => Guard(() => PlaceAsync(c.Args)));
        ctx.OnChord(SettingsModel.Chord, _ => Toggle(SettingsModel.Chord));
        ctx.OnEnabled(on => { if (!on) Close("switched off"); });
        _features?.OnChange((what, _) => Changed(what));
        ctx.Health(_h.Show != null, _h.Show != null ? Ready : NoSurface);
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        Close(stop.Rest ? "a game started" : "Mantle Settings stopped");   // the island closes with it (Electron's rest rule)
        Ended();         // now, not when the window has gone: after this method Windows is asked for nothing more
        _stopped = true;
        NoLate();
        _changeTimer?.Dispose(); _changeTimer = null;
        _windowUp = false;   // a rest, a crash or a quit destroys the window (SETM-009)
        if (ReferenceEquals(Current, this)) Current = null;
        return ValueTask.CompletedTask;
    }

    void Ended()
    {
        try { _h.Ended?.Invoke(); }
        catch (Exception e) { _ctx.Log($"the Settings pages did not end cleanly ({e.GetType().Name})"); }
    }

    /// <summary>What the Settings pages ask everything through (the kit's one real road), for the window to make once per run of
    /// the feature (<see cref="Host.Ended"/>), on the host thread. <paramref name="owner"/> is that window's HWND in decimal, so an administrator prompt comes up over it.</summary>
    public Kit.ISettingsRoad Road(ICommandBus bus, IEvents events, Func<string?>? owner = null)
        => new Kit.SettingsRoad(_ctx.Platform, bus, events, _ctx.Settings, _clock, _ctx.Flags.Test, _ctx.Log, owner);

    /// <summary>Win+I: not up = open at Home (or where the last link asked, settings.open's rule); up but minimised or behind
    /// another window (<see cref="Host.Behind"/>) = bring it forward where it was left; in front = close it.</summary>
    public void Toggle(string via)
    {
        if (_windowUp && _h.Behind?.Invoke() != true) { Close(via); return; }
        var r = Open(default, via);
        if (!r.Ok) { _ctx.Log($"{via}: {r.Error}"); return; }
        _lateTimer = _clock.Later(TimeSpan.FromMilliseconds(ShownWaitMs), () =>
        {
            _lateTimer = null;
            if (_stopped || !_windowUp) return;
            if (_ctx.Flags.Test) { WindowsInstead($"it did not show within {ShownWaitMs} ms"); return; }
            _handedOver = true;
            Close($"it did not show within {ShownWaitMs} ms");
            WindowsInstead($"it did not show within {ShownWaitMs} ms");
        });
    }

    void NoLate() { _lateTimer?.Dispose(); _lateTimer = null; }

    /// The island says it is up. One whose key was already answered by Windows Settings goes again: never both.
    void CameUp()
    {
        NoLate();
        if (!_handedOver) return;
        _handedOver = false;
        if (_stopped) return;
        try { _h.Hide?.Invoke("Windows Settings was opened instead"); }
        catch (Exception e) { _ctx.Log($"the late window did not close ({PlatformWords.Why(e)})"); }
        _ctx.Log("the window came after Windows Settings was opened, so it was closed");
    }

    void WindowsInstead(string because)
    {
        if (_ctx.Flags.Test) { _ctx.Log($"{SettingsModel.Chord}: {because}; test mode: would open Windows Settings"); return; }
        string? no;
        try { no = _h.OpenWindows == null ? NoWindowsOpener : _h.OpenWindows("ms-settings:"); }
        catch (Exception e) { no = PlatformWords.Why(e); }
        _ctx.Log($"{SettingsModel.Chord}: {because}; " + (no == null ? "Windows Settings was opened instead" : $"Windows Settings did not open either ({no})"));
    }

    /// The island goes (a toggle, a rest, the switch going off). Nothing to do while it is not up.
    void Close(string why)
    {
        NoLate();
        if (!_windowUp) return;
        _windowUp = false;
        _changeTimer?.Dispose(); _changeTimer = null;
        string? no;
        try { no = _h.Hide?.Invoke(why) ?? (_h.Hide == null ? "this Mantle has no Settings island to close" : null); }
        catch (Exception e) { no = $"the island did not close ({PlatformWords.Why(e)})"; }
        _h.Gone?.Invoke();
        _ctx.Log(no == null ? $"closed ({why})" : $"did not close ({why}): {no}");
    }

    async ValueTask<CommandResult> PlaceAsync(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.EnumerateObject().MoveNext()) return CommandResult.Success(_ctx.Settings.TryGet("place", out var p) ? p : default);
        var o = new JsonObject();
        foreach (var k in new[] { "x", "y", "w", "h" })
            if (a.TryGetProperty(k, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var d) && Math.Abs(d) < 100_000) o[k] = Math.Round(d);
            else return CommandResult.Fail("a place is x, y, w and h, all numbers");
        var w = await _ctx.Settings.SetAsync("place", o).ConfigureAwait(true);
        return w.Ok ? CommandResult.Success() : CommandResult.Fail(w.Reason ?? "the place was not saved");
    }

    // ---- open, hello ----

    CommandResult Hello()
    {
        var o = new JsonObject { ["ok"] = true, ["test"] = _ctx.Flags.Test, ["hidden"] = false };
        foreach (var kv in _nav) o[kv.Key] = kv.Value?.DeepClone();
        return CommandResult.Success(El(o));
    }

    /// <summary>settings.open (settings.js:414-425): asked for a place goes there; asked for nothing (Win+I) opens at Home
    /// unless a window is up, which just comes to the front where the user left it.</summary>
    public CommandResult Open(JsonElement a, string via)
    {
        if (_stopped) return CommandResult.Fail(StoppedWords);
        if (!_ctx.Enabled) return CommandResult.Fail(OffWords);
        var n = SettingsModel.Nav(a, ++_seq);
        if (SettingsModel.Asked(n)) _nav = n;
        else if (!_windowUp) _nav = SettingsModel.Home(_seq);
        if (_h.Show == null) return CommandResult.Fail(NoSurface);
        var where = _nav["section"] is JsonNode sec ? $" at {sec.GetValue<string>()}" : "";
        NoLate();
        _handedOver = false;                                                  // asked for again: the window that comes is wanted
        string? why;
        var go = (JsonObject)_nav.DeepClone();
        go["via"] = via;                                                     // for the window's log lines only
        try { why = _h.Show(go); }
        catch (Exception e) { why = $"the window did not open ({PlatformWords.Why(e)})"; }
        if (why != null) { _ctx.Log($"did not open ({via}){where}: {why}"); return CommandResult.Fail(why); }
        _windowUp = true;
        if (_failed) { _failed = false; _ctx.Health(true, Ready); }
        _ctx.Log($"opened ({via}){where}");
        return CommandResult.Success(El(new JsonObject { ["ok"] = true, ["reason"] = null }));
    }

    // ---- the Mantle page: every feature's switch and options ----

    async ValueTask<CommandResult> MantleAsync()
    {
        var f = NeedFeatures();
        var list = f.List();
        var sw = await SwitcherViewAsync().ConfigureAwait(true);
        var o = new JsonObject
        {
            ["ok"] = true,
            ["features"] = new JsonArray(list.Select(x => (JsonNode?)SettingsModel.FeatureView(x)).ToArray()),
            ["switcher"] = JsonNode.Parse(sw.GetRawText()),
            ["shortcuts"] = SettingsModel.Shortcuts(list, sw),
            ["problems"] = new JsonArray(),
            ["notHealthy"] = SettingsModel.NotHealthy(list),
            ["keepReady"] = KeepView(),
        };
        return CommandResult.Success(El(o));
    }

    /// <summary>settings.enable {feature, on} (settings.js:723-726 over lib/features.js:383-393 trySetEnabled): an unknown
    /// feature, an <c>on</c> that is not true/false, a feature that did not load or was stopped at put-back, or a switch
    /// that did not move are refused in words; each answer carries the feature's record.</summary>
    CommandResult Enable(JsonElement a)
    {
        var f = NeedFeatures();
        var name = Str(a, "feature") ?? "";
        var info = f.List().FirstOrDefault(x => x.Name == name);
        if (info == null) return Answer(false, $"Mantle has no feature called \"{name}\"", null);
        if (!(a.ValueKind == JsonValueKind.Object && a.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False))
            return Answer(false, OnMustBeBool, info);
        var r = f.SetEnabled(name, on.GetBoolean());
        return Answer(r.Ok, r.Reason, r.Feature ?? f.List().FirstOrDefault(x => x.Name == name));
    }

    /// <summary>settings.option {feature, key, value} (settings.js:728-731): no value is a reset, as Electron's undefined is.</summary>
    async ValueTask<CommandResult> OptionAsync(JsonElement a)
    {
        var f = NeedFeatures();
        var value = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("value", out var v) ? v.Clone() : SettingsModel.Parse("null");
        var r = await f.SetOptionAsync(Str(a, "feature") ?? "", Str(a, "key") ?? "", value).ConfigureAwait(true);
        var o = new JsonObject { ["ok"] = r.Ok, ["reason"] = r.Reason, ["option"] = r.Option != null ? OptionNode(r.Option) : null };
        return CommandResult.Success(El(o));
    }

    /// <summary>settings.pickFolder {feature, key} (lib/features/settings.js): Windows' folder dialog, titled with the option's
    /// name and starting at its folder; the pick is saved through the host like any other option. Cancelled changes nothing.</summary>
    async ValueTask<CommandResult> PickFolderAsync(JsonElement a)
    {
        string feature = Str(a, "feature") ?? "", key = Str(a, "key") ?? "";
        var features = NeedFeatures();
        var f = features.List().FirstOrDefault(x => x.Name == feature);
        var opt = f?.Options.FirstOrDefault(o => o.Key == key && o.Option.Kind == FeatureOptionKind.Folder);
        CommandResult Say(bool ok, bool cancelled, string? reason, OptionView? o) => CommandResult.Success(El(new JsonObject
        {
            ["ok"] = ok, ["cancelled"] = cancelled, ["reason"] = reason, ["option"] = o != null ? OptionNode(o) : null,
        }));
        if (opt == null) return Say(false, false, $"{(f != null ? f.Label : $"\"{feature}\"")} has no folder option called \"{key}\"", null);
        // the app's own host is the configured one; a host given to the constructor is a unit test's, whose dialog is a fake
        if (_ctx.Flags.Test && _given == null) return Say(false, false, NoDialogInTest, opt);
        if (_h.PickFolder == null || !_windowUp) return Say(false, false, NotOpen, opt);
        var pick = await _h.PickFolder(opt.Label, opt.Value.ValueKind == JsonValueKind.String ? opt.Value.GetString() : null).ConfigureAwait(true);
        if (pick.Reason != null) return Say(false, false, $"the folder dialog did not open ({pick.Reason})", opt);
        if (pick.Path == null) return Say(true, true, null, opt);
        var r = await features.SetOptionAsync(feature, key, FeatureOptions.ToElement(pick.Path)).ConfigureAwait(true);
        return Say(r.Ok, false, r.Reason, r.Option ?? opt);
    }

    static JsonNode? OptionNode(OptionView v)
    {
        // the option exactly as features.list writes it (FeatureCommands.OptionNode is private): one throwaway record
        var info = new FeatureInfo("x", "x", Array.Empty<string>(), Array.Empty<string>(), true, true, "", true, false, null,
            Array.Empty<string>(), true, false, "", null, new[] { v });
        return JsonNode.Parse(FeatureCommands.ListJson(new[] { info })[0].GetProperty("options")[0].GetRawText());
    }

    // ---- the switcher's two switches, keep ready ----

    async ValueTask<JsonElement> SwitcherViewAsync()
    {
        if (_h.Call == null) return El(new JsonObject { ["ok"] = false, ["reason"] = NoSwitcher });
        try
        {
            var r = await _h.Call("switcher.settings", null).ConfigureAwait(true);
            return r.Ok ? r.Result : El(new JsonObject { ["ok"] = false, ["reason"] = $"Mantle's switcher settings could not be read ({r.Error})" });
        }
        catch (Exception e) { return El(new JsonObject { ["ok"] = false, ["reason"] = $"Mantle's switcher settings could not be read ({PlatformWords.Why(e)})" }); }
    }

    /// <summary>settings.switcher {altTab?, winKeys?} (settings.js:750-760): passed to switcher.set, which refuses an empty patch.</summary>
    async ValueTask<CommandResult> SwitcherAsync(JsonElement a)
    {
        if (_h.Call == null) return CommandResult.Success(El(new JsonObject { ["ok"] = false, ["reason"] = NoSwitcher, ["switcher"] = null }));
        var patch = new JsonObject();
        foreach (var k in new[] { "altTab", "winKeys" })
            if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False) patch[k] = b.GetBoolean();
        var r = await _h.Call("switcher.set", patch).ConfigureAwait(true);
        return r.Ok ? CommandResult.Success(r.Result) : CommandResult.Success(El(new JsonObject { ["ok"] = false, ["reason"] = r.Error, ["switcher"] = null }));
    }

    JsonNode KeepView()
    {
        if (_h.KeepReady == null) return new JsonObject { ["ok"] = false, ["reason"] = NoKeepReady, ["rows"] = new JsonArray() };
        var rows = new JsonArray(_h.KeepReady.View().Select(r => (JsonNode?)new JsonObject
        {
            ["surface"] = r.Surface, ["key"] = r.Key, ["on"] = r.On, ["mb"] = r.Mb, ["label"] = r.Label, ["help"] = r.Help,
        }).ToArray());
        return new JsonObject { ["ok"] = _h.KeepReady.Reason == null, ["reason"] = _h.KeepReady.Reason, ["rows"] = rows };
    }

    /// <summary>settings.keepReady {surface, on} (settings.js:715-721): with a surface, one switch; without, the rows.</summary>
    async ValueTask<CommandResult> KeepReadyAsync(JsonElement a)
    {
        var surface = Str(a, "surface");
        if (surface == null || _h.KeepReady == null) return CommandResult.Success(El(KeepView()));
        var on = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
        var r = await _h.KeepReady.SetAsync(surface, on).ConfigureAwait(true);
        return CommandResult.Success(El(new JsonObject { ["ok"] = r.Ok, ["reason"] = r.Reason, ["on"] = r.On, ["keepReady"] = KeepView() }));
    }

    // ---- Windows Settings ----

    /// <summary>settings.openWindows {uri} (settings.js:788-794): only ms-settings: pages; a test run opens nothing.</summary>
    CommandResult OpenWindows(JsonElement a)
    {
        var (uri, bad) = SettingsModel.WindowsUri(a);
        if (bad != null) return Plain(false, bad);
        if (_ctx.Flags.Test) return Dry($"opened Windows Settings at {uri}");
        if (_h.OpenWindows == null) return Plain(false, NoWindowsOpener);
        string? why;
        try { why = _h.OpenWindows(uri); }   // the reason alone; who asked adds what did not happen
        catch (Exception e) { _ctx.Log("a Windows page did not open: " + PlatformWords.Kind(e)); why = Kit.PlainWords.Broken; }
        return Plain(why == null, why);
    }

    // ---- the redraw push ----

    /// <summary>A switch, option or health change from anywhere: one settings.changed 120 ms later, while a window is up
    /// (settings.js:534-539). The newest "what" is sent.</summary>
    void Changed(string what)
    {
        if (_stopped || !_windowUp) return;
        _lastWhat = what;
        if (_changeTimer != null) return;
        _changeTimer = _clock.Later(TimeSpan.FromMilliseconds(SettingsModel.ChangeMs), () =>
        {
            _changeTimer = null;
            if (_stopped || !_windowUp) return;
            _ctx.Broadcast(ChangedEvent, El(new JsonObject { ["what"] = _lastWhat }));
        });
    }

    // ---- helpers ----

    IFeatureDirectory NeedFeatures() =>
        _features ?? throw new SaidException("this Mantle has no feature list to show");

    async ValueTask<CommandResult> Guard(Func<ValueTask<CommandResult>> f)
    {
        try { return await f().ConfigureAwait(true); }
        catch (Exception e)
        {
            _ctx.Log($"a command threw ({PlatformWords.Kind(e)})");
            return CommandResult.Success(El(new JsonObject { ["ok"] = false, ["reason"] = PlatformWords.Why(e) }));
        }
    }

    static CommandHandler Sync(Func<CommandCall, CommandResult> f) => c => new ValueTask<CommandResult>(f(c));

    static CommandResult Answer(bool ok, string? reason, FeatureInfo? feature = null) =>
        CommandResult.Success(El(new JsonObject { ["ok"] = ok, ["reason"] = reason, ["feature"] = feature != null ? SettingsModel.FeatureView(feature) : null }));

    static CommandResult Plain(bool ok, string? reason) =>
        CommandResult.Success(El(new JsonObject { ["ok"] = ok, ["reason"] = reason }));

    static CommandResult Dry(string what) =>
        CommandResult.Success(El(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["reason"] = $"test run: would have {what}; nothing was changed" }));

    static string? Str(JsonElement a, string k)
        => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
}
