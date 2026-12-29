using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A line of the sidebar. <see cref="Down"/> = why it could not be loaded: it stays listed with its reason and
/// claims nothing.</summary>
public sealed record MapSection(SectionDef Def, IReadOnlyList<MapPage> Pages, string? Down)
{
    public string Id => Def.Id;
    public string Title => Def.Title;
    /// Its one page is the section itself: no list of pages and no page name in the crumb.
    public bool Single => Pages.Count == 1 && Pages[0].Def.Id == Def.Id;
}
public sealed record MapPage(PageDef Def, string? Down);

/// <summary>Where a link lands. <see cref="Page"/> null = the section's list of pages, or its only page. <see cref="Row"/> is
/// the row to scroll to and mark. <see cref="Down"/> = nothing of it can be drawn, and why.</summary>
public sealed record Spot(string Section, string? Page = null, string? Row = null, string? Down = null)
{
    public static readonly Spot Home = new("home");
}

/// A page of Windows Settings at the foot of a page: Mantle's own page has it (<see cref="To"/>), or Windows' opens.
public sealed record MoreLink(string Label, string Uri, Place? To);

/// <summary>The sections and pages there are, checked and in order: the sidebar, deep links and claimed
/// <c>ms-settings:</c> pages (ui/settings/model.js sectionModel, resolve, more). One page that throws or is wrong is one
/// page down; the rest stands. It never changes once made.</summary>
public sealed partial class SettingsMap
{
    [GeneratedRegex("^[a-z][a-z0-9-]{0,39}$")] private static partial Regex Id();
    [GeneratedRegex(@"^[A-Za-z0-9_.+-]{1,80}$")] private static partial Regex RowId();
    [GeneratedRegex("^ms-settings:[a-z0-9-]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Uri();

    /// The section ids of before the categories, which links still use.
    static readonly string[] Old = ["display", "sound", "notifications", "power", "bluetooth", "network", "apps"];

    readonly Dictionary<string, MapSection> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<string, Place> _owner = new(StringComparer.Ordinal), _rows = new(StringComparer.Ordinal), _claims = new(StringComparer.OrdinalIgnoreCase);

    /// The sidebar, top to bottom.
    public IReadOnlyList<MapSection> Sections { get; }
    /// Everything that is down, "id: why". A test holds this empty for the real pages.
    public IReadOnlyList<string> Faults { get; }

    /// <summary>Every section and page of Mantle Settings. The generated catalog is internal to this assembly, so this is how
    /// the app gets it.</summary>
    public static IReadOnlyList<SectionSource> Real => Mantle.Generated.SettingsCatalog.All;
    /// Why Settings has nothing to show, when there is not one section.
    public const string Nothing = "Mantle did not find its settings pages";

    /// <param name="sources"><see cref="Real"/>.</param>
    public SettingsMap(IReadOnlyList<SectionSource> sources, Action<string>? log = null)
    {
        var faults = new List<string>();
        void Fault(string id, string why) { faults.Add(id + ": " + why); log?.Invoke($"settings: {id} is down: {why}"); }
        var list = new List<MapSection>();
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);   // old id -> the page that took it
        var used = new HashSet<string>(StringComparer.Ordinal);               // row ids
        var ids = sources.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var src in sources.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            if (_byId.ContainsKey(src.Id)) continue;
            var def = Make(src.Make, out var down) ?? new SectionDef(src.Id, src.Id);
            down ??= Wrong(def, src);
            var pages = down != null ? new List<MapPage>() : src.Pages.Select(p => PageOf(p, src.Id, used, ids, taken)).OrderBy(p => p.Def.Order).ToList();
            var s = new MapSection(def with { Order = def.Order ?? 500, Pages = pages.Select(p => p.Def).ToArray() }, pages, down);
            _byId[src.Id] = s; list.Add(s);
            if (down != null) { Fault(src.Id, down); continue; }
            foreach (var p in pages) if (p.Down != null) Fault(src.Id + "/" + p.Def.Id, p.Down);
            Claim(def.Uris, new Place(src.Id));
            foreach (var p in pages.Where(p => p.Down == null))
            {
                var at = new Place(src.Id, s.Single ? null : p.Def.Id);
                Claim(p.Def.Uris, at);
                foreach (var old in p.Def.Replaces) _owner[old] = at;
                foreach (var r in p.Def.Rows) { _rows[r.Id] = at; Claim(r.Uris, at with { Row = r.Id }); }
            }
        }
        Sections = list.OrderBy(s => s.Def.Group).ThenBy(s => s.Def.Order).ToArray();   // OrderBy keeps the id order of equals
        if (list.Count == 0) { faults.Add("settings: " + Nothing); log?.Invoke("settings: there is not one section to show"); }
        Faults = faults;
    }

    void Claim(IEnumerable<string> uris, Place to) { foreach (var u in uris) _claims.TryAdd(u, to); }

    static T? Make<T>(Func<T> make, out string? down) where T : class
    {
        down = null;
        try { var d = make(); if (d == null) down = "it gave nothing"; return d; }
        catch (Exception e) { e = e is TypeInitializationException { InnerException: { } i } ? i : e; down = PlatformWords.Why(e); return null; }
    }

    static string? Wrong(SectionDef d, SectionSource src)
    {
        if (d.Id != src.Id || !Id().IsMatch(d.Id)) return $"its id \"{d.Id}\" must be lower-case letters, digits and -, starting with a letter";
        if (string.IsNullOrWhiteSpace(d.Title)) return "it has no title";
        if (src.Pages.Count == 0) return "it has no pages";
        return d.Uris.All(Uri().IsMatch) ? null : "its uri must be an ms-settings: page";
    }

    static MapPage PageOf(PageSource src, string section, HashSet<string> used, HashSet<string> sections, Dictionary<string, string> taken)
    {
        var p = Make(src.Make, out var down);
        if (p == null) return new(new PageDef(src.Id, src.Id), down);
        if (p.Id != src.Id || !Id().IsMatch(p.Id)) down = $"its id \"{p.Id}\" must be lower-case letters, digits and -, starting with a letter";
        else if (string.IsNullOrWhiteSpace(p.Title)) down = "it has no title";
        else if (!p.Uris.All(Uri().IsMatch)) down = "its uri must be an ms-settings: page";
        else
        {
            var here = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in p.Rows)
            {
                if (!RowId().IsMatch(r.Id)) down = $"the row id \"{r.Id}\" may have letters, digits and _ . + - only, up to 80";
                else if (used.Contains(r.Id) || !here.Add(r.Id)) down = $"the row id \"{r.Id}\" is used twice";
                else if (r.Keywords != null && string.IsNullOrWhiteSpace(r.SearchLabel ?? r.Label)) down = $"the row \"{r.Id}\" has no label";
                else if (!r.Uris.All(Uri().IsMatch)) down = $"the row \"{r.Id}\": its uri must be an ms-settings: page";
                if (down != null) break;
            }
            foreach (var old in p.Replaces)
                down ??= !Old.Contains(old) ? $"it replaces \"{old}\", which is not one of {string.Join(", ", Old)}"
                    : old != section && sections.Contains(old) ? $"it replaces \"{old}\", which is a section of its own"
                    : taken.TryGetValue(old, out var by) ? $"it replaces \"{old}\", which the page {by} already replaces" : null;
            if (down == null) { used.UnionWith(here); foreach (var old in p.Replaces) taken[old] = p.Title; }
        }
        return new(p, down);
    }

    public MapSection? Section(string id) => _byId.GetValueOrDefault(id);

    /// The page to draw at a place, or null: a list of the section's pages, or nothing because it is down.
    public PageDef? PageAt(Spot at)
        => at.Down != null || Section(at.Section) is not { Down: null } s ? null
         : s.Single ? s.Pages[0].Def : s.Pages.FirstOrDefault(p => p.Def.Id == at.Page)?.Def;

    /// <summary>Where a link lands: <c>settings.open {section, page, row}</c>, a press in the sidebar, a search result. A
    /// row's own place wins over the section named with it, and an old section id goes to the section that took it over.</summary>
    public Spot Resolve(string? section, string? page = null, string? row = null)
    {
        if (string.IsNullOrEmpty(row)) row = null;
        if (row != null && _rows.TryGetValue(row, out var own)) (section, page) = (own.Section, own.Page);
        else if (row?.Split('.')[0] is { } pre && (_byId.ContainsKey(pre) || _owner.ContainsKey(pre))) { if (pre != section) page = null; section = pre; }
        if (section != null && _owner.TryGetValue(section, out var o)) { (section, var was) = (o.Section, page); page = o.Page ?? was; }
        if (section == null || Section(section) is not { } s) return Spot.Home;
        if (s.Down != null) return new(s.Id, Down: s.Down);
        if (s.Single) return new(s.Id, null, s.Pages[0].Down == null ? row : null, s.Pages[0].Down);
        var p = s.Pages.FirstOrDefault(x => x.Def.Id == page);
        return p == null ? new(s.Id) : new(s.Id, p.Def.Id, p.Down == null ? row : null, p.Down);
    }
    public Spot Resolve(Place to) => Resolve(to.Section, to.Page, to.Row);

    /// Mantle's place for a page of Windows Settings, or null: only Windows has it.
    public Place? ClaimOf(string? uri) => uri != null && _claims.TryGetValue(uri, out var p) ? p : null;

    /// The line above the page: "System", "Power". One name for a section without sub-pages.
    public IReadOnlyList<string> Crumb(Spot at)
        => Section(at.Section) is not { } s ? new[] { "Home" }
         : s.Pages.FirstOrDefault(p => !s.Single && p.Def.Id == at.Page) is { } page ? new[] { s.Title, page.Def.Title } : new[] { s.Title };

    /// <summary>The foot of a page: the ones with <see cref="MoreLink.To"/> are "Related settings", the rest "More in
    /// Windows Settings". A link to the place itself is left out.</summary>
    public IReadOnlyList<MoreLink> More(Spot at)
        => (at.Page is { } p && Foot.TryGetValue(p, out var l) ? l : Foot.GetValueOrDefault(at.Section) ?? Array.Empty<(string, string)>())
            .Select(m => new MoreLink(m.Item1, "ms-settings:" + m.Item2, ClaimOf("ms-settings:" + m.Item2)))
            .Where(m => m.To == null || Resolve(m.To) is var to && (to.Section != at.Section || to.Page != at.Page)).ToArray();

    /// <summary>The dot beside a section's name, as its tooltip, or null. <paramref name="unhealthy"/> = how many of Mantle's
    /// features need a look (<see cref="Health"/>).</summary>
    public string? Dot(MapSection s, int unhealthy)
        => s.Down != null ? "Could not be loaded: " + PlainWords.Of(s.Down) : s.Id == "mantle" && unhealthy > 0 ? unhealthy + " not healthy" : null;

    static readonly Dictionary<string, (string, string)[]> Foot = new()
    {
        ["home"] = [("Windows Update", "windowsupdate"), ("Personalization", "personalization"), ("Privacy & security", "privacy"), ("Accounts", "yourinfo")],
        ["display"] = [("Scale & layout", "display"), ("HDR", "display-hdr"), ("Graphics", "display-advancedgraphics"), ("Night light schedule", "nightlight")],
        ["sound"] = [("Sound devices", "sound-devices"), ("Volume mixer", "apps-volume"), ("All sound settings", "sound")],
        ["bluetooth"] = [("Add a device", "bluetooth"), ("Devices", "connecteddevices"), ("Mouse", "mousetouchpad"), ("Printers & scanners", "printers")],
        ["network"] = [("Known Wi-Fi networks", "network-wifisettings"), ("Advanced network settings", "network-advancedsettings"), ("VPN", "network-vpn"), ("Airplane mode", "network-airplanemode")],
        ["power"] = [("Screen and sleep", "powersleep"), ("Energy saver", "batterysaver-settings"), ("Power & battery", "batterysaver")],
        ["notifications"] = [("Notifications", "notifications"), ("Focus", "quiethours")],
        ["apps"] = [("Startup apps", "startupapps"), ("Advanced app settings", "advanced-apps"), ("Apps for websites", "appsforwebsites")],
        ["mantle"] = [("Multitasking", "multitasking"), ("Clipboard", "clipboard"), ("Taskbar", "taskbar")],
        ["shortcuts"] = [("Keyboard", "keyboard"), ("Accessibility keyboard", "easeofaccess-keyboard")],
        ["about"] = [("About this PC", "about"), ("Windows Update", "windowsupdate")],
    };
}
