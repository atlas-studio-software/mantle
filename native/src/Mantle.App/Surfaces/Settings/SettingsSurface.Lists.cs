using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;

namespace Mantle.App.Surfaces.SettingsIsland;

internal sealed partial class SettingsSurface
{
    /// <summary>A column of blocks of which only those near the window's view are really drawn (a machine has hundreds of
    /// fonts and apps). Up to <see cref="All"/> blocks are simply all drawn. A block is drawn again only when its
    /// <see cref="Cell.Sig"/> changed, so a push never redraws the rest and never takes the keyboard away.</summary>
    internal sealed partial class Blocks : StackPanel
    {
        public const int All = 40;
        const double Near = 600, Far = 1800;

        /// <param name="Sig">What the block shows; equal = nothing to draw.</param>
        internal sealed record Cell(string Key, object Sig, Func<FrameworkElement> Make)
        {
            /// Its height before it was ever drawn; 0 = the column's own guess.
            public double Height { get; init; }
            /// Draws a change into what is there already; null = the block is made again.
            public Action? Redraw { get; init; }
            /// The block was taken off (it left the list, or it is far from the view).
            public Action? Drop { get; init; }
            /// Never let go while it is in the list (it holds something typed).
            public bool Keep { get; init; }
        }

        sealed class Slot { public required Cell Cell; public readonly Border Box = new(); public bool Drawn, Stale; }

        readonly List<Slot> _slots = new();
        ScrollViewer? _scroll;
        bool _looking;
        public double Est { get; set; } = 56;

        public Blocks()
        {
            Loaded += (_, _) => Look();
            SizeChanged += (_, _) => Look();
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new LauncherPeer(this, AutomationControlType.List);

        public void Watch(ScrollViewer s)
        {
            if (_scroll != null) return;
            _scroll = s;
            s.ViewChanged += OnView;
        }
        public void Unwatch()
        {
            if (_scroll != null) _scroll.ViewChanged -= OnView;
            _scroll = null;
            foreach (var s in _slots) if (s.Drawn) s.Cell.Drop?.Invoke();
            _slots.Clear();
            Children.Clear();
        }
        void OnView(object? o, ScrollViewerViewChangedEventArgs e) => Look();

        public void Set(IReadOnlyList<Cell> cells)
        {
            var had = new Dictionary<string, Slot>(_slots.Count, StringComparer.Ordinal);
            foreach (var s in _slots) had[s.Cell.Key] = s;
            bool same = cells.Count == _slots.Count;
            for (int i = 0; same && i < cells.Count; i++) same = _slots[i].Cell.Key == cells[i].Key;
            var next = new List<Slot>(cells.Count);
            foreach (var c in cells)
            {
                if (had.Remove(c.Key, out var s))
                {
                    if (!Equals(s.Cell.Sig, c.Sig)) s.Stale = true;
                    s.Cell = c;
                }
                else s = new Slot { Cell = c, Box = { Height = c.Height > 0 ? c.Height : Est } };
                next.Add(s);
            }
            foreach (var gone in had.Values) { if (gone.Drawn) gone.Cell.Drop?.Invoke(); }
            _slots.Clear();
            _slots.AddRange(next);
            if (!same)
            {
                // what stays keeps its place in the tree (taking it out would take the keyboard from it)
                foreach (var gone in had.Values) Children.Remove(gone.Box);
                for (int i = 0; i < _slots.Count; i++)
                {
                    if (i < Children.Count && ReferenceEquals(Children[i], _slots[i].Box)) continue;
                    int at = Children.IndexOf(_slots[i].Box);
                    if (at >= 0) Children.RemoveAt(at);
                    Children.Insert(i, _slots[i].Box);
                }
            }
            Look();
        }

        /// Draws what came near the view and lets go of what is far from it.
        public void Look()
        {
            if (_looking) return;
            _looking = true;
            try
            {
                if (_slots.Count <= All) { foreach (var s in _slots) if (!s.Drawn || s.Stale) Paint(s); return; }
                if (!IsLoaded || _scroll == null) return;
                double top;
                try { top = TransformToVisual(_scroll).TransformPoint(default).Y; }
                catch (ArgumentException) { return; }                   // it is being moved in the tree: Loaded looks again
                double end = Math.Max(_scroll.ViewportHeight, 400);
                foreach (var s in _slots)
                {
                    double h = double.IsNaN(s.Box.Height) ? (s.Box.ActualHeight > 0 ? s.Box.ActualHeight : Est) : s.Box.Height;
                    bool near = top + h > -Near && top < end + Near, far = top + h < -Far || top > end + Far;
                    if (near ? !s.Drawn || s.Stale : s.Drawn && s.Stale && !far) Paint(s);
                    else if (far && s.Drawn && !s.Cell.Keep && !Holds(s.Box))
                    {
                        s.Box.Height = h;
                        s.Box.Child = null;
                        s.Drawn = s.Stale = false;
                        s.Cell.Drop?.Invoke();
                    }
                    top += h + Spacing;
                }
            }
            finally { _looking = false; }
        }

        void Paint(Slot s)
        {
            if (s.Drawn && s.Cell.Redraw != null) { s.Stale = false; s.Cell.Redraw(); return; }
            string? focus = s.Drawn && Holds(s.Box) && XamlRoot is { } x ? AutomationProperties.GetAutomationId((DependencyObject)FocusManager.GetFocusedElement(x)) : null;
            s.Drawn = true; s.Stale = false;
            s.Box.Child = s.Cell.Make();
            s.Box.Height = double.NaN;
            if (!string.IsNullOrEmpty(focus)) { s.Box.UpdateLayout(); (ById(s.Box, focus) as Control)?.Focus(FocusState.Programmatic); }
        }

        bool Holds(DependencyObject box)
        {
            if (XamlRoot is not { } x) return false;
            for (var f = FocusManager.GetFocusedElement(x) as DependencyObject; f != null; f = VisualTreeHelper.GetParent(f)) if (ReferenceEquals(f, box)) return true;
            return false;
        }
    }

    /// The element under <paramref name="root"/> with this automation id.
    static DependencyObject? ById(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        for (int i = 0, n = VisualTreeHelper.GetChildrenCount(root); i < n; i++)
            if (ById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    // ---- a list ----

    sealed class ListCtl : RowCtl
    {
        readonly Blocks _blocks;
        readonly TextBlock _none;
        readonly Dictionary<string, ItemBox> _boxes = new(StringComparer.Ordinal);
        double _w;

        public ListCtl(SettingsSurface s, RowView v) : base(s, v)
        {
            Main.MinHeight = 0;
            _blocks = new Blocks { Est = 56, Spacing = 2 };
            Named(_blocks, "settings.row." + v.Id, v.Label);
            _blocks.Watch(s._scroll);
            _none = s.Words("", 12, "LvBarInk2");
            _none.Margin = new Thickness(16, 10, 16, 14);
            AutomationProperties.SetAutomationId(_none, "settings.empty." + v.Id);
            Stack.Children.Add(_none); Stack.Children.Add(_blocks);
        }

        protected override void Show(RowView? old)
        {
            Main.Visibility = string.IsNullOrEmpty(V.Label) && string.IsNullOrEmpty(V.Help) && string.IsNullOrEmpty(V.Reason) && string.IsNullOrEmpty(V.Info) && !V.Waiting ? Visibility.Collapsed : Visibility.Visible;
            SettingsSurface.Text(_none, V.Waiting || V.Items.Count > 0 ? null : V.Empty);
            var cells = new List<Blocks.Cell>(V.Items.Count);
            foreach (var i in V.Items)
            {
                var item = i;
                cells.Add(new(i.Item.Key, new Sig(i, V.Disabled), () =>
                {
                    if (!_boxes.TryGetValue(item.Item.Key, out var b)) _boxes[item.Item.Key] = b = new ItemBox(this);
                    b.Put(item, _w);
                    return b.Root;
                })
                {
                    Redraw = () => { if (_boxes.TryGetValue(item.Item.Key, out var b)) b.Put(item, _w); },
                    Drop = () => { if (_boxes.Remove(item.Item.Key, out var b)) b.Gone(); },
                    Keep = i.Rows.Count > 0,
                });
            }
            _blocks.Set(cells);
            _blocks.Visibility = cells.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// The model hands the same view object back for an item nothing happened to.
        sealed record Sig(ItemView Item, bool Grey)
        {
            public bool Equals(Sig? o) => o != null && ReferenceEquals(o.Item, Item) && o.Grey == Grey;
            public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Item);
        }

        protected override void Enable(bool on) { }
        public override void Focus() { if (!FocusFirst(_blocks)) S._scroll.Focus(FocusState.Programmatic); }
        public override void Sized()
        {
            double w = Root.ActualWidth;
            _blocks.Look();
            if (w <= 0) return;
            _w = w;
            foreach (var b in _boxes.Values) b.Fit(w);
        }
        public override void Late() { base.Late(); foreach (var r in Subs()) r.Late(); }
        public override bool Escape()
        {
            foreach (var r in Subs()) if (r.Escape()) return true;
            // Esc under an open item closes it, and the keyboard goes back to the button that opened it
            foreach (var b in _boxes.Values)
                if (b.V is { Rows.Count: > 0 } v && S.Has(b.Under) && v.Item.Actions.FirstOrDefault(a => a.Opens) is { } a)
                {
                    Press(a.Id, v.Item.Key);
                    b.FocusOn(a.Id);
                    return true;
                }
            return false;
        }
        public override bool Key(VirtualKey k, DependencyObject? focused) => Subs().Any(r => r.Key(k, focused));
        public override void Gone()
        {
            foreach (var b in _boxes.Values) b.Gone();
            _boxes.Clear();
            _blocks.Unwatch();
        }
        IEnumerable<RowCtl> Subs() => _boxes.Values.SelectMany(b => b.Rows.Values).ToList();

        /// <summary>One item: icon, words, value, its buttons, and its own rows while it is open. The words and buttons are
        /// drawn again when the item changes; the rows under it are kept, so a password being typed stays.</summary>
        sealed class ItemBox
        {
            readonly ListCtl _l;
            SettingsSurface S => _l.S;
            public readonly LauncherGrid Root = new(AutomationControlType.ListItem);
            public readonly StackPanel Under = new() { Margin = new Thickness(32, 0, 0, 6), Spacing = 2, Visibility = Visibility.Collapsed };
            public readonly Dictionary<string, RowCtl> Rows = new(StringComparer.Ordinal);
            readonly Border _head = new() { CornerRadius = new CornerRadius(8) };
            FrameworkElement? _pills;
            Grid? _grid;
            string _rowSig = "";
            bool _narrow;
            public ItemView? V;
            /// The picture as it was read, so an item drawn again for a new number does not blink back to its icon.
            string? _picSrc;
            ImageSource? _pic;

            public ItemBox(ListCtl l)
            {
                _l = l;
                Root.Children.Add(new StackPanel { Children = { _head, Under } });
                _head.PointerEntered += (_, _) => _head.Background = S.B("LvBarFillHover");
                _head.PointerExited += (_, _) => _head.Background = null;
            }

            string IdOf(string action) => "settings.item." + _l.V.Id + "." + V!.Item.Key + "." + action;
            public void FocusOn(string action) { Root.UpdateLayout(); (ById(_head, IdOf(action)) as Control)?.Focus(FocusState.Programmatic); }

            public void Put(ItemView v, double width)
            {
                var old = V;
                V = v;
                var i = v.Item;
                string? focus = old != null && S.Has(_head) && S.Focused() is { } f ? AutomationProperties.GetAutomationId(f) : null;
                Named(Root, "settings.item." + _l.V.Id + "." + i.Key, i.Label);
                var status = SettingsLook.Lines(v.Reason).Concat(SettingsLook.Lines(v.Info));
                AutomationProperties.SetItemStatus(Root, string.Join(". ", v.Busy ? status.Prepend("Working") : status));
                AutomationProperties.SetHelpText(Root, string.Join(". ", new[] { i.Value, i.Help }.Where(x => !string.IsNullOrEmpty(x))));

                var g = _grid = new Grid { MinHeight = 52, Padding = new Thickness(16, 8, 12, 8), ColumnSpacing = 14, RowSpacing = 8 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (i.Picture != null) g.Children.Add(Face(i));
                else if (SettingsLook.Glyph(i.Icon) is { } icon) g.Children.Add(S.Glyph(icon));

                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(i.Icon == null ? -14 : 0, 0, 0, 0) };
                var name = S.Words(i.Label);
                if (i.Mono) name.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                text.Children.Add(name);
                if (!string.IsNullOrEmpty(i.Help)) text.Children.Add(S.Words(i.Help, 12, "LvBarInk2"));
                if (i.Share is { } share) text.Children.Add(Part(share, i.ShareName));
                TextBlock? why = null;
                foreach (var line in SettingsLook.Lines(v.Reason)) { var t = S.Words(line, 12, "LvBarWarn"); why ??= t; AutomationProperties.SetAutomationId(t, "settings.why." + v.Id); text.Children.Add(t); }
                foreach (var line in SettingsLook.Lines(v.Info)) text.Children.Add(S.Words(line, 12, "LvBarInk2"));
                // a button that cannot be pressed says why, in words, not only on hover
                if (!v.Busy && !_l.V.Disabled)
                    foreach (var line in v.Actions.Where(a => a.Disabled).Select(a => a.Reason).OfType<string>().Where(r => r.Length > 0 && r != v.Reason).Distinct()) text.Children.Add(S.Words(line, 12, "LvBarInk2"));
                text.Opacity = _l.V.Disabled ? .45 : 1;
                Grid.SetColumn(text, 1);
                g.Children.Add(text);

                if (!string.IsNullOrEmpty(i.Value))
                {
                    var val = S.Words(i.Value, 12, "LvBarInk2");
                    if (i.Mono) val.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    val.MaxWidth = 260; val.TextAlignment = TextAlignment.Right;
                    if (i.Share != null) val.MinWidth = 96;                  // the bars of a list are as long as each other
                    AutomationProperties.SetAutomationId(val, "settings.value." + v.Id);
                    Grid.SetColumn(val, 2);
                    g.Children.Add(val);
                }

                _pills = null;
                if (v.Actions.Count > 0)
                {
                    var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    for (int n = 0; n < v.Actions.Count; n++)
                    {
                        var a = v.Actions[n];
                        var own = n < i.Actions.Count ? i.Actions[n] : a;
                        var b = S.Pill(a.Text, IdOf(a.Id), a.Tone, shield: a.Admin != null, asking: own.Confirm is { } c && a.Text == c.Text && a.Text != own.Text, small: true);
                        // while it works the buttons stay where the keyboard is; the model takes no second press
                        bool working = v.Busy && !own.Disabled && !_l.V.Disabled;
                        b.IsEnabled = !a.Disabled || working;
                        if (working) b.Opacity = .45;
                        AutomationProperties.SetName(b, a.Text + ", " + i.Label + (a.Admin != null ? ", asks for administrator permission" : ""));
                        if (!string.IsNullOrEmpty(a.Reason)) AutomationProperties.SetHelpText(b, a.Reason);
                        string id = a.Id, key = i.Key;
                        b.Click += (_, _) => _l.Press(id, key);
                        pills.Children.Add(b);
                    }
                    _pills = pills;
                    g.Children.Add(pills);
                }
                Lay(width);
                _head.Child = g;
                if (!string.IsNullOrEmpty(focus)) { _head.UpdateLayout(); (ById(_head, focus) as Control)?.Focus(FocusState.Programmatic); }
                if (old != null && old.Reason != v.Reason && why != null) Announce(why);
                PutRows(v, opened: old != null && old.Rows.Count == 0 && focus != null);
            }

            /// The item's own small picture where its icon would be; the icon stays until there is one, and when there is none.
            FrameworkElement Face(ListItem i)
            {
                var box = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                if (SettingsLook.Glyph(i.Icon) is { } icon) box.Children.Add(S.Glyph(icon));
                void draw(ImageSource pic)
                {
                    var image = new Image { Source = pic, Stretch = Stretch.Uniform };
                    AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);   // the name beside it says it
                    box.Children.Clear(); box.Children.Add(image);
                }
                string? src = i.Picture;
                if (_picSrc == src && _pic != null) { draw(_pic); return box; }
                _picSrc = src; _pic = null;
                Picture(src, 16, pic => { if (_picSrc == src) { _pic = pic; draw(pic); } }, () => { });
                return box;
            }

            /// How much of the whole it is: the thin bar of a status row (StatusCtl.Used).
            LauncherGrid Part(double share, string? name)
            {
                share = Math.Clamp(share, 0, 1);
                var bar = new LauncherGrid(AutomationControlType.ProgressBar) { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 4, 0, 2), Background = S.B("LvBarFillOn") };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
                bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = S.B(OwnedInk.AccentKey), MinWidth = share > 0 ? 4 : 0 });
                return Named(bar, "settings.share." + V!.Id, name ?? "");
            }

            void PutRows(ItemView v, bool opened)
            {
                string sig = string.Join("\n", v.Rows.Select(r => r.Id + ":" + r.Def.GetType().Name + (r.Segmented ? "s" : "")));
                if (sig != _rowSig)
                {
                    _rowSig = sig;
                    string? at = Rows.FirstOrDefault(p => S.Has(p.Value.Root)).Key;
                    var keys = S.Keys();
                    Place(Under, v.Rows.Select(r => (UIElement)S.RowFor(r, Rows).Root).ToList());
                    foreach (var id in Rows.Keys.Where(k => v.Rows.All(r => r.Id != k)).ToList()) { Rows[id].Gone(); Rows.Remove(id); }
                    Under.Visibility = v.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                    foreach (var r in v.Rows) Rows[r.Id].Put(r);
                    if (at != null && Rows.TryGetValue(at, out var keep)) S.KeysBack(keep, keys);
                    else if (opened && v.Rows.Count > 0) { Under.UpdateLayout(); FocusFirst(Under); Under.StartBringIntoView(); }
                    return;
                }
                foreach (var r in v.Rows) Rows[r.Id].Put(r);
            }

            /// In a narrow window the buttons go under the words.
            public void Fit(double width) { if (_grid != null && Narrow(width) != _narrow) Lay(width); foreach (var r in Rows.Values) r.Sized(); }
            bool Narrow(double width) => width > 0 && width < 560 && V!.Actions.Sum(a => a.Text.Length) > 14;
            void Lay(double width)
            {
                _narrow = Narrow(width);
                if (_pills == null) return;
                Grid.SetRow(_pills, _narrow ? 1 : 0);
                Grid.SetColumn(_pills, _narrow ? 1 : 3);
                Grid.SetColumnSpan(_pills, _narrow ? 3 : 1);
                _pills.HorizontalAlignment = _narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                _pills.Margin = new Thickness(_narrow && V!.Item.Icon == null ? -14 : 0, 0, 0, 0);
            }

            public void Gone() { foreach (var r in Rows.Values) r.Gone(); Rows.Clear(); Under.Children.Clear(); _rowSig = ""; }
        }
    }

    // ---- the fonts ----

    sealed class FontCtl : RowCtl
    {
        readonly FontListRow _d;
        readonly TextBox _q;
        readonly TextBlock _none;
        readonly Blocks _blocks;
        FontListData? _data;

        public FontCtl(SettingsSurface s, RowView v, FontListRow d) : base(s, v)
        {
            _d = d;
            _q = Main1(s.Box("settings.row." + v.Id, v.Label, "Find a font"));
            _q.Width = 200;
            _q.TextChanged += (_, _) => Draw();
            Side.Children.Add(_q);
            _none = s.Words("", 12, "LvBarInk2");
            _none.Margin = new Thickness(16, 4, 16, 12);
            _blocks = new Blocks { Est = 62 };
            Named(_blocks, "settings.fonts." + v.Id, v.Label);
            _blocks.Watch(s._scroll);
            Stack.Children.Add(_none); Stack.Children.Add(_blocks);
        }

        protected override void Show(RowView? old)
        {
            if (V.Waiting || ReferenceEquals(_data, V.Data)) return;
            _data = V.Data as FontListData;
            Draw();
        }

        void Draw()
        {
            string q = _q.Text.Trim();
            var fonts = (_data?.Fonts ?? Array.Empty<Mantle.Core.Features.Settings.Kit.FontFamily>()).Where(f => f.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).DistinctBy(f => f.Name).ToList();
            SettingsSurface.Text(_none, fonts.Count > 0 ? null : q.Length > 0 && _data is { Fonts.Count: > 0 } ? $"No font matches {q}." : "No fonts to show");
            _blocks.Set(fonts.Select(f => new Blocks.Cell(f.Name, f, () => One(f))).ToList());
        }

        FrameworkElement One(Mantle.Core.Features.Settings.Kit.FontFamily f)
        {
            var g = new LauncherGrid(AutomationControlType.ListItem) { Height = 62, Padding = new Thickness(16, 8, 16, 8), ColumnSpacing = 16 };
            Named(g, "settings.font." + f.Name, f.Name);
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sample = S.Words(_d.Sample, 18);
            sample.FontFamily = new FontFamily(f.Name);
            sample.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
            sample.TextWrapping = TextWrapping.NoWrap;
            sample.TextTrimming = TextTrimming.CharacterEllipsis;
            var col = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { sample, S.Words(f.Name, 12, "LvBarInk2") } };
            var faces = S.Words(f.Faces == 1 ? "1 style" : f.Faces + " styles", 12, "LvBarInk2");
            Grid.SetColumn(faces, 1);
            g.Children.Add(col); g.Children.Add(faces);
            return g;
        }

        public override void Sized() => _blocks.Look();
        public override bool Escape() { if (_q.Text.Length == 0 || !S.Has(_q)) return false; _q.Text = ""; return true; }
        public override void Gone() => _blocks.Unwatch();
    }
}
