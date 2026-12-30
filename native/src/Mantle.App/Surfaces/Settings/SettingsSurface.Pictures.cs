using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Bar.Media;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;

namespace Mantle.App.Surfaces.SettingsIsland;

internal sealed partial class SettingsSurface
{
    /// <summary>A picture, read no larger than it is drawn (a wallpaper is 30 MB as pixels). <paramref name="bad"/> runs when
    /// there is no reading it, now or when it is decoded.</summary>
    static async void Picture(string? source, double width, Action<ImageSource> good, Action bad)
    {
        try
        {
            if (string.IsNullOrEmpty(source)) { bad(); return; }
            if (source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (await MediaPics.Load(source) is { } pic) good(pic); else bad();
                return;
            }
            var bmp = new BitmapImage { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = (int)Math.Ceiling(Math.Max(16, width)) };
            bmp.ImageFailed += (_, _) => bad();
            bmp.UriSource = new Uri(source);
            good(bmp);
        }
        catch (Exception) { bad(); }                                         // the caller draws its stand-in and says so
    }

    /// The arrows inside a grid of tiles: true = one of <paramref name="root"/>'s took the keyboard.
    static bool Steer(VirtualKey k, DependencyObject root)
    {
        FocusNavigationDirection? to = k switch
        {
            VirtualKey.Left => FocusNavigationDirection.Left, VirtualKey.Right => FocusNavigationDirection.Right,
            VirtualKey.Up => FocusNavigationDirection.Up, VirtualKey.Down => FocusNavigationDirection.Down, _ => null,
        };
        return to is { } d && FocusManager.FindNextElement(d, new FindNextElementOptions { SearchRoot = root }) is Control c && c.Focus(FocusState.Keyboard);
    }

    // ---- the display map ----

    sealed class MapCtl : RowCtl
    {
        const double H = 200, Pad = 20;
        readonly Canvas _map = new() { Height = H };
        readonly Dictionary<string, (ToggleButton Button, TextBlock Label)> _screens = new(StringComparer.Ordinal);
        IReadOnlyList<MapScreen> _at = Array.Empty<MapScreen>();
        SettingsLook.MapFit _fit;
        string? _drag;
        bool _moved;
        double _px, _py, _ox, _oy;

        public MapCtl(SettingsSurface s, RowView v) : base(s, v, wide: true)
        {
            Side.Children.Add(new Border { Background = s.B("LvBarSunk"), CornerRadius = new CornerRadius(8), Child = _map });
            _map.SizeChanged += (_, _) => { if (_drag == null) Lay(); };
        }

        // no C: the row itself says its help and status; a display says how it is moved
        bool CanMove => ((DisplayMapRow)V.Def).Arrange != null && _at.Count > 1 && !V.Disabled && !V.Busy;

        protected override void Show(RowView? old)
        {
            _at = (V.Data as DisplayMapData)?.Screens ?? Array.Empty<MapScreen>();
            foreach (var gone in _screens.Keys.Where(k => _at.All(a => a.Key != k)).ToList()) { _map.Children.Remove(_screens[gone].Button); _screens.Remove(gone); }
            foreach (var a in _at)
            {
                if (!_screens.TryGetValue(a.Key, out var c)) _screens[a.Key] = c = Make(a.Key);
                bool on = V.Value.ToString() == a.Key;
                c.Button.IsChecked = on;
                c.Label.Text = a.Label;
                c.Label.Foreground = S.B(on ? OwnedInk.AccentOnKey : "LvBarInk");
                AutomationProperties.SetName(c.Button, $"Display {a.Label}, {a.Width:0} by {a.Height:0}{(a.Primary ? ", main display" : "")}");
                Speak(c.Button);
                if (CanMove) AutomationProperties.SetHelpText(c.Button, "Drag it, or press Ctrl and an arrow, to move it beside another display");
                c.Button.IsEnabled = !V.Disabled;
            }
            if (_drag == null) Lay();
        }

        void Lay()
        {
            double w = _map.ActualWidth;
            if (w <= 0) return;
            _fit = SettingsLook.Fit(_at, w, H, Pad);
            foreach (var a in _at)
            {
                var b = _screens[a.Key].Button;
                var (x, y) = _fit.To(a.X, a.Y);
                Canvas.SetLeft(b, x + 1); Canvas.SetTop(b, y + 1);
                b.Width = Math.Max(24, a.Width * _fit.Scale - 2); b.Height = Math.Max(20, a.Height * _fit.Scale - 2);
            }
        }

        (ToggleButton, TextBlock) Make(string key)
        {
            var label = S.Words("", 14, "LvBarInk", strong: true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var b = S.Pressable(label, 6, () => { if (!_moved) Change(key); }, rest: "LvBarFillStrong", on: OwnedInk.AccentKey, onHover: OwnedInk.AccentKey, onInk: OwnedInk.AccentOnKey);
            AutomationProperties.SetAutomationId(b, "settings.screen." + V.Id + "." + key);
            b.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                _moved = false;
                if (!CanMove) return;
                var p = e.GetCurrentPoint(_map).Position;
                _drag = key; _px = p.X; _py = p.Y; _ox = Canvas.GetLeft(b); _oy = Canvas.GetTop(b);
                Canvas.SetZIndex(b, 1);
                b.CapturePointer(e.Pointer);
            }), true);
            b.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
            {
                if (_drag != key) return;
                var p = e.GetCurrentPoint(_map).Position;
                if (!_moved && Math.Abs(p.X - _px) + Math.Abs(p.Y - _py) < 5) return;
                _moved = true;
                Canvas.SetLeft(b, Math.Clamp(_ox + p.X - _px, 0, Math.Max(0, _map.ActualWidth - b.Width)));
                Canvas.SetTop(b, Math.Clamp(_oy + p.Y - _py, 0, Math.Max(0, H - b.Height)));
            }), true);
            b.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Drop(b, key)), true);
            // taken away without a release (Windows took the pointer): it goes back. A release's own loss comes with a drop.
            b.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => S._ctx.Dispatcher.TryEnqueue(() => { if (_drag == key) PutBack(); })), true);
            b.KeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return;
                if (Held(VirtualKey.Control)) { e.Handled = true; Nudge(key, e.Key); }
                else if (Steer(e.Key, _map)) e.Handled = true;
            };
            _map.Children.Add(b);
            return (b, label);
        }

        void Drop(ToggleButton b, string key)
        {
            if (_drag != key) return;
            _drag = null;
            Canvas.SetZIndex(b, 0);
            if (!_moved) return;
            var (x, y) = _fit.From(Canvas.GetLeft(b) - 1, Canvas.GetTop(b) - 1);
            Send(key, x, y);
        }

        void Nudge(string key, VirtualKey k)
        {
            var me = _at.FirstOrDefault(a => a.Key == key);
            if (me == null || !CanMove) return;
            var o = _at.Where(a => a.Key != key).ToList();
            double x = k == VirtualKey.Left ? o.Min(a => a.X) - me.Width : k == VirtualKey.Right ? o.Max(a => a.X + a.Width) : me.X;
            double y = k == VirtualKey.Up ? o.Min(a => a.Y) - me.Height : k == VirtualKey.Down ? o.Max(a => a.Y + a.Height) : me.Y;
            Send(key, x, y);
        }

        void Send(string key, double x, double y)
        {
            var (sx, sy) = SettingsLook.Snap(_at, key, x, y);
            var me = _at.First(a => a.Key == key);
            Lay();
            if (Math.Abs(sx - me.X) < .5 && Math.Abs(sy - me.Y) < .5) return;   // it is where it was
            string id = V.Id;
            SettingsDesk.Do(m => m.Arrange(id, key, sx, sy));
        }

        protected override void Enable(bool on) { }
        public override void Focus() => (_screens.TryGetValue(V.Value.ToString(), out var c) ? c.Button : _screens.Values.FirstOrDefault().Button)?.Focus(FocusState.Programmatic);
        public override void Sized() { if (_drag == null) Lay(); }
        public override bool Escape() { if (_drag == null) return false; _moved = true; PutBack(); return true; }
        /// A drag that ends without a drop: the display is where it was, and no longer on top of the others.
        void PutBack()
        {
            if (_drag is { } key && _screens.TryGetValue(key, out var c)) Canvas.SetZIndex(c.Button, 0);
            _drag = null;
            Lay();
        }
    }

    // ---- words at a size ----

    sealed class PreviewCtl : RowCtl
    {
        readonly TextBlock _t;
        readonly string? _follows;
        public PreviewCtl(SettingsSurface s, RowView v, TextPreviewRow d) : base(s, v, wide: true)
        {
            _follows = d.Follows;
            _t = ValueText(14);
            _t.Text = d.Sample;
            Side.Children.Add(new Border { Background = s.B("LvBarSunk"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14), Child = _t });
        }
        protected override void Show(RowView? old) => At(V.Value.Number ?? 100);
        /// The slider is being dragged: the words grow with it, before anything is written.
        public void Follow(string slider, double percent) { if (slider == _follows) At(percent); }
        void At(double percent) => _t.FontSize = 14 * Math.Clamp(percent, 50, 400) / 100;
    }

    // ---- one picture ----

    sealed class PictureCtl : RowCtl
    {
        readonly FrameworkElement _pic;
        readonly TextBlock _stand, _t;
        readonly double _w;
        string? _src = "\u0001";
        public PictureCtl(SettingsSurface s, RowView v, PictureRow d) : base(s, v, wide: d.Wide)
        {
            bool wide = d.Wide;
            _w = wide ? 320 : 96;
            double h = wide ? 180 : 96;
            _stand = s.Glyph(wide ? "\uE91B" : "\uE77B", 40);
            _stand.HorizontalAlignment = HorizontalAlignment.Center;
            _pic = wide ? new Border { CornerRadius = new CornerRadius(8) } : new Ellipse();
            _pic.Visibility = Visibility.Collapsed;
            var box = new LauncherGrid(AutomationControlType.Image) { Width = _w, Height = h, HorizontalAlignment = HorizontalAlignment.Left };
            Named(box, "settings.picture." + v.Id, v.Label.Length > 0 ? v.Label : "Picture");
            box.Children.Add(wide ? new Border { CornerRadius = new CornerRadius(8), Background = s.B("LvBarFillOn") } : new Ellipse { Fill = s.B("LvBarFillOn") });
            box.Children.Add(_stand); box.Children.Add(_pic);
            Side.Children.Add(box);
            _t = ValueText(12, "LvBarInk2");
            Text.Children.Insert(1, _t);
        }
        protected override void Show(RowView? old)
        {
            SettingsSurface.Text(_t, V.Value.ToString());
            if (V.Waiting) return;
            string? src = (V.Data as PictureData)?.Source;
            if (src == _src) return;
            _src = src;
            Picture(src, _w, pic => { if (_src == src) { Paint(new ImageBrush { ImageSource = pic, Stretch = Stretch.UniformToFill }); Seen(true); } }, () => { if (_src == src) Seen(false); });
        }
        void Paint(Brush b) { if (_pic is Border w) w.Background = b; else ((Ellipse)_pic).Fill = b; }
        void Seen(bool on) { _pic.Visibility = on ? Visibility.Visible : Visibility.Collapsed; _stand.Visibility = on ? Visibility.Collapsed : Visibility.Visible; }
    }

    // ---- tiles to pick from ----

    abstract class TilesCtl : RowCtl
    {
        const double Min = 148, Gap = 12;
        protected readonly StackPanel Body = new() { Spacing = 10 };
        readonly Blocks _blocks;
        readonly TextBlock _why, _none;
        double _w;
        string? _whyFor;
        protected IReadOnlyList<Tile> Tiles = Array.Empty<Tile>();

        protected TilesCtl(SettingsSurface s, RowView v) : base(s, v, wide: true)
        {
            _blocks = new Blocks { Est = 128, Spacing = Gap };
            Named(_blocks, "settings.row." + v.Id, v.Label);
            _blocks.Watch(s._scroll);
            _why = s.Words("", 12, "LvBarWarn"); _why.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_why, "settings.tilewhy." + v.Id);
            _none = s.Words("", 12, "LvBarInk2"); _none.Visibility = Visibility.Collapsed;
            Body.Children.Add(_blocks); Body.Children.Add(_none); Body.Children.Add(_why);
            Side.Children.Add(Body);
            Root.SizeChanged += (_, _) => Sized();
        }

        protected virtual IEnumerable<Tile> Shown() => Tiles;

        protected override void Show(RowView? old)
        {
            Tiles = (V.Data as TilesData)?.Tiles ?? Array.Empty<Tile>();
            Draw();
        }

        public override void Sized()
        {
            double w = Root.ActualWidth - 32;
            if (w > 0 && Math.Abs(w - _w) >= 1) { _w = w; Draw(); }
            _blocks.Look();
        }

        protected void Draw()
        {
            if (_w <= 0) return;                                             // its first size draws it
            var tiles = Shown().DistinctBy(t => t.Key).ToList();
            var (n, w) = SettingsLook.Columns(_w, Min, Gap);
            string at = V.Value.ToString();
            var cells = new List<Blocks.Cell>();
            for (int i = 0; i < tiles.Count; i += n)
            {
                var row = tiles.Skip(i).Take(n).ToArray();
                cells.Add(new(string.Join("\u0001", row.Select(t => t.Key)), new Sig(row, w, row.Any(t => t.Key == at) ? at : null, V.Disabled), () => Row(row, w, at)) { Height = w * .625 + 22 });
            }
            SettingsSurface.Text(_none, V.Waiting || tiles.Count > 0 ? null : "Nothing here");
            _blocks.Set(cells);
            if (_whyFor != null && tiles.FirstOrDefault(t => t.Key == _whyFor)?.Reason is null) Why(null);
        }

        sealed record Sig(Tile[] Row, double W, string? On, bool Grey)
        {
            public bool Equals(Sig? o) => o != null && o.W == W && o.On == On && o.Grey == Grey && o.Row.SequenceEqual(Row);
            public override int GetHashCode() => Row.Length;
        }

        FrameworkElement Row(Tile[] row, double w, string at)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gap };
            foreach (var t in row) line.Children.Add(One(t, w, t.Key == at));
            return line;
        }

        ToggleButton One(Tile t, double w, bool on)
        {
            double h = Math.Round(w * .625);
            var face = new Grid { Width = w - 8, Height = h - 8, CornerRadius = new CornerRadius(8), Background = S.B("LvBarFillOn") };
            var pic = new Border { Child = new Grid() };
            void colours()
            {
                if (t.Colours.Count > 0 && Paint(t.Colours, w - 8, h - 8) is { } card) pic.Child = card;
                else { var g = S.Glyph("\uE91B", 20); g.HorizontalAlignment = HorizontalAlignment.Center; pic.Child = g; }
            }
            if (string.IsNullOrEmpty(t.Picture)) colours();
            else Picture(t.Picture, w, src => pic.Child = new Image { Source = src, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                () => { colours(); ToolTipService.SetToolTip(face, "Its preview could not be loaded."); });
            if (t.Reason != null) pic.Opacity = .45;
            face.Children.Add(pic);
            if (t.Reason != null || on)
            {
                bool warn = t.Reason != null;
                var dot = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Background = S.B(warn ? "LvBarTile" : OwnedInk.AccentKey), Child = S.Glyph(warn ? "\uE7BA" : "\uE73E", 12, warn ? "LvBarWarn" : OwnedInk.AccentOnKey),
                };
                ((TextBlock)dot.Child).HorizontalAlignment = HorizontalAlignment.Center;
                face.Children.Add(dot);
            }
            // the accent ring around the chosen one, the same room around the rest, so nothing moves
            var ring = new Border { BorderThickness = new Thickness(2), BorderBrush = S.B(on ? OwnedInk.AccentKey : ""), CornerRadius = new CornerRadius(11), Padding = new Thickness(2), Child = face };
            var name = S.Words(t.Label, 12, on ? "LvBarInk" : "LvBarInk2");
            name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis; name.HorizontalAlignment = HorizontalAlignment.Center; name.Margin = new Thickness(4, 2, 4, 2);
            var b = S.Pressable(new StackPanel { Children = { ring, name } }, 11, () =>
            {
                if (t.Reason != null) { Why(t); Announce(_why); }
                else { Why(null); Change(t.Key); }
            });
            b.Width = w;
            b.IsChecked = on;
            b.IsEnabled = !V.Disabled && !V.Waiting;
            Pressing(b, .97);
            Named(b, "settings.tile." + V.Id + "." + t.Key, t.Credit != null ? t.Label + ", photo by " + t.Credit : t.Label);
            if (t.Reason != null) AutomationProperties.SetItemStatus(b, t.Reason);
            b.GotFocus += (_, _) => Why(t.Reason != null ? t : null);
            b.KeyDown += (_, e) => { if (e.Key is VirtualKey.Left or VirtualKey.Right && !Held(VirtualKey.Control) && !e.KeyStatus.IsMenuKeyDown) e.Handled = Steer(e.Key, _blocks); };
            return b;
        }

        void Why(Tile? t) { _whyFor = t?.Key; SettingsSurface.Text(_why, t == null ? null : t.Label + ": " + t.Reason); }

        /// A theme drawn from its own colours: its window, a line of its text and its accent.
        FrameworkElement? Paint(IReadOnlyList<string> colours, double w, double h)
        {
            SolidColorBrush? at(int i) => i < colours.Count && SettingsLook.Rgb(colours[i]) is var (r, g, b) ? new SolidColorBrush(new global::Windows.UI.Color { A = 255, R = r, G = g, B = b }) : null;
            if (at(0) is not { } back) return null;
            var g = new Grid { Background = back, Width = w, Height = h };
            var bars = new StackPanel { Spacing = 7, Margin = new Thickness(14), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var (brush, wide) in new[] { (at(2), .55), (at(2), .4), (at(1), .28) })
                if (brush != null) bars.Children.Add(new Border { Width = w * wide, Height = 7, CornerRadius = new CornerRadius(3.5), Background = brush, HorizontalAlignment = HorizontalAlignment.Left });
            g.Children.Add(bars);
            return g;
        }

        protected override void Enable(bool on) { }
        public override void Focus()
        {
            if (ById(_blocks, "settings.tile." + V.Id + "." + V.Value) is Control c) c.Focus(FocusState.Programmatic);
            else FocusFirst(_blocks);
        }
        public override bool Key(VirtualKey k, DependencyObject? focused) => S.Has(_blocks) && k switch
        {
            VirtualKey.Home => FocusFirst(_blocks),
            VirtualKey.End => FocusManager.FindLastFocusableElement(_blocks) is Control last && last.Focus(FocusState.Keyboard),
            _ => Steer(k, _blocks),
        };
        public override void Gone() => _blocks.Unwatch();
    }

    sealed class ThemeCtl(SettingsSurface s, RowView v) : TilesCtl(s, v);

    sealed class WallpaperCtl : TilesCtl
    {
        readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
        readonly Button? _shuffle;
        readonly StackPanel _credit = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
        readonly bool _opens;
        string _cat = "All", _chipSig = "";
        string? _creditSig;

        public WallpaperCtl(SettingsSurface s, RowView v, WallpaperGridRow d) : base(s, v)
        {
            _opens = d.Credit != null;
            var top = new Grid { ColumnSpacing = 12 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // more chips than fit scroll sideways inside their own line
            top.Children.Add(new ScrollViewer { Content = _chips, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            if (d.Shuffle != null)
            {
                _shuffle = s.Pill("Shuffle", "settings.shuffle." + v.Id, glyph: "\uE8B1");
                ToolTipService.SetToolTip(_shuffle, "Use a random built-in photo");
                _shuffle.Click += (_, _) => Press("shuffle", _cat == "All" ? null : _cat);
                Grid.SetColumn(_shuffle, 1);
                top.Children.Add(_shuffle);
            }
            Body.Children.Insert(0, top);
            Body.Children.Add(_credit);
        }

        protected override IEnumerable<Tile> Shown() => _cat == "All" ? Tiles : Tiles.Where(t => t.Category == _cat);

        protected override void Show(RowView? old)
        {
            var cats = (V.Data as TilesData)?.Categories ?? Array.Empty<string>();
            if (!cats.Contains(_cat)) _cat = "All";
            base.Show(old);
            Chips(cats);
            if (_shuffle != null) _shuffle.IsEnabled = !V.Disabled && !V.Waiting && !V.Busy && Tiles.Any(t => t.Reason == null);
            Credit();
        }

        void Chips(IReadOnlyList<string> cats)
        {
            string sig = string.Join("\n", cats);
            if (sig != _chipSig)
            {
                _chipSig = sig;
                _chips.Children.Clear();
                foreach (var c in cats)
                {
                    var t = S.Words(c, 12);
                    t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; t.Margin = new Thickness(12, 0, 12, 0);
                    var b = S.Pressable(t, 14, () => { _cat = c; Chips(cats); Draw(); }, rest: "", on: "LvBarFillOn", onHover: "LvBarFillStrong");
                    b.Height = 28; b.Tag = c;
                    b.KeyDown += (_, e) => { if (e.Key is VirtualKey.Left or VirtualKey.Right) e.Handled = Steer(e.Key, _chips); };
                    _chips.Children.Add(Named(b, "settings.chip." + V.Id + "." + c, c));
                }
            }
            foreach (var b in _chips.Children.OfType<ToggleButton>()) b.IsChecked = b.Tag as string == _cat;
        }

        /// Who took the photo in use; a link when the row can open their page.
        void Credit()
        {
            var t = Tiles.FirstOrDefault(x => x.Key == V.Value.ToString());
            string? words = t == null ? null : t.Credit != null ? "Photo by " + t.Credit : null;
            string sig = t?.Label + "\n" + words + "\n" + V.Disabled;
            if (sig == _creditSig) return;
            _creditSig = sig;
            _credit.Children.Clear();
            _credit.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible;
            if (t == null) return;
            _credit.Children.Add(S.Words(t.Label, 12, "LvBarInk2"));
            if (words == null) return;
            if (!_opens) { _credit.Children.Add(S.Words(words, 12, "LvBarInk2")); return; }
            var b = S.Pill(words, "settings.credit." + V.Id, small: true, glyph: "\uE8A7");
            b.IsEnabled = !V.Disabled;
            b.Click += (_, _) => Press("credit");
            _credit.Children.Add(b);
        }
    }

    // ---- Home ----

    sealed class HomeCtl : RowCtl
    {
        const double Min = 216, Gap = 10;
        readonly LauncherGrid _grid = new(AutomationControlType.Group) { ColumnSpacing = Gap, RowSpacing = Gap };
        readonly List<Card> _cards = new();
        int _cols;

        public HomeCtl(SettingsSurface s, RowView v) : base(s, v, whole: true)
        {
            Named(_grid, "settings.row." + v.Id, v.Label);
            _grid.Margin = new Thickness(16, 4, 16, 8);
            WordsUnder(_grid);
            Text.Margin = new Thickness(16, 0, 16, 0);
            Name.Visibility = Visibility.Collapsed;
            Root.SizeChanged += (_, _) => Sized();
        }

        protected override void Show(RowView? old)
        {
            var tiles = (V.Data as HomeTilesData)?.Tiles ?? Array.Empty<HomeTile>();
            bool relay = tiles.Count != _cards.Count;
            while (_cards.Count > tiles.Count) { _grid.Children.Remove(_cards[^1].Button); _cards.RemoveAt(_cards.Count - 1); }
            for (int i = 0; i < tiles.Count; i++)
            {
                if (i == _cards.Count) { var c = new Card(S, V.Id, i); _cards.Add(c); _grid.Children.Add(c.Button); }
                _cards[i].Put(tiles[i]);
            }
            if (relay) { _cols = 0; Sized(); }
        }

        public override void Sized()
        {
            double w = Root.ActualWidth - 32;
            if (w <= 0) return;
            int n = Math.Min(4, SettingsLook.Columns(w, Min, Gap).Columns);
            if (n == _cols) return;
            _cols = n;
            _grid.ColumnDefinitions.Clear(); _grid.RowDefinitions.Clear();
            for (int i = 0; i < n; i++) _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < _cards.Count; i += n) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < _cards.Count; i++) { Grid.SetColumn(_cards[i].Button, i % n); Grid.SetRow(_cards[i].Button, i / n); }
        }

        protected override void Enable(bool on) { }
        public override void Focus() => FocusFirst(_grid);
        public override bool Key(VirtualKey k, DependencyObject? focused) => S.Has(_grid) && Steer(k, _grid);

        /// One reading: made once, its words changed in place.
        sealed class Card
        {
            readonly SettingsSurface _s;
            readonly TextBlock _icon, _title, _value, _text;
            HomeTile? _at;
            public readonly Button Button;
            public Card(SettingsSurface s, string row, int i)
            {
                _s = s;
                _icon = s.Glyph("", 16);
                _title = s.Words("", 12, "LvBarInk2");
                _value = s.Words("", 16, "LvBarInk", strong: true);
                _value.TextWrapping = TextWrapping.NoWrap; _value.TextTrimming = TextTrimming.CharacterEllipsis;
                _text = s.Words("", 12, "LvBarInk2");
                var body = new StackPanel { Spacing = 4, Padding = new Thickness(14, 12, 14, 12), Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _icon, _title } }, _value, _text } };
                Button = s.Ring(new Button
                {
                    Content = body, MinHeight = 92, MinWidth = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10),
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
                });
                s.Dress(Button, "LvBarFillOn", "LvBarInk", hover: "LvBarFillStrong");
                Pressing(Button, .985);
                AutomationProperties.SetAutomationId(Button, "settings.tile." + row + "." + i.ToString(CultureInfo.InvariantCulture));
                Button.Click += (_, _) => { if (_at is { } t) SettingsDesk.Do(m => m.Go(t.Go)); };
                Button.KeyDown += (o, e) => { if (e.Key is VirtualKey.Left or VirtualKey.Right && !e.KeyStatus.IsMenuKeyDown && VisualTreeHelper.GetParent(Button) is { } p) e.Handled = Steer(e.Key, p); };
            }
            public void Put(HomeTile t)
            {
                if (t == _at) return;
                _at = t;
                _icon.Text = SettingsLook.Glyph(t.Icon) ?? "";
                _title.Text = t.Title; _value.Text = t.Value;
                SettingsSurface.Text(_text, t.Text);
                _text.Foreground = _s.B(t.Warn ? "LvBarWarn" : "LvBarInk2");
                ToolTipService.SetToolTip(Button, t.Tip);
                AutomationProperties.SetName(Button, string.Join(", ", new[] { t.Title, t.Value, t.Text }.Where(x => !string.IsNullOrEmpty(x))));
                AutomationProperties.SetHelpText(Button, t.Tip ?? "");
            }
        }
    }
}
