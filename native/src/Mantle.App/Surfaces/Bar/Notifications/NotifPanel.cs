using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look.Levitate;
using Mantle.App.Surfaces.Bar.Frame;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static Mantle.App.Surfaces.Bar.Notifications.BarLook;

namespace Mantle.App.Surfaces.Bar.Notifications;

/// <summary>
/// The bar's notification centre (ui/bar/notifications.js build/paint, notifications.css .ntf*), lane native-r7-notif:
/// the head ("NOTIFICATIONS · N" and Clear all), the list grouped by app (icon or letter, name, count, dismiss-all), one
/// card per toast (logo, title, body clamped to 4 lines, attribution · age, dismiss, hero picture, the unread dot of a
/// toast that was new when the panel opened), the empty and unavailable states, the note, the plain-source detail and
/// the Win+N link to Windows' own centre. Everything goes through the host's notifs.* commands over a
/// <see cref="SurfaceLink"/> (caller "bar"); the list arrives as the "notifications" event. UI thread only.
/// Ids: notifs.panel, notifs.head, notifs.clear, notifs.list, notifs.empty, notifs.group.N (N = the group's place),
/// notifs.group.N.x, notifs.card.ID, notifs.card.ID.x, notifs.note, notifs.detail, notifs.windows.
/// In the islands look it is a levitated list panel (apps-r3/mantle-bar panels/notifs.css .nf): 360 wide with no border of
/// its own, a 40 head and a 40 foot from the island's edge, the cards on fill-1. The Electron look keeps the measures above.
/// </summary>
internal sealed class NotifPanel
{
    /// The islands look: PanelInk.Islands, fixed for the run (the pop-up host levitates the panel).
    static bool Lv => PanelInk.Islands;
    public static double WidthDip => Lv ? PopupLevitate.ListWidth : 340;
    /// The panel's own width: the Electron look's 1 px border takes 2, a levitated pop-up has none.
    static double Inner => Lv ? WidthDip : WidthDip - 2;
    static readonly string[] Bell = { "M8 2.2a3.9 3.9 0 0 0-3.9 3.9v2.6L2.9 11h10.2l-1.2-2.3V6.1A3.9 3.9 0 0 0 8 2.2Z", "M6.4 12.9a1.7 1.7 0 0 0 3.2 0" };

    public sealed record Room(Func<double, bool> Resize, Action<string> Close, Action<string, string> Keys);

    readonly Action<string> _log;
    readonly Room _room;
    SurfaceLink? _link;
    JsonObject? _data;
    string _note = "";
    readonly Dictionary<string, bool> _busy = new(StringComparer.Ordinal);
    HashSet<long> _wasUnread = new();
    bool _dark;
    DispatcherTimerLite? _ticker;

    public readonly Grid Root;
    readonly StackPanel _stack, _list;
    readonly ScrollViewer _scroll;
    readonly TextBlock _h, _noteEl, _detail;
    readonly Button _clear, _win;
    readonly Border _foot, _noteBox;

    /// Set by the bar while the pop-up is open.
    public bool Open { get; private set; }

    readonly ContentControl _sink;

    /// The centre holds the keyboard (BarWindow.NotifsKeyboard): a repaint keeps the focus inside it.
    public bool HasKeys { get; set; }

    /// A --test run logs where the keyboard went and what Enter opened (the ids only, never a title).
    public bool TestLog { get; set; }

    /// The keyboard was just taken: it rests on the stop before Clear all, not on a button Enter would press.
    public void FocusStart() => _sink.Focus(FocusState.Programmatic);
    /// Called with every list the panel takes (the bell repaints from it).
    public event Action<JsonObject?>? Changed;
    public JsonObject? Data => _data;

    public NotifPanel(Action<string> log, Room room)
    {
        _log = log; _room = room;
        Root = new Grid { Width = Inner };
        Uia(Root, "notifs.panel", "Notifications");
        // BAR-844: where the keyboard lands when the centre takes it, a 0x0 stop that does nothing on Enter (so an Enter
        // before any Tab never clears or opens anything); Tab goes on to Clear all and the cards
        _sink = new ContentControl { IsTabStop = true, UseSystemFocusVisuals = false, Width = 0, Height = 0, Tag = "sink" };
        AutomationProperties.SetAccessibilityView(_sink, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Root.Children.Add(_sink);
        _stack = new StackPanel { Padding = Lv ? new Thickness(0) : new Thickness(10, 11, 10, 9) };
        Root.Children.Add(_stack);

        // ---- the head (.ntf-head: padding 0 2 6, the h3 and Clear all on one line)
        var head = Lv ? new Grid { Height = PopupLevitate.HeadHeight, Padding = new Thickness(PopupLevitate.HeadPadLeft, 0, PopupLevitate.HeadPadRight, 0) }
            : new Grid { Padding = new Thickness(2, 0, 2, 6) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _h = new TextBlock { FontFamily = Font, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, CharacterSpacing = Lv ? 0 : 40 };
        Uia(_h, "notifs.head", "Notifications");
        head.Children.Add(_h);
        _clear = Link("notifs.clear", "Clear all", "Dismiss every notification in this list (here and in Windows' own centre)");
        Grid.SetColumn(_clear, 1);
        _clear.Click += (_, _) => _ = Act("all", "notifs.clear", new JsonObject(), "Could not clear them all");
        head.Children.Add(_clear);
        _stack.Children.Add(head);

        // ---- the list (.ntf-list: max 300 tall, 240 with a note or detail; 8 between groups)
        _list = Lv ? new StackPanel { Spacing = 12, Padding = new Thickness(4) } : new StackPanel { Spacing = 8 };   // .nf-list: gap 12, 4 round it
        Uia(_list, "notifs.list", "Notifications list");
        _scroll = new ScrollViewer { Content = _list, MaxHeight = 300, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (Lv) _scroll.Margin = new Thickness(PopupLevitate.ListPadding - 4, 0, PopupLevitate.ListPadding - 4, 4);
        Uia(_scroll, "notifs.scroll", "Notifications list");
        _stack.Children.Add(_scroll);

        // ---- the note (.pop .note: 9 above, an 8 padded hairline, warn ink)
        _noteEl = new TextBlock { FontFamily = Font, TextWrapping = TextWrapping.Wrap };
        Uia(_noteEl, "notifs.note", "Note");
        _noteBox = new Border { Child = _noteEl, Margin = new Thickness(0, 9, 0, 0), Padding = new Thickness(0, 8, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
        if (Lv) { _noteBox.Margin = new Thickness(16, 4, 16, 8); _noteBox.Padding = new Thickness(0); _noteBox.BorderThickness = new Thickness(0); }
        _stack.Children.Add(_noteBox);

        // ---- the foot (.ntf-foot: 7 above, a 6 padded hairline; the detail on its own line, the link right)
        var foot = new StackPanel { Spacing = 4 };
        _detail = new TextBlock { FontFamily = Font, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 2, 0), Visibility = Visibility.Collapsed };
        Uia(_detail, "notifs.detail", "Detail");
        foot.Children.Add(_detail);
        _win = Link("notifs.windows", "Windows notification centre", "Open Windows' own notification centre (Win+N): focus settings, and anything Mantle cannot do here");
        _win.HorizontalAlignment = HorizontalAlignment.Right;
        _win.Click += (_, _) => { _room.Close("its Windows notification centre link was clicked"); _room.Keys("win+n", "Windows notification centre"); };
        foot.Children.Add(_win);
        _foot = new Border { Child = foot, Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(0, 6, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        if (Lv) {   // .nf-foot: 40 tall with its line, from the island's edge
            foot.Spacing = 0;
            _detail.Margin = new Thickness(PopupLevitate.FootPadLeft, 8, PopupLevitate.FootPadLeft, 0);
            _win.Margin = new Thickness(0, 6, PopupLevitate.FootPadRight, 5);
            _foot.Margin = new Thickness(0); _foot.Padding = new Thickness(0);
        }
        _stack.Children.Add(_foot);
    }

    /// From the host (App.xaml.cs, block "notifications wiring"), on the UI thread.
    public void Attach(SurfaceLink link)
    {
        _link = link;
        link.On<NotificationsPayload>(NotificationCentre.Event, p => {
            if (p == null) return;
            Update(p.Body.ValueKind == JsonValueKind.Object ? JsonNode.Parse(p.Body.GetRawText()) as JsonObject : null);
        }, why => Update(NotificationWords.Deaf(why)));
    }

    /// notifications.js update(): the bell repaints; an open panel marks what arrived as seen and repaints.
    void Update(JsonObject? p)
    {
        _data = p;
        Changed?.Invoke(p);
        if (Open) { SeeAll(); Paint(); Fit(); }
    }

    JsonArray Toasts() => _data?["toasts"] as JsonArray ?? new JsonArray();

    /// Before the pop-up opens: repaint for the bar's theme and measure the height the panel needs (DIP).
    public double Prepare(bool dark)
    {
        _dark = dark;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        Paint();
        return Need();
    }

    /// The bar's theme changed while the centre is OPEN (BarWindow.NotifTheme): repainted in it at once, in place. The panel
    /// pins its own root theme, so the pop-up host's re-theme alone does not reach it. Nothing is read, reset or reopened:
    /// the list, the note, what is busy and the unread dots are the ones it holds; Paint keeps the keyboard's card, and the
    /// list's scroll offset is put back (clamped to the new height). No Resources key is written: Paint only sets brushes on
    /// properties and makes the cards anew. --test says the inks the head and the first card's body draw with now.
    public void Theme(bool dark)
    {
        double off = _scroll.VerticalOffset;
        _dark = dark;
        Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        Paint();
        Fit();
        if (off > 0) {
            _scroll.UpdateLayout();
            double to = Math.Min(off, _scroll.ScrollableHeight);
            if (Math.Abs(_scroll.VerticalOffset - to) > 0.5) _scroll.ChangeView(null, to, null, true);
        }
        if (TestLog)
            _log("notifs: theme " + (dark ? "dark" : "light") + ": head ink " + Hex(_h.Foreground) + ", body ink " + Hex(_firstBody?.Foreground));
    }

    static string Hex(Brush? b) => b is SolidColorBrush s ? $"#{s.Color.A:X2}{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : b?.GetType().Name ?? "(none)";

    /// The first card's body text as painted now (null: no card has a body), for the --test theme line.
    TextBlock? _firstBody;

    public void Opened()
    {
        Open = true;
        _wasUnread = new HashSet<long>(Toasts().OfType<JsonObject>().Where(t => t["unread"] is JsonValue v && v.TryGetValue<bool>(out var u) && u)
            .Select(NotificationCentre.Id).Where(i => i != null).Select(i => i!.Value));
        SeeAll();
        if (_data == null && _link != null) _ = Get();
        Paint(); Fit();
        _ticker ??= new DispatcherTimerLite(30000, () => { if (Open) Paint(); });
        _ticker.Start();
        _log($"notifs: the panel opened ({Toasts().Count} notifications, {_wasUnread.Count} new)");
    }

    public void Closed(string why)
    {
        Open = false;
        _ticker?.Stop();
        _log($"notifs: the panel closed ({why})");
    }

    async Task Get()
    {
        var r = await _link!.CallAsync("notifs.get");
        if (r.Ok) Update(r.Object());
        else { _note = NotificationWords.GetNote(r.Error); if (Open) { Paint(); Fit(); } }
    }

    async void SeeAll()
    {
        var ids = Toasts().OfType<JsonObject>().Where(t => t["unread"] is JsonValue v && v.TryGetValue<bool>(out var u) && u)
            .Select(NotificationCentre.Id).Where(i => i != null).Select(i => (JsonNode)JsonValue.Create(i!.Value)).ToArray();
        if (ids.Length == 0 || _link == null) return;
        var r = await _link.CallAsync("notifs.seen", new JsonObject { ["ids"] = new JsonArray(ids) });
        string why = NotificationWords.SeenNote(r.Ok ? null : r.Error ?? "no reason was given", r.Object());
        if (why.Length > 0) { _note = why; if (Open) { Paint(); Fit(); } }
    }

    /// notifications.js act(): busy while it runs; a refusal or a partial failure becomes the note.
    async Task<JsonObject?> Act(string key, string command, JsonObject args, string what)
    {
        if (_link == null) { _note = what + " failed: the bar is not connected to Mantle yet"; Paint(); return null; }
        _busy[key] = true; _note = "";
        Paint();
        var r = await _link.CallAsync(command, args);
        _busy.Remove(key);
        var o = r.Object();
        string said = NotificationWords.ActNote(what, command, r.Ok ? null : r.Error ?? "no reason was given", o);
        if (said.Length > 0) _note = said;
        if (Open) { Paint(); Fit(); }
        return o;
    }

    /// What a click on a card does, for the clicks of the window's first moments (EarlyClicks): the same as its Tapped.
    public Action? Pressable(DependencyObject e)
    {
        const string Id = "notifs.card.";
        if (e is not Grid g || AutomationProperties.GetAutomationId(g) is not { } a || !a.StartsWith(Id, StringComparison.Ordinal)) return null;
        var t = Toasts().OfType<JsonObject>().FirstOrDefault(x => Id + (NotificationCentre.Id(x) ?? 0) == a);
        return t == null || NotificationCentre.Str(t["opens"]) == "none" ? null : () => OpenToast(t);
    }

    async void OpenToast(JsonObject t)
    {
        if (NotificationCentre.Str(t["opens"]) == "none") return;
        var id = NotificationCentre.Id(t);
        var r = await Act("id:" + id, "notifs.open", new JsonObject { ["id"] = id }, "Could not open " + (NotificationCentre.Str(t["app"]) ?? "it"));
        if (r != null && !NotificationCentre.IsFalse(r["ok"])) _room.Close("a notification was opened");
    }

    // ------------------------------------------------------------------ paint

    Brush T(string key) => B(_dark, key, _log);

    double Fs => Lv || _dark ? 13 : 12.5;

    void Paint()
    {
        var ts = Toasts().OfType<JsonObject>().ToList();
        bool bad = _data != null && NotificationCentre.IsFalse(_data["ok"]);
        if (Lv) {   // .nf-head: 14 semibold, the count after it in text-2 medium
            _h.Inlines.Clear();
            _h.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "Notifications" });
            if (ts.Count > 0) _h.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + ts.Count, FontWeight = FontWeights.Medium, Foreground = T("LgInk2") });
            _h.FontSize = PopupLevitate.TitleSize;
            _h.Foreground = T("LgInk");
        } else {
            _h.Text = (ts.Count > 0 ? "Notifications · " + ts.Count : "Notifications").ToUpperInvariant();
            _h.FontSize = _dark ? 11 : 12.5;
            _h.Foreground = T("LgInk3");
        }
        AutomationProperties.SetName(_h, ts.Count > 0 ? "Notifications · " + ts.Count : "Notifications");
        _clear.Visibility = ts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _clear.IsEnabled = !_busy.ContainsKey("all");
        _clear.Foreground = _busy.ContainsKey("all") ? (Lv || _dark ? Alpha(T("LgInk2"), 0.4) : T("LgInk3")) : T("LgInk2");
        _clear.FontSize = _win.FontSize = Lv ? 12 : Fs; _win.Foreground = T("LgInk2");
        // a repaint rebuilds the cards: the focused card keeps the focus (and how it got it); one that went away, or a
        // button inside the list, hands it to the stop so the keys still reach the centre
        var fe = HasKeys && Root.XamlRoot != null ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as Control : null;
        string? keep = fe?.Tag as string; var keepHow = fe?.FocusState ?? FocusState.Unfocused;
        bool inList = false;
        for (DependencyObject? d = fe; d != null && !inList; d = VisualTreeHelper.GetParent(d)) inList = d == _list;
        _list.Children.Clear(); _cards.Clear(); _firstBody = null;

        if (_data == null) _list.Children.Add(Empty(null, "Reading your notifications…", null, false));
        else if (bad && ts.Count == 0) _list.Children.Add(Empty(null, "Notifications unavailable", NotificationCentre.Str(_data["reason"]) ?? "the list could not be read and no reason was given", true));
        else if (ts.Count == 0) _list.Children.Add(Empty(Bell, "No notifications", "What apps tell you lands here, newest first.", false));
        else {
            int gi = 0;
            foreach (var g in NotificationWords.Groups(ts)) _list.Children.Add(Group(g, gi++));
        }
        if (inList) {
            if (keep != null && _cards.TryGetValue(keep, out var back)) back.Focus(keepHow == FocusState.Unfocused ? FocusState.Programmatic : keepHow);
            else _sink.Focus(FocusState.Programmatic);
        }

        string say = NotificationWords.Note(_note, _data);
        _noteEl.Text = say; _noteEl.FontSize = Fs; _noteEl.Foreground = T("LgWarn");
        _noteEl.LineHeight = Math.Round(Fs * 1.45); _noteEl.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        AutomationProperties.SetName(_noteEl, say);   // the words themselves: a screen reader reads why, not "Note"
        _noteBox.BorderBrush = T("LgEdgeOut");
        _noteBox.Visibility = say.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        string? detail = NotificationWords.DetailLine(_data);
        _detail.Text = detail ?? "";
        AutomationProperties.SetName(_detail, _detail.Text);
        Line(_detail, 11, 1.35); _detail.Foreground = T("LgInk3");
        _detail.Visibility = detail != null ? Visibility.Visible : Visibility.Collapsed;
        _scroll.MaxHeight = NotificationWords.ListMax(say, detail);
        _foot.BorderBrush = T(_dark ? "LgDivider" : "LgEdgeOut");
    }

    /// .ntf-empty: an icon tile (ui/shared/empty-state.css .es-tile), the big line and the sub line, centred.
    FrameworkElement Empty(string[]? glyph, string big, string? sub, bool warn)
    {
        var s = new StackPanel { Padding = Lv ? new Thickness(16, 32, 16, 32) : new Thickness(8, 18, 8, 16), HorizontalAlignment = HorizontalAlignment.Stretch };
        Uia(s, "notifs.empty", big);
        if (glyph != null) {
            var tile = new Border {
                Width = 40, Height = 40, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(Lv ? 0 : 1), BorderBrush = T("LgEdgeOut"),
                Background = T("LgCard"), Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Center,
                Child = new Viewbox { Width = Lv ? 20 : 18, Height = Lv ? 20 : 18, Child = Glyph(glyph, 16, 1.3, "LgInk2") },
            };
            s.Children.Add(tile);
        }
        var b = new TextBlock { Text = big, FontFamily = Font, FontSize = Lv ? 14 : _dark ? 16 : 13.5, FontWeight = Lv ? FontWeights.SemiBold : FontWeights.Normal, Foreground = T(warn ? "LgWarn" : "LgInk"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        s.Children.Add(b);
        if (sub != null) {
            var t = new TextBlock { Text = sub, FontFamily = Font, Foreground = T("LgInk3"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Line(t, Lv ? 12 : Fs, 1.45);
            s.Children.Add(t);
        }
        return s;
    }

    FrameworkElement Group(NotificationWords.Group g, int index)
    {
        string key = "app:" + g.Aumid;
        var box = new StackPanel { Spacing = Lv ? 4 : 3, Opacity = _busy.ContainsKey(key) ? 0.5 : 1 };
        string name = g.App ?? g.Aumid ?? "Unknown app";
        Uia(box, "notifs.group." + index, name);
        AutomationProperties.SetHelpText(box, g.Aumid ?? "");
        // .ntf-ghead: 26 tall (28 dark), padding 0 0 1 4, gap 7: icon, name, count, dismiss-all
        var head = Lv ? new Grid { MinHeight = 28, Padding = new Thickness(8, 0, 4, 0), ColumnSpacing = 8 }   // the x over the cards' x
            : new Grid { MinHeight = _dark ? 28 : 26, Padding = new Thickness(4, 0, 0, 1), ColumnSpacing = 7 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Icon(g.First, 16, 4, _dark ? 11 : 10));
        var n = Text(name, 12, T("LgInk2"), semibold: true);
        n.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(n, 1); head.Children.Add(n);
        if (g.Items.Count > 1) {
            var c = Text(g.Items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), 11, T("LgInk3"));
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(c, 2); head.Children.Add(c);
        }
        var x = XButton("notifs.group." + index + ".x", "Dismiss all from " + (g.App ?? "this app"), () =>
            _ = Act(key, "notifs.clear", new JsonObject { ["aumid"] = g.Aumid }, "Could not dismiss " + (g.App ?? "that app") + "'s notifications"));
        Grid.SetColumn(x, 3); head.Children.Add(x);
        box.Children.Add(head);
        foreach (var t in g.Items) box.Children.Add(Card(t));
        return box;
    }

    /// The group's 16 px icon (.ntf-gicon) or its letter tile (.ntf-letter: radius 4, tile ground, ink-2, 600).
    FrameworkElement Icon(JsonObject t, double size, double radius, double letterFs)
    {
        var host = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var letter = new Border {
            CornerRadius = new CornerRadius(radius), Background = T("LgTile"),
            Child = new TextBlock { Text = NotificationWords.Letter(NotificationCentre.Str(t["app"])), FontFamily = Font, FontSize = letterFs, FontWeight = FontWeights.SemiBold, Foreground = T("LgInk2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        string? icon = NotificationCentre.Str(t["icon"]);
        if (icon == null) { host.Children.Add(letter); return host; }
        var img = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        host.Children.Add(img);
        _ = Fill(img, icon, () => { host.Children.Clear(); host.Children.Add(letter); });
        return host;
    }

    async Task Fill(Image img, string url, Action? fallback = null)
    {
        var src = await Pic(url, _log);
        if (src != null) img.Source = src; else fallback?.Invoke();
    }

    FrameworkElement Card(JsonObject t)
    {
        long id = NotificationCentre.Id(t) ?? 0;
        bool dead = NotificationCentre.Str(t["opens"]) == "none", busy = _busy.ContainsKey("id:" + id), unread = _wasUnread.Contains(id);
        Brush rest = T(_dark || Lv ? "LgCard" : "LgSunk"), over = T(Lv ? "LvBarFillOn" : _dark ? "LgPress" : "LgHover");   // .nf-card: fill-1, fill-2
        var pad = Lv ? new Thickness(12, 12, 4, 12) : new Thickness(9, 8, 4, 8);
        double radius = Lv ? LevitateTokens.RadiusCtlL : 6;
        var card = new Grid { Padding = pad, CornerRadius = new CornerRadius(radius), Background = rest, Opacity = busy ? 0.5 : 1, IsHitTestVisible = !busy };
        string tip = NotificationWords.CardTip(t);
        Uia(card, "notifs.card." + id, NotificationWords.Title(t));
        AutomationProperties.SetHelpText(card, tip);
        AutomationProperties.SetItemStatus(card, (unread ? "unread" : "seen") + (dead ? " dead" : ""));
        ToolTipService.SetToolTip(card, tip);
        if (!dead) {
            card.PointerEntered += (_, _) => card.Background = over;
            card.PointerExited += (_, _) => card.Background = rest;
            if (Lv) {
                Brush press = T("LvBarFillPressed");
                card.PointerPressed += (_, _) => card.Background = press;
                card.PointerReleased += (_, _) => card.Background = over;
            }
            card.Tapped += (_, e) => { e.Handled = true; OpenToast(t); };
        }
        var col = new StackPanel();
        var row = new Grid();   // gap 9 after the logo only: an empty column takes no gap (flex)
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (NotificationCentre.Str(t["logo"]) is { } logo) {
            bool circle = t["logoCircle"] is JsonValue cv && cv.TryGetValue<bool>(out var cb) && cb;
            var img = new Image { Width = 32, Height = 32, Stretch = Stretch.UniformToFill };
            var frame = new Border { Width = 32, Height = 32, Margin = new Thickness(0, 1, Lv ? 12 : 9, 0), CornerRadius = new CornerRadius(circle ? 16 : 6), Child = img, VerticalAlignment = VerticalAlignment.Top };
            _ = Fill(img, logo, () => frame.Visibility = Visibility.Collapsed);
            row.Children.Add(frame);
        }
        var text = new StackPanel();
        var title = new TextBlock { Text = NotificationWords.Title(t), FontFamily = Font, FontWeight = FontWeights.SemiBold, Foreground = T("LgInk"), TextWrapping = TextWrapping.Wrap };
        Line(title, Fs, 1.35);
        text.Children.Add(title);
        if (NotificationCentre.Str(t["body"]) is { Length: > 0 } body) {
            var b = new TextBlock { Text = body, FontFamily = Font, Foreground = T("LgInk2"), TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, Lv ? 4 : 1, 0, 0) };
            Line(b, Fs, 1.4);
            text.Children.Add(b);
            _firstBody ??= b;
        }
        string meta = NotificationWords.Meta(t, DateTimeOffset.Now);
        if (meta.Length > 0) {
            var m = new TextBlock { Text = meta, FontFamily = Font, FontSize = 11, Foreground = T("LgInk3"), Margin = new Thickness(0, Lv ? 4 : 3, 0, 0) };
            AutomationProperties.SetAutomationId(m, "notifs.card." + id + ".meta");
            text.Children.Add(m);
        }
        Grid.SetColumn(text, 1); row.Children.Add(text);
        var x = XButton("notifs.card." + id + ".x", "Dismiss", () => _ = Act("id:" + id, "notifs.remove", new JsonObject { ["ids"] = new JsonArray((JsonNode)JsonValue.Create(id)) }, "Could not dismiss it"));
        x.VerticalAlignment = VerticalAlignment.Top;
        x.Margin = Lv ? new Thickness(8, -4, 0, 0) : new Thickness(9, -2, 0, 0);
        Grid.SetColumn(x, 2); row.Children.Add(x);
        col.Children.Add(row);
        if ((NotificationCentre.Str(t["hero"]) ?? NotificationCentre.Str(t["image"])) is { } pic) {
            var img = new Image { Stretch = Stretch.UniformToFill, Height = 132 };   // object-fit: cover, centred
            Uia(img, "notifs.card." + id + ".pic", "Picture");
            var frame = new Border { CornerRadius = new CornerRadius(6), Margin = Lv ? new Thickness(0, 8, 8, 0) : new Thickness(0, 7, 0, 0), Child = img, MaxHeight = 132 };
            _ = Fill(img, pic, () => frame.Visibility = Visibility.Collapsed);
            col.Children.Add(frame);
        }
        card.Children.Add(col);
        if (unread) {
            // .ntf-card.unread::before: a 4 px accent dot at left 3, top 14 (.nf-card's: left 4, top 19)
            card.Children.Add(new Ellipse { Width = 4, Height = 4, Fill = T("LgAcc"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = Lv ? new Thickness(4 - pad.Left, 19 - pad.Top, 0, 0) : new Thickness(3 - 9, 14 - 8, 0, 0), IsHitTestVisible = false });
        }
        if (!NotificationWords.TakesKeys(t)) return card;
        // BAR-844 (.ntf-card tabIndex 0, Enter opens, :focus-visible): a stop around the card; the ring only for the keyboard
        var stop = new ContentControl { Content = card, IsTabStop = true, UseSystemFocusVisuals = false, Tag = "card:" + id,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        _cards["card:" + id] = stop;
        // over the whole card (its padding undone, as the unread dot is), drawn only while the keyboard is on it: no shift
        var ring = new Border { CornerRadius = new CornerRadius(radius), Margin = new Thickness(-pad.Left, -pad.Top, -pad.Right, -pad.Bottom), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            BorderThickness = new Thickness(_dark ? 1.5 : 1), BorderBrush = T("LgAcc") };   // dark's accent is --lg-focus's pale 159,180,204
        card.Children.Add(ring);
        // .nf-card:focus-visible: fill-2 and a 3x18 accent tick at left 4, top 12, with the ring
        var tick = Lv ? new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5), Background = T("LgAcc"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4 - pad.Left, 0, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed } : null;
        if (tick != null) card.Children.Add(tick);
        stop.GotFocus += (_, _) => {
            bool kb = stop.FocusState == FocusState.Keyboard;
            ring.Visibility = kb ? Visibility.Visible : Visibility.Collapsed;
            if (tick != null && kb) { tick.Visibility = Visibility.Visible; card.Background = over; }
            if (kb && TestLog) _log($"notifs: key focus: card {id}");
        };
        stop.LostFocus += (_, _) => {
            ring.Visibility = Visibility.Collapsed;
            if (tick is { Visibility: Visibility.Visible }) { tick.Visibility = Visibility.Collapsed; card.Background = rest; }
        };
        stop.KeyDown += (_, e) => {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            if (TestLog) _log($"notifs: key Enter: opens notification {id}");
            OpenToast(t);
        };
        return stop;
    }

    readonly Dictionary<string, ContentControl> _cards = new();

    /// .pop .x: "×" in ink-3, the warn-soft ground and warn ink on hover; the click never reaches the card.
    /// The islands look's x (look.css .btn at 24, notifs.css): text-2, fill-1 and the text ink on hover, radius 6.
    Button XButton(string id, string tip, Action click)
    {
        if (Lv) {
            var v = new Button { Style = Flat("LvBarFillHover", "LvBarFillPressed"), Width = 24, Height = 24, CornerRadius = new CornerRadius(LevitateTokens.RadiusCtlM), Foreground = T("LgInk2"), FontFamily = Font, FontSize = 14, Content = "×" };
            return Wire(v);
        }
        var x = new Button { Style = Flat("LgWarnSoft", "LgWarnSoft"), Width = 22, Height = 22, Content = new TextBlock { Text = "×", FontFamily = Font, FontSize = Fs, Foreground = T("LgInk3"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        return Wire(x);

        Button Wire(Button b)
        {
            Uia(b, id, tip);
            ToolTipService.SetToolTip(b, tip);
            b.Click += (_, _) => click();
            b.Tapped += (_, e) => e.Handled = true;
            return b;
        }
    }

    /// .qslink: padding 5 7, ink-2, the panel's size; hover the --lg-hover ground.
    Button Link(string id, string text, string tip)
    {
        var b = Lv   // look.css .link: 28 tall, padding 12, radius 8, medium
            ? new Button { Style = Flat("LvBarFillHover", "LvBarFillPressed"), Height = 28, Padding = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(LevitateTokens.RadiusCtlL), VerticalAlignment = VerticalAlignment.Center, FontFamily = Font, FontWeight = FontWeights.Medium, Content = text }
            : new Button { Style = Flat(), Padding = new Thickness(7, 5, 7, 5), FontFamily = Font, Content = text };
        Uia(b, id, text);
        AutomationProperties.SetHelpText(b, tip);
        ToolTipService.SetToolTip(b, tip);
        return b;
    }

    /// The height the panel needs now (DIP); Electron's cap is 480 (POPOVER_MAX), the list scrolls instead.
    double Need()
    {
        Root.Measure(new Windows.Foundation.Size(Inner, double.PositiveInfinity));
        double h = Math.Ceiling(Root.DesiredSize.Height) + (WidthDip - Inner);   // the border, where there is one
        return h < 60 ? 200 : Math.Min(h, 480);
    }

    /// The panel changes height as toasts come and go: the pop-up is asked for the room again.
    void Fit()
    {
        if (!Open) return;
        double h = Need();
        if (!_room.Resize(h)) _log($"notifs: the panel could not be resized to {h} DIP, so it may be clipped");
    }
}

/// A DispatcherQueue timer that is never left running (the panel's age ticker).
internal sealed class DispatcherTimerLite
{
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _t;
    public DispatcherTimerLite(int ms, Action tick)
    {
        _t = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _t.Interval = TimeSpan.FromMilliseconds(ms);
        _t.IsRepeating = true;
        _t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; tick(); };
    }
    public void Start() => _t.Start();
    public void Stop() => _t.Stop();
}
