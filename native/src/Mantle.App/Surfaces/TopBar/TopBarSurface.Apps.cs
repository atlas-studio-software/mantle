using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Bar.Notifications;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using VirtualKey = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.TopBar;

// App power's rows in the CPU, RAM and GPU dropdowns (TOP-111..135): ui/topbar/apppower.js. What a row says, which panel
// is open, where the keyboard is and what a press asks for are Mantle.Core's TopBarApps; this half draws that once and
// then writes only what changed, so the 1 s sample never takes a panel, its scroll or the focus away. Closed: nothing
// here exists but the model.
internal sealed partial class TopBarSurface
{
    sealed class AppItem
    {
        public Border Face = null!, Fold = null!; public AppCtl Row = null!; public TextBlock Name = null!, Reading = null!; public Run Value = null!;
        public StackPanel Marks = null!, Lines = null!; public Viewbox Chev = null!; public Viewbox? Lock;
        public string MarksSig = "", Sum = "", LinesSig = "", ReadingInk = "", Spoken = "", NameInk = "", Paint = ""; public int Index = -1;
        public StackPanel? Body; public string BodyShape = ""; public IReadOnlyList<AppPart> Parts = Array.Empty<AppPart>();
        public readonly List<Action<AppPart>> Patches = new(); public readonly Dictionary<AppStop, AppCtl> Ctls = new();
        public Storyboard? Anim; public bool Folding, Waiting;
    }
    sealed class AppsView
    {
        public AppGroup List = null!; public readonly StackPanel Rows = new(); public readonly Dictionary<string, AppItem> Items = new(StringComparer.Ordinal);
        public Dd? Dd; public int First; public readonly List<(FrameworkElement El, int Index)> After = new();
        public double Target;   // the dropdown's bottom once every fold and unfold is done
    }
    TopBarApps? _apps;
    AppsView? _appsView;
    TopBarMenu? _appsOwner;
    DispatcherQueueTimer? _roomT;

    double ApText => _dark ? 13 : 12.5;
    double ApSmall => _dark ? 12 : 11;
    double ApCtl => _dark ? 12 : 11.5;

    async Task<JsonObject?> AppsCall(string name, JsonObject args)
    {
        var r = await _ctx.CallAsync(name, args);
        return r.Ok && r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : null;
    }

    /// One sample into the model. A dropdown opened afresh starts with every panel folded (TOP-114).
    void AppsSample(TopBarMenu o)
    {
        _apps ??= new TopBarApps(() => Environment.TickCount64, AppsCall, () => PatchApps());
        if (_appsOwner != o) { _appsOwner = o; _apps.Start(o.Stat!); }
        _apps.Sample(_stats);
    }

    void AppsClosed()
    {
        _roomT?.Stop();
        if (_appsView is { } v)
        {
            if (FocusedCtl() != null) AppsKeysHome();   // walked on to another menu from a row
            foreach (var it in v.Items.Values) it.Anim?.Stop();
        }
        _appsView = null; _appsOwner = null;
    }

    /// The menu keys need the focus inside the bar: with the rows gone, the open stat or title has it.
    void AppsKeysHome()
    {
        if (_open == null) return;
        var b = _open.Stat is { } k && _cells.TryGetValue(k, out var cell) ? cell.B : _left.Children.Concat(_right.Children).Concat(_islands ? _tools.Children : Enumerable.Empty<UIElement>()).OfType<Button>().FirstOrDefault(IsOpen);
        b?.Focus(FocusState.Programmatic);
    }

    /// The rows after the app rows keep counting from the last app row, as if each app were a row of its own.
    int AppsExtra => _appsView is { } v ? Math.Max(0, v.Items.Count - 1) : 0;

    /// The app rows' element, in place of the plain top rows.
    FrameworkElement AppsList(int index)
    {
        if (_appsView is { } old) foreach (var it in old.Items.Values) it.Anim?.Stop();
        _roomT?.Stop();
        var v = new AppsView { First = index, List = new AppGroup(TopBarApps.ListName) { Background = ClearBrush() } };
        AutomationProperties.SetAutomationId(v.List, "topbar.apps");
        v.List.Children.Add(v.Rows);
        v.List.PointerEntered += (_, _) => _apps!.Enter();
        v.List.PointerExited += (_, _) => { _apps!.Leave(); PaintApps(); };
        _appsView = v;
        PatchApps();
        return v.List;
    }

    /// The dropdown is measured and placed (RenderStatMenu): it asks for a little more room than it needs, so a line that
    /// comes or goes does not resize the window (TOP-115).
    void AppsPlaced(Dd dd)
    {
        if (_appsView is not { } v) return;
        v.Dd = dd; v.Target = dd.Bottom;
        dd.Grow = AppsGrow(dd.Bottom);
    }
    double AppsGrow(double bottom) => Math.Max(bottom, Math.Min(bottom + TopBarApps.RoomDip, _workBottom - TopBarMenu.DdGap));

    // ------------------------------------------------------------------ drawing: only what changed
    /// Returns how many things were written.
    int PatchApps()
    {
        if (_appsView is not { } v || _apps is not { } m) return 0;
        int n = 0; bool size = false;
        var had = FocusedCtl();
        var order = m.Order;
        foreach (var id in v.Items.Keys.Where(k => !order.Contains(k)).ToList())
        {
            v.Items[id].Anim?.Stop();
            v.Rows.Children.Remove(v.Items[id].Face); v.Items.Remove(id);
            size = true; n++;
        }
        for (int i = 0; i < order.Count; i++)
        {
            if (m.Row(order[i]) is not { } row) continue;
            if (!v.Items.TryGetValue(order[i], out var it))
            {
                it = MakeApp(order[i]); v.Items[order[i]] = it;
                v.Rows.Children.Insert(Math.Min(i, v.Rows.Children.Count), it.Face);
                size = true; n++;
            }
            int at = v.Rows.Children.IndexOf(it.Face);
            if (at != i && i < v.Rows.Children.Count) { v.Rows.Children.Move((uint)at, (uint)i); n++; }
            if (it.Index != i) { it.Index = i; AutomationProperties.SetAutomationId(it.Row, $"topbar.menu.0.{v.First + i}"); }
            n += PatchApp(it, row, ref size);
            n += PatchPanel(it, row, ref size);
        }
        foreach (var (el, index) in v.After)
        {
            string id = $"topbar.menu.0.{index + AppsExtra}";
            if (AutomationProperties.GetAutomationId(el) != id) AutomationProperties.SetAutomationId(el, id);
        }
        PaintApps();
        if (size && v.Dd != null) AppsLayout();
        if (had != null && (FocusedCtl() != had || had.Visibility != Visibility.Visible)) AppsFocus(keep: true);   // what had the keyboard is gone
        return n;
    }

    TextBlock ApLine(string text, string ink, double size, bool semi = false, bool wrap = true) => new()
    {
        Text = text, FontFamily = TextFont, FontSize = size, Foreground = Br(ink), FontWeight = semi ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };

    static Viewbox WarnGlyph(Thickness margin) => new()
    {
        Width = 12, Height = 12, Margin = margin, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        Child = BarLook.Glyph(new[] { "M8 2.4 14 13H2z", "M8 6.4v3.1", "M8 11.3h.01" }, 16, 1.3, "LgWarn"),
    };

    AppCtl Ctl(AppRole role, string id, string name, Action<bool> press)
    {
        var c = new AppCtl(role, id, press) { Background = ClearBrush(), FocusVisualPrimaryBrush = Br("LgAcc"), FocusVisualPrimaryThickness = new Thickness(2), FocusVisualSecondaryThickness = new Thickness(0) };
        AutomationProperties.SetName(c, name);
        return c;
    }

    /// One app's row, its lines and the place its panel opens in.
    AppItem MakeApp(string id)
    {
        var it = new AppItem();
        void Toggle(bool keys) { _apps!.Toggle(id, keys); PatchApps(); if (keys) AppsFocus(); }
        var row = Ctl(AppRole.Row, "", "", Toggle);
        it.Row = row;
        row.MinHeight = _dark ? 26 : 22; row.ColumnSpacing = 10;
        row.Padding = _dark ? new Thickness(10, 2, 8, 2) : new Thickness(8, 1, 6, 1);
        row.CornerRadius = new CornerRadius(_dark ? Dbl("LgRCtl", 6) : 6);
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(12) }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        // the name gives way to its marks: a left-aligned grid is only as wide as both, and the star is what is cut
        var head = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        it.Name = ApLine("", "LgInk", ApText, wrap: false);
        it.Marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(it.Marks, 1);
        head.Children.Add(it.Name); head.Children.Add(it.Marks);
        it.Reading = ApLine("", "LgInk2", ApText, wrap: false); it.Reading.TextAlignment = TextAlignment.Right;
        it.Value = Tabular(""); it.Reading.Inlines.Clear(); it.Reading.Inlines.Add(it.Value);
        Grid.SetColumn(it.Reading, 1);
        it.Chev = Glyph("M6 3.75L10.25 8 6 12.25", 11, Br("LgInk3"));
        it.Chev.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5); it.Chev.RenderTransform = new RotateTransform(); it.Chev.Opacity = 0;
        it.Chev.VerticalAlignment = VerticalAlignment.Center; it.Chev.IsHitTestVisible = false;
        Grid.SetColumn(it.Chev, 2);
        row.Children.Add(head); row.Children.Add(it.Reading); row.Children.Add(it.Chev);
        DragPick(row, () => Toggle(false));   // press on a cell, release on a row

        it.Lines = new StackPanel { Visibility = Visibility.Collapsed };
        it.Fold = new Border { Visibility = Visibility.Collapsed };
        var clip = new RectangleGeometry();
        it.Fold.Clip = clip;
        it.Fold.SizeChanged += (_, e) => clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        it.Face = new Border { CornerRadius = row.CornerRadius, Background = ClearBrush(), Child = new StackPanel { Children = { row, it.Lines, it.Fold } } };
        it.Face.PointerEntered += (_, _) => { if (_apps!.Hot == id && !_apps.Keyboard) return; _apps.Hover(id); PaintApps(); };
        return it;
    }

    /// The row and the lines under it (TOP-112, TOP-113, TOP-131, TOP-132).
    int PatchApp(AppItem it, AppRow r, ref bool size)
    {
        int n = 0;
        if (it.Name.Text != r.Name) { it.Name.Text = r.Name; n++; }
        string ink = r.Ctl ? "LgInk" : "LgInk2";
        if (it.NameInk != ink) { it.NameInk = ink; it.Name.Foreground = Br(ink); }
        if (it.Value.Text != r.Value) { it.Value.Text = r.Value; n++; }
        ink = r.Stale ? "LgInk3" : "LgInk2";
        if (it.ReadingInk != ink) { it.ReadingInk = ink; it.Reading.Foreground = Br(ink); }
        string spoken = r.Ctl ? r.Spoken + " " + r.Value : r.Spoken;
        if (it.Spoken != spoken)
        {
            it.Spoken = spoken; AutomationProperties.SetName(it.Row, spoken);
            if (ToolTipService.GetToolTip(it.Name) as string != r.Spoken) ToolTipService.SetToolTip(it.Name, r.Spoken);
        }
        it.Row.Expanded = r.Ctl ? _apps!.Open == r.Id : null;
        if (!r.Ctl && it.Lock == null)   // TOP-132: a lock where the chevron would be
        {
            it.Lock = Glyph("M5 7.25H11A1.5 1.5 0 0 1 12.5 8.75V12A1.5 1.5 0 0 1 11 13.5H5A1.5 1.5 0 0 1 3.5 12V8.75A1.5 1.5 0 0 1 5 7.25Z M5.5 7.25V5.5A2.5 2.5 0 0 1 10.5 5.5V7.25", 11, Br("LgInk3"));
            it.Lock.Opacity = .75; it.Lock.VerticalAlignment = VerticalAlignment.Center; it.Lock.IsHitTestVisible = false;
            Grid.SetColumn(it.Lock, 2); it.Row.Children.Add(it.Lock);
        }
        if (it.Lock != null) { var vis = r.Ctl ? Visibility.Collapsed : Visibility.Visible; if (it.Lock.Visibility != vis) it.Lock.Visibility = vis; }

        var marks = TopBarApps.Marks(_apps!.Kind!, r.Set);
        string sig = string.Join("|", marks.Select(k => $"{k.Text}/{k.Cap}/{k.Leaf}"));
        if (it.MarksSig != sig)
        {
            it.MarksSig = sig; it.Marks.Children.Clear();
            foreach (var k in marks) it.Marks.Children.Add(MarkView(k));
            n++;
        }
        string sum = marks.Count > 0 ? TopBarApps.Summary(r.Set) : "";
        if (it.Sum != sum) { it.Sum = sum; ToolTipService.SetToolTip(it.Marks, sum.Length > 0 ? sum : null); AutomationProperties.SetItemStatus(it.Row, sum); }

        var lines = r.Lines;
        sig = string.Join("|", lines.Select(l => $"{l.Bad}/{l.Status}/{l.Text}"));
        if (it.LinesSig != sig)
        {
            it.LinesSig = sig; it.Lines.Children.Clear();
            foreach (var l in lines) it.Lines.Children.Add(LineView(l));
            it.Lines.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            size = true; n++;
        }
        return n;
    }

    Viewbox LeafGlyph()
    {
        var leaf = Glyph("M13.25 2.75C7.5 2.75 3.25 5.1 3.25 9.6C3.25 11.75 4.75 13.25 6.85 13.25C11.45 13.25 13.25 8.65 13.25 2.75Z M2.75 13.75C4.35 10.55 6.75 8.15 10 6.5", 12, Br("LgOk"), 1.4);
        leaf.VerticalAlignment = VerticalAlignment.Center;
        return leaf;
    }
    StackPanel WithLeaf(TextBlock label) => new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { LeafGlyph(), label } };

    FrameworkElement MarkView(AppMark k)
    {
        if (k.Leaf) { var leaf = LeafGlyph(); AutomationProperties.SetName(leaf, k.Text); return leaf; }
        var t = ApLine(k.Text, k.Cap ? "LgAcc" : "LgInk2", 10, semi: true, wrap: false);
        return new Border { Child = t, Height = 15, Padding = new Thickness(5, 0, 5, 0), CornerRadius = new CornerRadius(4), Background = Br(k.Cap ? "LgAccSoft" : "LgTile"), VerticalAlignment = VerticalAlignment.Center };
    }

    FrameworkElement LineView(AppLine l)
    {
        double left = _dark ? 10 : 8;
        var t = ApLine(l.Text, l.Bad ? "LgWarn" : "LgInk3", ApSmall);
        AutomationProperties.SetName(t, l.Text);
        t.Margin = new Thickness(l.Bad ? left + 18 : left, 0, 8, _dark ? 4 : 3);
        if (l.Bad || l.Status) Announce(t, l.Bad);
        if (!l.Bad) return t;
        return new Grid { Children = { WarnGlyph(new Thickness(left, _dark ? 2 : 1, 0, 0)), t } };
    }

    /// Read out when it appears: a failure at once, a result when the reader is free.
    static void Announce(TextBlock t, bool bad)
    {
        AutomationProperties.SetLiveSetting(t, bad ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        t.Loaded += (_, _) => FrameworkElementAutomationPeer.CreatePeerForElement(t)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// Which row is lit and which chevron shows: brushes only, on a hover or a key.
    void PaintApps()
    {
        if (_appsView is not { } v || _apps is not { } m) return;
        foreach (var (id, it) in v.Items)
        {
            bool open = m.Open == id, hot = m.Hot == id, ctl = it.Row.Expanded != null;
            string sig = $"{open}{hot}{ctl}";
            if (it.Paint == sig) continue;
            it.Paint = sig;
            it.Face.Background = open ? Br("LgHover") : ClearBrush();
            it.Row.Background = hot && !open ? Br("LgHover") : ClearBrush();
            it.Chev.Opacity = ctl && (open || hot) ? 1 : 0;
            ((RotateTransform)it.Chev.RenderTransform).Angle = open ? 90 : 0;
        }
    }

    // ------------------------------------------------------------------ a row's panel
    int PatchPanel(AppItem it, AppRow r, ref bool size)
    {
        if (_apps!.Open != r.Id)
        {
            if (it.Body != null && !it.Folding) { FoldApp(it); size = true; return 1; }
            return 0;
        }
        var parts = _apps.Panel(r);
        string shape = TopBarApps.Shape(parts);
        if (it.Body != null && !it.Folding && it.BodyShape == shape)
        {
            int n = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] == it.Parts[i]) continue;
                if (parts[i].Hidden != it.Parts[i].Hidden || parts[i].Help != it.Parts[i].Help || parts[i].Text != it.Parts[i].Text) size = true;
                it.Patches[i](parts[i]); n++;
            }
            it.Parts = parts;
            return n;
        }
        bool isNew = it.Body == null || it.Folding;
        double from = it.Body == null ? 0 : it.Fold.ActualHeight;
        BuildPanel(it, r.Id, parts, shape);
        size = true;
        if (isNew && _appsView!.Dd != null)
        {
            it.Anim?.Stop(); it.Anim = null; it.Folding = false;
            it.Fold.Height = from; it.Waiting = true;   // AppsLayout unfolds it once the window has the room
            _ctx.Log.Line($"app row opened: {_apps.Kind} row {it.Index} ({parts.Count} parts)");
        }
        return 1;
    }

    void BuildPanel(AppItem it, string id, IReadOnlyList<AppPart> parts, string shape)
    {
        it.Patches.Clear(); it.Ctls.Clear();
        var body = new StackPanel { Padding = _dark ? new Thickness(10, 2, 10, 8) : new Thickness(8, 2, 8, 7) };
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Kind == AppPartKind.Remember) { body.Children.Add(FootView(it, id, parts[i], i + 1 < parts.Count && parts[i + 1].Kind == AppPartKind.Reset ? parts[i + 1] : null)); if (it.Patches.Count == i + 2) i++; }
            else body.Children.Add(PartView(it, id, parts[i]));
        }
        it.Body = body; it.BodyShape = shape; it.Parts = parts;
        it.Fold.Child = new StackPanel { Children = { body } };   // the outer panel measures the body at its own height whatever the fold's is
        it.Fold.Visibility = Visibility.Visible;
    }

    /// A control in a panel: where the keyboard is and the press go through the model.
    AppCtl PanelCtl(AppItem it, string id, AppRole role, AppStop at, string name)
    {
        AppCtl c = null!;
        c = Ctl(role, "topbar.app." + at.Field + (at.Value is { } val ? "." + val : ""), name, keys =>
        {
            _apps!.Landed(at);
            c.Focus(keys ? FocusState.Programmatic : FocusState.Pointer);
            _ = PressApp(id, at);
        });
        c.GotFocus += (_, _) => { if (_apps!.Open == id && _apps.At != at && FocusedCtl() == c) _apps.Landed(at); };
        c.VerticalAlignment = VerticalAlignment.Center;
        it.Ctls[at] = c;
        return c;
    }
    async Task PressApp(string id, AppStop at)
    {
        try { await _apps!.Press(id, at.Field, at.Value); }
        catch (Exception e) when (e is InvalidOperationException or JsonException) { _ctx.Log.Line($"app row press failed: {at.Field} ({e.GetType().Name})"); }
    }

    TextBlock HelpText(string text, Thickness margin)
    {
        var t = ApLine(text, "LgInk3", ApSmall);
        t.Margin = margin; AutomationProperties.SetName(t, text);
        return t;
    }

    FrameworkElement PartView(AppItem it, string id, AppPart p)
    {
        var box = new StackPanel();
        void Vis(FrameworkElement e, bool hidden) { var v = hidden ? Visibility.Collapsed : Visibility.Visible; if (e.Visibility != v) e.Visibility = v; }
        switch (p.Kind)
        {
            case AppPartKind.Switch:
            {
                var line = new Grid { MinHeight = 26, ColumnSpacing = 12 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var c = SwitchView(it, id, p);
                Grid.SetColumn(c, 1);
                line.Children.Add(p.Field == "eco" ? WithLeaf(ApLine(p.Text, "LgInk", ApText)) : ApLine(p.Text, "LgInk", ApText)); line.Children.Add(c);
                box.Children.Add(line);
                if (p.Help != null) { box.Children.Add(HelpText(p.Help, new Thickness(0, 0, 0, 4))); AutomationProperties.SetHelpText(c, p.Help); }
                it.Patches.Add(q => { c.On = q.On; c.Usable = !q.Off; });
                return box;
            }
            case AppPartKind.Chips:
            {
                var label = new TextBlock { FontFamily = TextFont, FontSize = ApSmall, Foreground = Br("LgInk2"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 7, 0, 4), TextWrapping = TextWrapping.Wrap };
                label.Inlines.Add(new Run { Text = p.Text });
                if (p.Aside != null) label.Inlines.Add(new Run { Text = " " + p.Aside, FontWeight = FontWeights.Normal, Foreground = Br("LgInk3") });
                box.Children.Add(label);
                if (p.Help != null)
                {
                    var w = ApLine(p.Help, p.Warn ? "LgWarn" : "LgInk3", ApSmall);
                    AutomationProperties.SetName(w, p.Help);
                    w.Margin = new Thickness(p.Warn ? 17 : 0, -1, 0, 5);
                    box.Children.Add(p.Warn ? new Grid { Children = { WarnGlyph(new Thickness(0, _dark ? 1 : 0, 0, 0)), w } } : w);
                }
                var group = new AppGroup(p.Text) { ColumnSpacing = 2, Padding = new Thickness(2), CornerRadius = new CornerRadius(Dbl("LgRCtl", 6)), Background = Br(_dark ? "LgField" : "LgSunk") };
                if (p.Help != null) AutomationProperties.SetHelpText(group, p.Help);
                AutomationProperties.SetAutomationId(group, "topbar.app." + p.Field);
                var chips = new List<(string Value, AppCtl C)>();
                foreach (var (value, text) in p.Options!)
                {
                    var (c, wide) = ChipView(it, id, new AppStop(p.Field, value), text, p.Picked == value);
                    c.Usable = !p.Off;
                    group.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, wide), GridUnitType.Star) });
                    Grid.SetColumn(c, chips.Count);
                    group.Children.Add(c); chips.Add((value, c));
                }
                box.Children.Add(group);
                it.Patches.Add(q => { foreach (var (value, c) in chips) { c.On = q.Picked == value; c.Usable = !q.Off; } });
                return box;
            }
            case AppPartKind.Button:
            {
                var line = new Grid { MinHeight = 26, ColumnSpacing = 10, Margin = new Thickness(0, 2, 0, 2) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var c = PanelCtl(it, id, AppRole.Button, new AppStop(p.Field), p.Text);
                var t = ApLine(p.Text, "LgInk", ApCtl, wrap: false);
                c.Height = _dark ? 26 : 24; c.Padding = new Thickness(10, 0, 10, 0); c.CornerRadius = new CornerRadius(Dbl("LgRCtl", 6)); c.Children.Add(t);
                c.Paint = () => { c.Background = Br(c.Over && c.Usable ? "LgPress" : _dark ? "LgCard" : "LgTile"); c.Opacity = c.Usable ? 1 : .5; };
                c.Usable = !p.Off; c.Paint();
                var res = ApLine(p.Help ?? "", "LgInk2", ApCtl);
                AutomationProperties.SetAutomationId(res, "topbar.app." + p.Field + ".result");
                AutomationProperties.SetLiveSetting(res, AutomationLiveSetting.Polite);
                Grid.SetColumn(res, 1);
                line.Children.Add(c); line.Children.Add(res);
                it.Patches.Add(q =>
                {
                    if (t.Text != q.Text) { t.Text = q.Text; AutomationProperties.SetName(c, q.Text); }
                    c.Usable = !q.Off;
                    if (res.Text == (q.Help ?? "")) return;
                    res.Text = q.Help ?? ""; AutomationProperties.SetName(res, res.Text);
                    if (res.Text.Length > 0) FrameworkElementAutomationPeer.CreatePeerForElement(res)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                });
                return line;
            }
            case AppPartKind.Label:
            {
                var l = ApLine(p.Text, "LgInk2", ApText); l.Margin = new Thickness(0, 4, 0, 1);
                box.Children.Add(l);
                if (p.Help != null) box.Children.Add(HelpText(p.Help, new Thickness(0, 0, 0, 4)));
                it.Patches.Add(q => { if (l.Text != q.Text) l.Text = q.Text; });
                return box;
            }
            default:   // a line of help
            {
                var t = HelpText(p.Text, new Thickness(0, 6, 0, 0));
                AutomationProperties.SetAutomationId(t, "topbar.app." + p.Field);
                Vis(t, p.Hidden);
                it.Patches.Add(q => { if (t.Text != q.Text) { t.Text = q.Text; AutomationProperties.SetName(t, q.Text); } Vis(t, q.Hidden); });
                return t;
            }
        }
    }

    /// 32 x 18, a 12 px knob that slides 14.
    AppCtl SwitchView(AppItem it, string id, AppPart p)
    {
        var c = PanelCtl(it, id, AppRole.Switch, new AppStop(p.Field), p.Text);
        c.Width = 32; c.Height = 18; c.CornerRadius = new CornerRadius(9); c.BorderThickness = new Thickness(1);
        var slide = new TranslateTransform { X = p.On ? 14 : 0 };
        var knob = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransform = slide, IsHitTestVisible = false };
        c.Children.Add(knob);
        c.On = p.On; c.Usable = !p.Off;
        bool shown = p.On;
        c.Paint = () =>
        {
            bool over = c.Over && c.Usable;
            c.Background = c.On ? Br("LgAcc") : over ? Br("LgHover") : _dark ? Br("LgPress") : ClearBrush();
            c.BorderBrush = Br(c.On ? "LgAcc" : _dark ? "LgEdgeStrong" : "LgInk3");
            knob.Background = Br(c.On ? "LgAccOn" : "LgInk2");
            c.Opacity = c.Usable ? 1 : .5;
            if (shown == c.On) return;
            shown = c.On;
            double to = shown ? 14 : 0;
            if (_reducedMotion) { slide.X = to; return; }
            var a = new DoubleAnimation { To = to, Duration = new Duration(TimeSpan.FromMilliseconds(120)), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(a, slide); Storyboard.SetTargetProperty(a, "X");
            var sb = new Storyboard(); sb.Children.Add(a); sb.Begin();
        };
        c.Paint();
        return c;
    }

    /// A chip and its width at its widest (picked): the group's columns share out by it, so no word is cut.
    (AppCtl, double) ChipView(AppItem it, string id, AppStop at, string text, bool on)
    {
        var c = PanelCtl(it, id, AppRole.Chip, at, text);
        c.Height = _dark ? 24 : 22; c.Padding = new Thickness(6, 0, 6, 0); c.BorderThickness = new Thickness(1); c.CornerRadius = new CornerRadius(_dark ? Dbl("LgRCtl", 6) : 4);
        var t = ApLine(text, "LgInk2", ApCtl, semi: true, wrap: false);   // measured at its widest; Paint sets the weight it has
        t.HorizontalAlignment = HorizontalAlignment.Center;
        c.Children.Add(t);
        c.On = on;
        c.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double wide = c.DesiredSize.Width;
        c.Paint = () =>
        {
            bool over = c.Over && c.Usable;
            c.Background = c.On ? Br(_dark ? "LgPress" : "LgFillStrong") : over ? Br("LgHover") : ClearBrush();
            c.BorderBrush = c.On ? Br("LgEdgeOut") : ClearBrush();
            t.Foreground = Br(c.On || over ? "LgInk" : "LgInk2");
            t.FontWeight = !c.On ? FontWeights.Normal : _dark ? FontWeights.Medium : FontWeights.SemiBold;
            c.Opacity = c.Usable ? 1 : .5;
        };
        c.Paint();
        return (c, wide);
    }

    /// "Remember for this app" on the left, "Back to normal" on the right, under a line (TOP-128, TOP-129).
    FrameworkElement FootView(AppItem it, string id, AppPart rem, AppPart? reset)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var c = PanelCtl(it, id, AppRole.Check, new AppStop(rem.Field), rem.Text);
        c.Height = 22; c.ColumnSpacing = 7; c.HorizontalAlignment = HorizontalAlignment.Left;
        c.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); c.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tick = Glyph("M3 8.5L6.5 12 13 4.5", 9, Br("LgAccOn"), 2.4);
        var sq = new Border { Width = 13, Height = 13, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = tick };
        var t = ApLine(rem.Text, "LgInk2", ApCtl, wrap: false);
        Grid.SetColumn(t, 1); c.Children.Add(sq); c.Children.Add(t);
        c.On = rem.On; c.Usable = !rem.Off;
        c.Paint = () =>
        {
            sq.Background = c.On ? Br("LgAcc") : ClearBrush(); sq.BorderBrush = Br(c.On ? "LgAcc" : "LgInk3"); tick.Opacity = c.On ? 1 : 0;
            t.Foreground = Br(c.Over && c.Usable ? "LgInk" : "LgInk2"); c.Opacity = c.Usable ? 1 : .5;
        };
        c.Paint();
        g.Children.Add(c);
        it.Patches.Add(q => { c.On = q.On; c.Usable = !q.Off; });
        if (reset is { } rp)
        {
            var l = PanelCtl(it, id, AppRole.Button, new AppStop(rp.Field), rp.Text);
            var lt = ApLine(rp.Text, "LgInk2", ApCtl, wrap: false);
            l.Height = 22; l.Padding = new Thickness(8, 0, 8, 0); l.CornerRadius = new CornerRadius(Dbl("LgRCtl", 6)); l.Children.Add(lt);
            l.Paint = () => { bool over = l.Over && l.Usable; l.Background = over ? Br("LgTile") : ClearBrush(); lt.Foreground = Br(over ? "LgInk" : "LgInk2"); l.Opacity = l.Usable ? 1 : .5; };
            l.Usable = !rp.Off; l.Visibility = rp.Hidden ? Visibility.Collapsed : Visibility.Visible; l.Paint();
            Grid.SetColumn(l, 1); g.Children.Add(l);
            it.Patches.Add(q => { l.Usable = !q.Off; var v = q.Hidden ? Visibility.Collapsed : Visibility.Visible; if (l.Visibility != v) l.Visibility = v; });
        }
        return new Border { BorderBrush = Br("LgDivider"), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(0, 6, 0, 0), Child = g };
    }

    // ------------------------------------------------------------------ growing (TOP-115, TOP-116)
    /// The dropdown's size once every panel is where it is going; the window is asked for that first.
    void AppsLayout()
    {
        if (_appsView is not { Dd: { } dd } v) return;
        _menus.UpdateLayout();
        double natural = dd.Rows.DesiredSize.Height + 12;
        foreach (var it in v.Items.Values)
            if (it.Body != null) natural += (it.Folding ? 0 : it.Body.DesiredSize.Height) - it.Fold.DesiredSize.Height;
        var (top, maxH) = TopBarMenu.FitDown(0, TopBarMenu.DdTop, natural, _workBottom);
        dd.Box.MaxHeight = maxH ?? double.PositiveInfinity;
        double bottom = top + Math.Min(natural, maxH ?? natural), grow = AppsGrow(bottom);
        v.Target = bottom;
        bool folding = v.Items.Values.Any(i => i.Folding);
        if (bottom > dd.Grow || (!folding && grow < dd.Grow - TopBarApps.RoomDip)) dd.Grow = grow;   // a line more or less asks for nothing
        bool waiting = v.Items.Values.Any(i => i.Waiting);
        if (_height + 0.5 >= bottom || !waiting) { AppsRoom(); NotifyMain(); return; }
        NotifyMain();
        if (_roomT == null)
        {
            _roomT = _win.DispatcherQueue.CreateTimer();
            _roomT.IsRepeating = false; _roomT.Interval = TimeSpan.FromMilliseconds(TopBarApps.GrowWaitMs);
            _roomT.Tick += (t, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); AppsUnfold(); };
        }
        if (!_roomT.IsRunning) _roomT.Start();
    }

    /// The window changed (or already has the room): the open panel unfolds into it. The dropdown never counts as taller
    /// than the window here, so it does not blink away while the window catches up (TOP-075 is for its first showing).
    void AppsRoom()
    {
        if (_appsView is not { Dd: { } dd } v) return;
        bool shown = dd.Bottom <= _height + 0.5;
        if (shown) dd.Bottom = Math.Min(v.Target, _height);
        if (_height + 0.5 >= v.Target) AppsUnfold();
    }

    void AppsUnfold()
    {
        _roomT?.Stop();
        if (_appsView is not { } v) return;
        foreach (var it in v.Items.Values.Where(i => i.Waiting).ToList())
        {
            it.Waiting = false;
            Slide(it, it.Body!.DesiredSize.Height, () => { it.Fold.Height = double.NaN; AppInView(it); });
        }
    }

    void FoldApp(AppItem it)
    {
        if (FocusedCtl() is { } c && it.Ctls.ContainsValue(c)) it.Row.Focus(_apps!.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);   // before its control goes
        it.Folding = true; it.Waiting = false;
        _ctx.Log.Line($"app row folded: {_apps!.Kind} row {it.Index}");
        Slide(it, 0, () =>
        {
            it.Folding = false; it.Body = null; it.BodyShape = ""; it.Patches.Clear(); it.Ctls.Clear();
            it.Fold.Child = null; it.Fold.Visibility = Visibility.Collapsed; it.Fold.Height = double.NaN;
            if (_appsView is { Dd: not null }) _win.DispatcherQueue.TryEnqueue(() => { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed) AppsLayout(); });
        });
    }

    /// 200 ms from where it is; with reduced motion at once.
    void Slide(AppItem it, double to, Action done)
    {
        double from = double.IsNaN(it.Fold.Height) ? it.Fold.ActualHeight : it.Anim != null ? it.Fold.ActualHeight : it.Fold.Height;
        it.Anim?.Stop(); it.Anim = null;
        if (_reducedMotion || _appsView?.Dd == null) { it.Fold.Opacity = 1; done(); return; }
        it.Fold.Height = from;
        var sb = new Storyboard();
        void Add(string prop, double f, double t)
        {
            var a = new DoubleAnimation { From = f, To = t, Duration = new Duration(TimeSpan.FromMilliseconds(TopBarApps.OpenMs)), EnableDependentAnimation = true, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(a, it.Fold); Storyboard.SetTargetProperty(a, prop); sb.Children.Add(a);
        }
        Add("Height", from, to);
        Add("Opacity", to > 0 ? 0 : 1, to > 0 ? 1 : 0);
        it.Anim = sb;
        sb.Completed += (_, _) => { if (it.Anim != sb) return; it.Anim = null; sb.Stop(); it.Fold.Opacity = 1; done(); };
        sb.Begin();
    }

    void AppInView(AppItem it) => InView(it.Face, whole: true);

    /// Scrolls the dropdown so an element is in view; a panel taller than the view shows its row.
    void InView(FrameworkElement el, bool whole = false)
    {
        if (_appsView is not { Dd: { } dd }) return;
        double y;
        try { dd.Rows.UpdateLayout(); y = el.TransformToVisual(dd.Rows).TransformPoint(default).Y; } catch (ArgumentException) { return; }
        if (TopBarMenu.KeepVisible(y, el.ActualHeight, dd.Sv.VerticalOffset, dd.Sv.ViewportHeight, dd.Sv.ExtentHeight) is double to)
            dd.Sv.ChangeView(null, whole ? Math.Min(to, Math.Max(0, y - 5)) : to, null, _reducedMotion);
    }

    // ------------------------------------------------------------------ keys (TOP-133, TOP-134)
    AppCtl? FocusedCtl() => _root.XamlRoot is { } xr && FocusManager.GetFocusedElement(xr) is AppCtl c ? c : null;

    bool AppsKey(KeyRoutedEventArgs e, string? name)
    {
        if (_appsView == null || _apps is not { } m) return false;
        var k = e.Key == VirtualKey.Tab ? "Tab" : name;
        if (k == null) return false;
        if (k is "Enter" or " " && e.KeyStatus.WasKeyDown) { e.Handled = true; return true; }   // held down: one press
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!m.Key(k, shift)) return false;
        e.Handled = true;
        _ctx.Log.Line($"key: {(k == " " ? "Space" : k)} (app rows)");
        PatchApps();
        AppsFocus();
        return true;
    }

    /// The keyboard goes where the model says. keep = after a repaint: only when what had it is gone.
    void AppsFocus(bool keep = false)
    {
        if (_appsView is not { } v || _apps is not { } m) return;
        AppCtl? to = null;
        if (m.Open is { } id && m.At is { } at && v.Items.TryGetValue(id, out var it))
        {
            if (it.Ctls.TryGetValue(at, out var c) && c.Visibility == Visibility.Visible) to = c;
            else { m.Landed(null); to = it.Row; }   // it went away (Back to normal hides itself): back on the row
        }
        else if (m.Hot is { } hot && (m.Keyboard || keep) && v.Items.TryGetValue(hot, out var h)) to = h.Row;
        if (to == null || FocusedCtl() == to) return;
        to.Focus(m.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
        InView(to);
    }
}
