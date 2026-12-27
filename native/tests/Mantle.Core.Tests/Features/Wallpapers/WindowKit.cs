using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>The Wallpapers window over a made-up library in memory. Jobs run at once unless <see cref="Held"/>; time moves only when the test says so.</summary>
sealed class WindowKit : IWallpaperShelf
{
    public readonly List<string> Calls = new(), Log = new(), Opened = new();
    public readonly List<WallpaperGoTo> GoTo = new();
    public readonly List<string> Scrolled = new();
    public readonly List<(DateTimeOffset At, Action Run)> Timers = new();
    public readonly Queue<Action> Waiting = new();
    public bool Held;
    public DateTimeOffset Clock = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
    public List<WallpaperCard> Own = new(), Photos = new(), Gone = new();
    public string? Selected;
    public WallpaperListing Base = new() { State = new(true, null, null, false, "", true, ""), Categories = new[] { "Mountains", "Sea" }, LivelyInstalled = true, Dir = @"X:\made-up\wallpapers" };
    /// "set" -> what the next such call answers instead of working; "" throws.
    public readonly Dictionary<string, string> Refuse = new();
    public WallpaperPropSet? PropSet = new(Array.Empty<WallpaperProp>(), new JsonObject(), "");
    public Dictionary<string, IReadOnlyList<string>> Options = new();
    public Func<IReadOnlyList<string?>, IReadOnlyList<WallpaperAdded>> Adding = _ => Array.Empty<WallpaperAdded>();
    public LivelyReport Report = new("", true, "2 of 2 in the library", Array.Empty<LivelyLine>(), null);
    public int Reads, Closed;
    WallpapersWindow? _w;

    public static WallpaperCard Card(string id, string type = "video", string? title = null) => new(id, title ?? "Title " + id, type, WallpaperKinds.Label(type), $@"X:\made-up\{id}.jpg", "", false,
        "Added 2026-03-01", "", "", "", WallpaperHealth.Fine, new("playing", "", Array.Empty<string>()), false, false, false, false);
    public static WallpaperCard Photo(string id, string category, string credit = "A. Person") => Card("builtin:" + id, "picture", id) with {
        Preset = true, Category = category, Credit = credit, CreditUrl = credit == "" ? "" : "https://example.com/" + id, Origin = "Built in" };

    /// <summary>Three of his (a on the desktop) and four photos.</summary>
    public static WindowKit Usual() => new() {
        Own = { Card("a"), Card("b", "picture"), Card("c", "gif") }, Selected = "a",
        Photos = { Photo("Peak", "Mountains"), Photo("Wave", "Sea"), Photo("Ridge", "Mountains"), Photo("Bay", "Sea", "") },
    };

    public WallpapersWindow W => _w ?? Open();
    public WallpapersShow S => W.Show;
    public WallpapersWindow Open(bool thumbs = false)
    {
        var w = _w = new WallpapersWindow(this, new WallpaperLanes(Run, Run, Run, (t, a) => Timers.Add((Clock + t, a))) { Now = () => Clock, Log = Log.Add });
        w.KeyboardTo += GoTo.Add; w.ScrollTo += Scrolled.Add; w.OpenPage += Opened.Add; w.CloseAsked += () => Closed++;
        if (thumbs) { w.ThumbWanted += j => Calls.Add("draw " + j.Id + " " + j.File); Push(); }
        return w;
    }

    void Run(Action a) { if (Held) Waiting.Enqueue(a); else a(); }
    public void Flush() { while (Waiting.TryDequeue(out var a)) a(); }
    public void Wait(double seconds)
    {
        var until = Clock + TimeSpan.FromSeconds(seconds);
        while (Timers.Where(t => t.At <= until).OrderBy(t => t.At).Cast<(DateTimeOffset At, Action Run)?>().FirstOrDefault() is { } t) { Timers.Remove(t); Clock = t.At; t.Run(); }
        Clock = until;
    }
    public void Push() => Changed?.Invoke();
    public WallpaperTile Tile(string id) => S.Tiles.Single(t => t.Id == id);
    public void Edit(string id, Func<WallpaperCard, WallpaperCard> f) { foreach (var l in new[] { Own, Photos }) if (l.FindIndex(c => c.Id == id) is >= 0 and var i) l[i] = f(l[i]); }

    // ---- the library ----

    public event Action? Changed;
    WallpaperCard Now(WallpaperCard c) => c with { Selected = c.Id == Selected };
    public WallpaperListing Read()
    {
        Reads++;
        if (Refuse.ContainsKey("read")) throw new InvalidOperationException("secret detail");
        var all = Own.Concat(Photos).Select(Now).ToArray();
        var on = all.FirstOrDefault(c => c.Selected) ?? Gone.FirstOrDefault(c => c.Id == Selected);
        return Base with { Own = all.Where(c => !c.Preset).ToArray(), BuiltIn = all.Where(c => c.Preset).ToArray(), Current = on,
            State = Base.State with { Id = on?.Id, Title = on?.Title } };
    }
    WallpaperAnswer Do(string what, string call, Func<WallpaperAnswer> f)
    {
        Calls.Add(call);
        if (!Refuse.TryGetValue(what, out var why)) return f();
        return why == "" ? throw new InvalidOperationException("secret detail") : WallpaperAnswer.No(why);
    }
    public WallpaperAnswer Set(string id) => Do("set", "set " + id, () => { Selected = id; return new(true, "", id); });
    public WallpaperAnswer Shuffle(string? category) => Do("shuffle", "shuffle " + (category ?? "any"),
        () => { Selected = Photos.Last(p => p.Id != Selected && (category == null || p.Category == category)).Id; return new(true, "", Selected); });
    public (string? Url, string Reason) CreditPage(string id) { Calls.Add("credit " + id); return Base.Test ? (null, "Test run, nothing opened: Mantle would open https://example.com/x") : ("https://example.com/x", ""); }
    public IReadOnlyList<WallpaperAdded> Add(IReadOnlyList<string?> paths) { Calls.Add("add " + paths.Count); if (Refuse.ContainsKey("add")) throw new InvalidOperationException(); return Adding(paths); }
    (int At, WallpaperCard Card)? _removed;
    public WallpaperAnswer Remove(string id) => Do("remove", "remove " + id, () => {
        int at = Own.FindIndex(c => c.Id == id);
        _removed = (at, Own[at]);
        Own.RemoveAt(at);
        if (Selected == id) Selected = Own.FirstOrDefault()?.Id;
        return new(true, "", id);
    });
    public WallpaperAnswer Undo(string id) => Do("undo", "undo " + id, () => { Own.Insert(_removed!.Value.At, _removed.Value.Card); return new(true, "", id); });
    public LivelyReport Import(bool force) { Calls.Add("import " + force); if (Refuse.ContainsKey("import")) throw new InvalidOperationException(); return Report; }
    public WallpaperAnswer SetPaused(bool paused) => Do("pause", "pause " + paused, () => { Base = Base with { UserPaused = paused, State = Base.State with { Paused = paused } }; return new(true); });
    public (WallpaperPropSet? Set, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, string Reason) Props(string id)
    {
        Calls.Add("props " + id);
        if (Refuse.TryGetValue("props", out var why)) return why == "" ? throw new InvalidOperationException() : (null, Options, why);
        return (PropSet, Options, PropSet?.Reason ?? "");
    }
    public WallpaperAnswer SetProp(string id, string name, JsonNode? value, bool save)
        => Do("prop", $"{(save ? "save" : "send")} {id}.{name}={value?.ToJsonString()}", () => new(true, "", id));
    public WallpaperAnswer ResetProps(string id) => Do("reset", "reset " + id, () => new(true, "", id));
    public string? VideoFile(string id) => $@"X:\made-up\{id}.mp4";
    public WallpaperAnswer SetThumb(string id, byte[] jpeg) => Do("thumb", $"thumb {id} {jpeg.Length}", () => { Edit(id, c => c with { NeedsThumb = false, Thumb = "t.jpg" }); return new(true); });
    public WallpaperAnswer ThumbFailed(string id, string why) => Do("nothumb", $"nothumb {id}: {why}", () => { Edit(id, c => c with { NeedsThumb = false, Health = WallpaperHealth.No("Mantle can't play this video: " + why) }); return new(true); });

    // ---- the words ----

    static readonly Regex Jargon = new(@"sidecar|hwnd|\bIPC\b|renderer|dryRun|undefined|\bnull\b|NaN|\[object|Chromium|0x8007|\bE[A-Z]{4,}\b|Exception|secret detail|  ");
    /// <summary>Everything he can read right now, checked for words he should never see.</summary>
    public static string Words(WallpapersWindow w)
    {
        string all = string.Join("\n", Texts(w.Show).Concat(Texts(w.Editor?.Fields)).Append(w.Editor?.Trouble ?? ""));
        if (Jargon.Match(all) is { Success: true } m) throw new Xunit.Sdk.XunitException($"he would read \"{m.Value}\" in: {all}");
        return all;
    }

    /// Every string in a record of the model, however deep.
    static IEnumerable<string> Texts(object? o) => o switch {
        null => Array.Empty<string>(),
        string t => new[] { t },
        JsonNode => Array.Empty<string>(),
        System.Collections.IEnumerable many => many.Cast<object?>().SelectMany(Texts),
        _ when o.GetType() is { IsEnum: false } t && t.Namespace!.StartsWith("Mantle.Core.Features.Wallpapers") => t.GetProperties().Where(p => p.GetIndexParameters().Length == 0).SelectMany(p => Texts(p.GetValue(o))),
        _ => Array.Empty<string>(),
    };
}
