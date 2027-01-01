using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>The one renderer: a control per row kind of the kit, each drawing a <see cref="RowView"/> and sending what is
/// pressed back to the model. A row holds no truth of its own: a switch moves when the model says it moved.</summary>
internal sealed partial class SettingsSurface
{
    readonly Dictionary<string, RowCtl> _rows = new(StringComparer.Ordinal);

    /// The row's control: the one it had, when its kind is still the same.
    RowCtl RowFor(RowView v, Dictionary<string, RowCtl> kept)
    {
        if (kept.TryGetValue(v.Id, out var had))
        {
            if (had.V.Def.GetType() == v.Def.GetType() && had.V.Segmented == v.Segmented)
                return had;                                                  // where it stands is Place's business
            had.Gone();
        }
        RowCtl c = v.Def switch
        {
            ToggleRow => new ToggleCtl(this, v),
            ChoiceRow when v.Segmented => new SegmentCtl(this, v),
            ChoiceRow => new DropCtl(this, v),
            SliderRow s => new SliderCtl(this, v, s),
            TextRow t => new TextCtl(this, v, t),
            NumberRow n => new NumberCtl(this, v, n),
            ButtonRow => new ButtonCtl(this, v),
            FolderRow f => new FolderCtl(this, v, f),
            NoteRow n => new NoteCtl(this, v, n),
            KeepRow k => new KeepCtl(this, v, k),
            ListRow => new ListCtl(this, v),
            DisplayMapRow => new MapCtl(this, v),
            TextPreviewRow t => new PreviewCtl(this, v, t),
            PictureRow p => new PictureCtl(this, v, p),
            WallpaperGridRow w => new WallpaperCtl(this, v, w),
            ThemeCardsRow => new ThemeCtl(this, v),
            FontListRow f => new FontCtl(this, v, f),
            HomeTilesRow => new HomeCtl(this, v),
            ColumnsRow => new ColumnsCtl(this, v),
            _ => new StatusCtl(this, v),
        };
        kept[v.Id] = c;
        return c;
    }

    /// What every row has: its name, a second line, the problem and quiet lines, its control, and room under it.
    abstract class RowCtl
    {
        protected readonly SettingsSurface S;
        public RowView V;
        public readonly LauncherGrid Root = new(AutomationControlType.Group);
        /// Lights the row a search jumped to.
        public readonly Border Mark = new() { CornerRadius = new CornerRadius(8), Opacity = 0, IsHitTestVisible = false };
        protected readonly StackPanel Stack = new(), Text = new() { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 }, LineBox = new() { Spacing = 2 };
        protected readonly Grid Main = new() { Padding = new Thickness(16, 10, 16, 10), MinHeight = 56, ColumnSpacing = 16, RowSpacing = 8 };
        /// Where the control sits; a placeholder bar takes its place while the first answer is out.
        protected readonly Grid Side = new() { VerticalAlignment = VerticalAlignment.Center };
        readonly Border _bar;
        /// The shield, when there is one, and the name.
        readonly Grid _title = new();
        protected readonly TextBlock Name, Help;
        /// It draws the shield on the button itself.
        protected virtual bool OwnShield => false;
        /// The control that speaks for the row.
        protected Control? C;
        bool _drawn, _shield;
        TextBlock? _mark;
        string? _lines;

        protected RowCtl(SettingsSurface s, RowView v, bool wide = false, bool whole = false)
        {
            S = s; V = v;
            Named(Root, "settings.group." + v.Id, v.Label);
            Mark.Background = s.B("LvBarFillOn");
            Mark.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(LevitateMotion.Reduced() ? 1 : 260) };
            Side.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) };
            Name = s.Words(v.Label);
            Help = s.Words("", 12, "LvBarInk2");
            _title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _title.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(Name, 1);
            _title.Children.Add(Name);
            Text.Children.Add(_title); Text.Children.Add(Help); Text.Children.Add(LineBox);
            Main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (SettingsLook.Glyph(v.Def.Icon) is { } g) Main.Children.Add(s.Glyph(g));
            else Main.ColumnDefinitions[0].MinWidth = 0;
            Grid.SetColumn(Text, 1);
            Main.Children.Add(Text);
            _bar = new Border { Width = 72, Height = 12, CornerRadius = new CornerRadius(4), Background = s.B("LvBarFillOn"), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            foreach (var x in new FrameworkElement[] { Side, _bar })
            {
                Grid.SetColumn(x, 2);
                if (wide)
                {
                    if (Main.RowDefinitions.Count == 0) { Main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); }
                    Grid.SetColumn(x, 0); Grid.SetColumnSpan(x, 3); Grid.SetRow(x, 1);
                }
                Main.Children.Add(x);
            }
            if (v.Def.Icon == null) Text.Margin = new Thickness(-16, 0, 0, 0);     // no icon: the empty column's gap is taken back
            if (!whole) Stack.Children.Add(Main);     // whole: the row places Main itself, or takes the words out of it (WordsUnder)
            Root.Children.Add(Mark); Root.Children.Add(Stack);
        }

        /// The row is one thing over its whole width, with its words under it. An element has one parent, so the words leave
        /// Main first: adding them somewhere else while they are in there throws, and the page stays empty.
        protected void WordsUnder(FrameworkElement what)
        {
            Main.Children.Remove(Text);
            Stack.Children.Add(what); Stack.Children.Add(Text);
        }

        /// The newest view of the row. The same object = nothing to do.
        public void Put(RowView v)
        {
            if (_drawn && ReferenceEquals(v, V)) return;
            var old = _drawn ? V : null;
            V = v;
            _drawn = true;
            bool renamed = Name.Text != v.Label;
            if (renamed) { Name.Text = v.Label; AutomationProperties.SetName(Root, v.Label); }
            if (!OwnShield && _shield != v.Shield) Shielded(v.Shield);
            else if (!OwnShield && renamed && Teller is { } c) AutomationProperties.SetName(c, SettingsLook.Called(v.Label, v.Shield));
            SettingsSurface.Text(Help, v.Help);
            string lines = v.Reason + "\u0001" + v.Info;
            if (lines != _lines)
            {
                _lines = lines;
                LineBox.Children.Clear();
                foreach (var l in SettingsLook.Lines(v.Reason)) LineBox.Children.Add(Warn(l, "settings.why." + v.Id));
                foreach (var l in SettingsLook.Lines(v.Info)) LineBox.Children.Add(S.Words(l, 12, "LvBarInk2"));
                LineBox.Visibility = LineBox.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (old != null && !string.IsNullOrEmpty(v.Reason) && LineBox.Children[0] is FrameworkElement first) Announce(first);
            }
            double faded = v.Disabled ? .45 : 1;
            Name.Opacity = Help.Opacity = faded;
            Side.Opacity = v.Waiting ? 0 : v.Busy ? .6 : faded;
            Side.IsHitTestVisible = !v.Waiting;
            _bar.Visibility = v.Waiting && S._late ? Visibility.Visible : Visibility.Collapsed;
            Enable(!v.Disabled && !v.Waiting);
            Show(old);
            Speak(C ?? (DependencyObject)Root);                              // a row that only shows something speaks for itself
        }

        /// A switch, a choice or a field that asks for an administrator says so before it is touched, as a button does.
        void Shielded(bool on)
        {
            _shield = on;
            if (on && _mark == null)
            {
                _mark = S.Glyph(SettingsSurface.Shield, 12, "LvBarInk2");
                _mark.Margin = new Thickness(0, 0, 6, 0);
                AutomationProperties.SetAutomationId(_mark, "settings.shield." + V.Id);
                _title.Children.Add(_mark);
            }
            if (_mark != null) _mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (Teller is { } c) AutomationProperties.SetName(c, SettingsLook.Called(V.Label, on));
        }
        /// What a screen reader names the row by.
        protected virtual DependencyObject? Teller => C;

        protected void Speak(DependencyObject c)
        {
            AutomationProperties.SetHelpText(c, V.Help ?? "");
            AutomationProperties.SetItemStatus(c, SettingsLook.Status(V));
        }

        FrameworkElement Warn(string line, string id)
        {
            var g = new Grid { ColumnSpacing = 6 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var t = S.Words(line, 12, "LvBarWarn");
            var mark = S.Glyph("\uE7BA", 12, "LvBarWarn");
            mark.VerticalAlignment = VerticalAlignment.Top; mark.Margin = new Thickness(0, 2, 0, 0);
            Grid.SetColumn(t, 1);
            AutomationProperties.SetAutomationId(t, id);
            g.Children.Add(mark); g.Children.Add(t);
            return g;
        }

        /// Main control: the row's id, and its label as the name.
        protected T Main1<T>(T c) where T : Control { C = c; return Named(c, "settings.row." + V.Id, V.Label); }

        protected TextBlock ValueText(double size = 13, string ink = "LvBarInk")
        {
            var t = S.Words("", size, ink);
            AutomationProperties.SetAutomationId(t, "settings.value." + V.Id);
            return t;
        }

        protected abstract void Show(RowView? old);
        protected virtual void Enable(bool on) { if (C != null && C.IsEnabled != on) C.IsEnabled = on; }
        public virtual void Focus() => C?.Focus(FocusState.Programmatic);
        public virtual void Late() { if (V.Waiting) _bar.Visibility = Visibility.Visible; }
        public virtual void Sized() { }
        /// Esc: true = it closed something of its own.
        public virtual bool Escape() => false;
        /// Up or Down while <paramref name="focused"/> has the keyboard: true = the row used it.
        public virtual bool Key(VirtualKey k, DependencyObject? focused) => false;
        public virtual void Gone() { }

        protected void Change(Val v) { string id = V.Id; SettingsDesk.Do(m => m.Change(id, v)); }
        protected void Press(string? action = null, string? item = null) { string id = V.Id; SettingsDesk.Do(m => m.Press(id, action, item)); }
    }

    sealed class StatusCtl : RowCtl
    {
        readonly TextBlock _t;
        LauncherGrid? _used;
        Border? _fill;
        UsedBar? _share;
        public StatusCtl(SettingsSurface s, RowView v) : base(s, v)
        {
            _t = ValueText();
            _t.MaxWidth = 340; _t.TextAlignment = TextAlignment.Right;
            Side.Children.Add(_t);
        }
        protected override void Show(RowView? old)
        {
            _t.Text = V.Value.ToString();
            _t.Foreground = S.B(ToneInk(V.Tone));
            if (old != null && old.Value != V.Value && V.Tone is Tone.Warn or Tone.Bad) Announce(_t);
            Used(V.Data as UsedBar);
        }

        /// How much of it is used: a 6 px pill under the words, never moving.
        void Used(UsedBar? u)
        {
            if (_share == u) return;
            _share = u;
            if (_used != null) _used.Visibility = u != null ? Visibility.Visible : Visibility.Collapsed;
            if (u == null) return;
            if (_used == null)
            {
                _used = new LauncherGrid(AutomationControlType.ProgressBar) { Height = 6, MaxWidth = 420, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 6, 0, 2), Background = S.B("LvBarFillOn") };
                _used.ColumnDefinitions.Add(new ColumnDefinition()); _used.ColumnDefinitions.Add(new ColumnDefinition());
                _fill = new Border { CornerRadius = new CornerRadius(3) };
                _used.Children.Add(_fill);
                Text.Children.Add(_used);
            }
            double share = Math.Clamp(u.Share, 0, 1);
            _used.ColumnDefinitions[0].Width = new GridLength(share, GridUnitType.Star);
            _used.ColumnDefinitions[1].Width = new GridLength(1 - share, GridUnitType.Star);
            _fill!.MinWidth = share > 0 ? 6 : 0;                               // a little is not nothing
            _fill.Background = S.B(u.Warn ? "LvBarWarn" : OwnedInk.AccentKey);
            Named(_used, "settings.used." + V.Id, SettingsLook.Used(u));
        }
    }

    sealed class NoteCtl : RowCtl
    {
        public NoteCtl(SettingsSurface s, RowView v, NoteRow n) : base(s, v)
        {
            Main.MinHeight = 0;
            Side.Visibility = Visibility.Collapsed;
            Name.FontSize = 12;
            Name.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        }
        protected override void Show(RowView? old)
        {
            var tone = V.Tone != Tone.None ? V.Tone : ((NoteRow)V.Def).Tone;
            Name.Foreground = S.B(ToneInk(tone));
            string words = V.Value.IsNone ? "" : V.Value.ToString();
            if (words.Length > 0 && string.IsNullOrEmpty(V.Label)) Name.Text = words;
        }
    }

    sealed class ToggleCtl : RowCtl
    {
        readonly Knob _knob;
        readonly ToggleButton _b;
        public ToggleCtl(SettingsSurface s, RowView v) : base(s, v, whole: true)
        {
            _knob = new Knob(s);
            Side.Children.Add(_knob.Track);
            _b = s.Pressable(Main, 8, () =>
            {
                _b!.IsChecked = V.Value.On;                                  // it moves when the model says so
                string id = V.Id;
                SettingsDesk.Do(m => { if (m.View.Page?.Row(id) is { } r) m.Change(id, !r.Value.On); });
            });
            Pressing(_b, .985);
            Stack.Children.Add(Main1(_b));
        }
        protected override void Show(RowView? old)
        {
            _b.IsChecked = V.Value.On;
            _knob.Set(V.Value.On);
        }
    }

    sealed class SegmentCtl : RowCtl
    {
        readonly Grid _line = new() { ColumnSpacing = 2 };
        readonly LauncherGrid _track = new(AutomationControlType.List);
        readonly List<ToggleButton> _btns = new();
        LauncherGrid? _spot;
        IReadOnlyList<Option> _options = Array.Empty<Option>();
        readonly bool _wide;
        static bool Wide(RowView v) => v.Options.Sum(o => o.Label.Length) > 34;
        public SegmentCtl(SettingsSurface s, RowView v) : base(s, v, Wide(v))
        {
            _wide = Wide(v);
            _track.CornerRadius = new CornerRadius(8);
            _track.Background = s.B("LvBarFillOn");
            _track.Padding = new Thickness(2);
            _track.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
            _track.Children.Add(_line);
            Named(_track, "settings.row." + v.Id, v.Label);
            Side.Children.Add(_track);
        }

        /// The accent as it is now: its brush is repainted in place, so the spot follows the hue by itself.
        void Spot()
        {
            if (_spot != null || V.Data is not AccentData) return;
            _spot = new LauncherGrid(AutomationControlType.Image) { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 12, 0), Background = S.B(OwnedInk.AccentKey), VerticalAlignment = VerticalAlignment.Center };
            Named(_spot, "settings.accent." + V.Id, "Mantle's accent now");
            Side.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); Side.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(_track, 1);
            Side.Children.Add(_spot);
        }
        protected override DependencyObject? Teller => _track;
        protected override void Enable(bool on) { foreach (var b in _btns) b.IsEnabled = on; }
        public override void Focus() => (_btns.FirstOrDefault(b => b.IsChecked == true) ?? _btns.FirstOrDefault())?.Focus(FocusState.Programmatic);
        protected override void Show(RowView? old)
        {
            Spot();
            if (!_options.SequenceEqual(V.Options))
            {
                bool had = S.Has(_line);
                _options = V.Options;
                _line.Children.Clear(); _line.ColumnDefinitions.Clear(); _btns.Clear();
                foreach (var o in _options)
                {
                    var t = new TextBlock { Text = o.Label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontFamily = Font("LvFontText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 5, 12, 6), TextTrimming = TextTrimming.CharacterEllipsis };
                    ToggleButton b = null!;
                    b = S.Pressable(t, 6, () =>
                    {
                        b.IsChecked = V.Value == o.Value;
                        if (V.Value != o.Value) Change(o.Value);
                    }, on: OwnedInk.AccentKey, onHover: OwnedInk.AccentKey, onInk: OwnedInk.AccentOnKey);
                    b.Height = 28;
                    if (o.Help != null || _wide) ToolTipService.SetToolTip(b, o.Help ?? o.Label);
                    Named(b, $"settings.opt.{V.Id}.{o.Value}", o.Label);
                    _line.ColumnDefinitions.Add(new ColumnDefinition { Width = _wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                    Grid.SetColumn(b, _btns.Count);
                    _btns.Add(b);
                    _line.Children.Add(b);
                }
                Enable(!V.Disabled && !V.Waiting);
                if (had) Focus();
            }
            for (int i = 0; i < _btns.Count; i++) _btns[i].IsChecked = _options[i].Value == V.Value;
            Speak(_track);
        }
    }

    /// A long choice: the button shows the value; pressing it opens the options under the row (no pop-up window to lose).
    sealed class DropCtl : RowCtl
    {
        readonly Button _b;
        readonly TextBlock _t;
        readonly LauncherStack _list = new(AutomationControlType.List) { Spacing = 2 };
        readonly ScrollViewer _view;
        readonly TextBlock _chev;
        readonly List<(Option Option, ToggleButton Button, TextBlock Tick)> _opts = new();
        bool _open;
        public DropCtl(SettingsSurface s, RowView v) : base(s, v)
        {
            _t = ValueText();
            _t.TextWrapping = TextWrapping.NoWrap; _t.TextTrimming = TextTrimming.CharacterEllipsis; _t.MaxWidth = 240;
            _chev = s.Glyph("\uE70D", 10);
            _b = s.Ring(new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _t, _chev } },
                Height = 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(14, 0, 12, 0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
            });
            s.Dress(_b, "LvBarFillOn", "LvBarInk", hover: "LvBarFillStrong");
            _b.Click += (_, _) => Open(!_open);
            Side.Children.Add(Main1(_b));
            Named(_list, "settings.options." + v.Id, v.Label);
            _view = new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false, MaxHeight = 336, Margin = new Thickness(16, 0, 16, 10), Padding = new Thickness(4), CornerRadius = new CornerRadius(8), Background = s.B("LvBarSunk"), Visibility = Visibility.Collapsed };
            _list.CharacterReceived += (_, e) => { Jump(e.Character); e.Handled = true; };   // not the search field's
            Stack.Children.Add(_view);
        }

        void Open(bool on)
        {
            if (on == _open || (on && V.Options.Count == 0)) return;
            _open = on;
            _chev.Text = on ? "\uE70E" : "\uE70D";
            if (!on)
            {
                if (S.Has(_list)) _b.Focus(FocusState.Keyboard);   // before the list goes: hiding it sends the focus to some other control
                _view.Visibility = Visibility.Collapsed;
                _list.Children.Clear(); _opts.Clear();
                return;
            }
            _view.Visibility = Visibility.Visible;
            Fill();
            _view.UpdateLayout();
            var at = _opts.FirstOrDefault(o => o.Option.Value == V.Value).Button ?? _opts[0].Button;
            at.Focus(FocusState.Keyboard);
            at.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = .5 });
        }

        void Fill()
        {
            _list.Children.Clear(); _opts.Clear();
            foreach (var o in V.Options)
            {
                var g = new Grid { MinHeight = 34, Padding = new Thickness(12, 5, 12, 6), ColumnSpacing = 10 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                words.Children.Add(S.Words(o.Label));
                if (!string.IsNullOrEmpty(o.Help)) words.Children.Add(S.Words(o.Help, 12, "LvBarInk2"));
                var tick = S.Glyph("\uE73E", 12, OwnedInk.AccentKey);
                Grid.SetColumn(tick, 1);
                g.Children.Add(words); g.Children.Add(tick);
                ToggleButton b = null!;
                b = S.Pressable(g, 6, () =>
                {
                    b.IsChecked = V.Value == o.Value;
                    bool other = V.Value != o.Value;
                    Open(false);
                    if (other) Change(o.Value);
                }, on: "LvBarFillOn");
                Named(b, $"settings.opt.{V.Id}.{o.Value}", o.Label);
                _opts.Add((o, b, tick));
                _list.Children.Add(b);
            }
            Ticks();
        }

        void Ticks()
        {
            foreach (var (o, b, tick) in _opts)
            {
                bool on = o.Value == V.Value;
                b.IsChecked = on;
                tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        protected override void Show(RowView? old)
        {
            _t.Text = SettingsLook.Chosen(V);
            AutomationProperties.SetFullDescription(_b, _t.Text);
            if (!_open) return;
            if (V.Disabled || V.Options.Count == 0) { Open(false); return; }
            if (_opts.Select(o => o.Option).SequenceEqual(V.Options)) { Ticks(); return; }
            bool had = S.Has(_list);
            Fill();
            if (had) (_opts.FirstOrDefault(o => o.Option.Value == V.Value).Button ?? _opts[0].Button).Focus(FocusState.Keyboard);
        }

        public override bool Escape()
        {
            if (!_open) return false;
            Open(false);
            return true;
        }

        int At(DependencyObject? f) => _opts.FindIndex(o => ReferenceEquals(o.Button, f));

        public override bool Key(VirtualKey k, DependencyObject? f)
        {
            if (!_open) return false;
            int i = At(f);
            if (i < 0) return false;
            Focus(i + (k == VirtualKey.Down ? 1 : -1));
            return true;
        }

        void Focus(int i)
        {
            if (i < 0 || i >= _opts.Count) return;
            _opts[i].Button.Focus(FocusState.Keyboard);
            _opts[i].Button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }

        /// A letter goes to the next option that starts with it (a list of time zones is long).
        void Jump(char c)
        {
            if (!char.IsLetterOrDigit(c)) return;
            int from = At(S.Focused());
            for (int n = 1; n <= _opts.Count; n++)
            {
                int i = (Math.Max(from, 0) + n) % _opts.Count;
                if (_opts[i].Option.Label.StartsWith(c.ToString(), StringComparison.CurrentCultureIgnoreCase)) { Focus(i); return; }
            }
        }
    }

    static Style? _sliderStyle;
    /// A 4 px track, the accent up to a 16 px thumb. The named parts are the Slider's own: it sizes HorizontalDecreaseRect
    /// and puts the thumb after it.
    internal static Style SliderStyle() => _sliderStyle ??= (Style)XamlReader.Load(
        "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
        "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>" +
        "<Grid x:Name='SliderContainer' Background='{ThemeResource LgFill0}' Height='32'><Grid x:Name='HorizontalTemplate' VerticalAlignment='Center'>" +
        "<Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>" +
        "<Rectangle x:Name='HorizontalTrackRect' Grid.ColumnSpan='3' Height='4' RadiusX='2' RadiusY='2' Fill='{TemplateBinding Background}'/>" +
        "<Rectangle x:Name='HorizontalDecreaseRect' Height='4' RadiusX='2' RadiusY='2' Fill='{TemplateBinding Foreground}'/>" +
        "<Thumb x:Name='HorizontalThumb' Grid.Column='1' Width='16' Height='16' Background='{TemplateBinding Foreground}'><Thumb.Template><ControlTemplate TargetType='Thumb'>" +
        "<Ellipse Fill='{TemplateBinding Background}'/></ControlTemplate></Thumb.Template></Thumb>" +
        "</Grid></Grid></ControlTemplate></Setter.Value></Setter></Style>");

    /// <summary>A slider follows the hand; the model hears of it once, on letting go, or all the way when it is live. An
    /// answer never moves it while it is held.</summary>
    sealed class SliderCtl : RowCtl
    {
        readonly SliderRow _d;
        readonly Slider _s;
        readonly TextBlock _t;
        bool _set, _held, _key, _dirty;
        public SliderCtl(SettingsSurface s, RowView v, SliderRow d) : base(s, v)
        {
            _d = d;
            double step = d.Step > 0 ? d.Step : 1;
            _set = true;
            _s = s.Ring(new Slider
            {
                Style = SliderStyle(), Minimum = d.Min, Maximum = d.Max, StepFrequency = step, SmallChange = step, LargeChange = Math.Max(step, (d.Max - d.Min) / 10),
                Width = 200, Height = 32, MinHeight = 0, IsThumbToolTipEnabled = false, Foreground = s.B(OwnedInk.AccentKey), Background = s.B("LvBarFillStrong"), VerticalAlignment = VerticalAlignment.Center,
            });
            _set = false;
            _t = ValueText();
            _t.MinWidth = 52; _t.TextAlignment = TextAlignment.Right; _t.TextWrapping = TextWrapping.NoWrap;
            Side.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Main1(_s), _t } });
            _s.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => { _held = true; Hold(true); }), true);
            _s.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => LetGo()), true);
            _s.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => LetGo()), true);
            _s.PreviewKeyDown += (_, e) => { if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Home or VirtualKey.End) _key = true; };
            _s.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, _) => { if (_key) { _key = false; Commit(); } }), true);
            _s.LostFocus += (_, _) => { if (_key) { _key = false; Commit(); } };
            _s.ValueChanged += (_, e) =>
            {
                Say(e.NewValue);
                if (_set) return;
                _dirty = true;
                if (_d.Live) Change(e.NewValue);
                else if (!_held && !_key) Commit();                          // a screen reader set it
            };
        }
        void Hold(bool on) { string id = V.Id; SettingsDesk.Do(m => m.Hold(id, on)); }
        void LetGo()
        {
            if (!_held) return;
            _held = false;
            if (_dirty && !_d.Live) Commit(); else { _dirty = false; Hold(false); }
        }
        void Commit()
        {
            if (!_dirty) return;
            _dirty = false;
            if (_d.Live) return;
            Change(_s.Value);
        }
        void Say(double x)
        {
            _t.Text = SettingsLook.Words(_d, x);
            AutomationProperties.SetFullDescription(_s, _t.Text);
            foreach (var r in S._rows.Values) if (r is PreviewCtl p) p.Follow(V.Id, x);
        }
        protected override void Show(RowView? old)
        {
            if (_held || (_key && _dirty)) return;
            _set = true;
            if (V.Value.Number is { } n) _s.Value = n;
            _set = false;
            Say(_s.Value);
        }
    }

    /// <summary>A line of text. It is sent on Enter or by the Save button that shows while it differs; a field of a form
    /// (its change only keeps it) is sent as it is typed, because the form's own button does the work.</summary>
    sealed class TextCtl : RowCtl
    {
        readonly TextRow _d;
        readonly Control _box;
        readonly Button _save;
        readonly bool _form;
        bool _edited, _set;
        public TextCtl(SettingsSurface s, RowView v, TextRow d) : base(s, v)
        {
            _d = d;
            _form = d.Write is { Keeps: true };
            _save = s.Pill("Save", "settings.save." + v.Id);
            _save.Visibility = Visibility.Collapsed;
            _save.Click += (_, _) => { _box!.Focus(FocusState.Programmatic); Send(); };
            if (d.Secret)
            {
                var p = s.Ring(new PasswordBox { FontSize = 13, Height = 32, MinHeight = 0, MinWidth = 0, BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 6), CornerRadius = new CornerRadius(8), PlaceholderText = d.Placeholder ?? "", PasswordRevealMode = PasswordRevealMode.Peek });
                s.FieldKeys(p, "LvBarFillOn");
                p.PasswordChanged += (_, _) => Typed();
                _box = p;
            }
            else
            {
                var t = s.Box("settings.row." + v.Id, v.Label, d.Placeholder);
                t.TextChanging += (_, e) => { if (e.IsContentChanging) Typed(); };
                _box = t;
            }
            _box.Width = 240;
            _box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter && !e.KeyStatus.WasKeyDown) { e.Handled = true; Send(); } };
            Side.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Main1(_box), _save } });
        }
        string Now { get => _box is PasswordBox p ? p.Password : ((TextBox)_box).Text; }
        void Typed()
        {
            if (_set) return;
            _edited = Now != V.Value.Text;
            if (_form) { if (_edited) Change(Now); return; }
            _save.Visibility = _edited ? Visibility.Visible : Visibility.Collapsed;
        }
        void Send()
        {
            if (_form || !_edited) return;
            string t = Now;
            _edited = false;
            _save.Visibility = Visibility.Collapsed;
            Change(t);
        }
        protected override void Show(RowView? old)
        {
            string want = V.Value.IsNone ? "" : V.Value.ToString();
            if (old != null && V.Rev == old.Rev && (_edited || (_form && S.Has(_box)))) { if (Now == want) _edited = false; return; }
            _edited = false;
            _save.Visibility = Visibility.Collapsed;
            if (Now == want) return;
            _set = true;
            if (_box is PasswordBox p) p.Password = want;
            else { var t = (TextBox)_box; t.Text = want; t.SelectionStart = want.Length; }
            _set = false;
        }
        public override bool Escape()
        {
            if (!_edited || _form || !S.Has(_box)) return false;               // back to what it was
            var v = V;
            _edited = false;
            Show(null);
            return ReferenceEquals(v, V);
        }
    }

    sealed class NumberCtl : RowCtl
    {
        readonly NumberRow _d;
        readonly TextBox _box;
        readonly Button _less, _more;
        bool _set, _edited;
        double? _sent;                                                       // what the model was asked for and has not answered
        public NumberCtl(SettingsSurface s, RowView v, NumberRow d) : base(s, v)
        {
            _d = d;
            _box = s.Box("settings.row." + v.Id, v.Label, null);
            _box.Width = 72; _box.TextAlignment = TextAlignment.Center;
            _box.InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } };
            _box.TextChanging += (_, e) => { if (e.IsContentChanging && !_set) _edited = true; };
            _box.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; Send(); } };
            _box.LostFocus += (_, _) => Send();
            _less = s.IconButton("\uE738", 28, 12, "Less", "settings.less." + v.Id, fill: "LvBarFillOn");
            _more = s.IconButton("\uE710", 28, 12, "More", "settings.more-of." + v.Id, fill: "LvBarFillOn");
            AutomationProperties.SetName(_less, v.Label + ": less");
            AutomationProperties.SetName(_more, v.Label + ": more");
            _less.Click += (_, _) => Step(-1);
            _more.Click += (_, _) => Step(1);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _less, Main1(_box), _more } };
            if (!string.IsNullOrEmpty(d.Unit)) line.Children.Add(s.Words(d.Unit.Trim(), 12, "LvBarInk2"));
            Side.Children.Add(line);
        }
        protected override void Enable(bool on)
        {
            base.Enable(on);
            _less.IsEnabled = on && (_d.Min is not { } lo || V.Value.IsNone || V.Value.Number > lo);
            _more.IsEnabled = on && (_d.Max is not { } hi || V.Value.IsNone || V.Value.Number < hi);
            _less.Opacity = _less.IsEnabled ? 1 : .45; _more.Opacity = _more.IsEnabled ? 1 : .45;
        }
        void Step(int by)
        {
            double at = _edited && double.TryParse(_box.Text, out var typed) ? typed : _sent ?? V.Value.Number ?? _d.Min ?? 0;
            double to = Math.Clamp(Math.Round(at + by * _d.Step, 6), _d.Min ?? double.MinValue, _d.Max ?? double.MaxValue);
            _edited = false;
            if (to != at || V.Value.Number != to) { _sent = to; Change(to); }
        }
        void Send()
        {
            if (!_edited) return;
            _edited = false;
            string t = _box.Text.Trim();
            // words that are no number go as they are: the model springs it back and says why
            if (double.TryParse(t, out var n)) { _sent = n; Change(n); } else Change(t);
            // the press that took the keyboard away from the field comes next: + and - go on from what was typed
        }
        protected override void Show(RowView? old)
        {
            _sent = null;
            if (old != null && V.Rev == old.Rev && _edited) return;
            _edited = false;
            string want = V.Value.IsNone ? "" : V.Value.ToString();
            if (_box.Text == want) return;
            _set = true;
            _box.Text = want;
            _box.SelectionStart = want.Length;
            _set = false;
        }
        public override bool Key(VirtualKey k, DependencyObject? f)
        {
            if (!ReferenceEquals(f, _box)) return false;
            Step(k == VirtualKey.Up ? 1 : -1);
            return true;
        }
    }

    sealed class ButtonCtl : RowCtl
    {
        (string, Tone, bool, bool)? _is;
        public ButtonCtl(SettingsSurface s, RowView v) : base(s, v) { }
        protected override bool OwnShield => true;
        protected override void Show(RowView? old)
        {
            var d = (ButtonRow)V.Def;
            var now = (V.Text ?? d.Text, d.Tone, V.Asking, V.Shield);
            if (_is == now) return;
            bool had = C != null && S.Has(C);
            _is = now;
            Side.Children.Clear();
            var b = S.Pill(now.Item1, "settings.row." + V.Id, now.Tone, now.Shield, now.Asking, glyph: d.Windows != null ? "\uE8A7" : null);
            AutomationProperties.SetName(b, SettingsLook.Called(string.IsNullOrEmpty(V.Label) || V.Label == now.Item1 ? now.Item1 : $"{V.Label}: {now.Item1}", now.Shield));
            b.Click += (_, _) => Press();
            C = b;
            b.IsEnabled = !V.Disabled && !V.Waiting;
            Side.Children.Add(b);
            if (had) { b.UpdateLayout(); b.Focus(FocusState.Programmatic); }
        }
    }

    sealed class FolderCtl : RowCtl
    {
        readonly TextBlock _t, _why;
        readonly FolderRow _d;
        bool _open;
        public FolderCtl(SettingsSurface s, RowView v, FolderRow d) : base(s, v)
        {
            _d = d;
            _t = ValueText(12, "LvBarInk2");
            _why = s.Words("", 12, "LvBarWarn");
            _why.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(_why, "settings.why." + v.Id);
            Text.Children.Insert(2, _t);
            Text.Children.Add(_why);
            var b = Main1(s.Pill("Choose\u2026", "", glyph: null));
            b.Click += async (_, _) =>
            {
                if (_open) return;
                _open = true;
                try
                {
                    if (S._ctx.Test) { Why(SettingsFeature.NoDialogInTest); return; }
                    var p = await Pick(V.Label, V.Value.IsNone ? null : V.Value.Text);
                    Why(p.Reason);
                    if (p.Path is { Length: > 0 } f) Change(f);
                }
                catch (Exception e) { Why("the folder dialog did not open: " + PlatformWords.Why(e)); }
                finally { _open = false; }
            };
            Side.Children.Add(b);
        }
        void Why(string? w)
        {
            SettingsSurface.Text(_why, w);
            if (!string.IsNullOrEmpty(w)) Announce(_why);
        }
        protected override void Show(RowView? old)
        {
            _t.Text = V.Value.IsNone || V.Value.Text == "" ? _d.Empty : V.Value.ToString();
            AutomationProperties.SetFullDescription(C!, _t.Text);
        }
    }

    /// "Keep these display settings?": the words count down, two buttons answer.
    sealed class KeepCtl : RowCtl
    {
        readonly TextBlock _t;
        readonly Button _keep, _back;
        public KeepCtl(SettingsSurface s, RowView v, KeepRow k) : base(s, v)
        {
            _t = ValueText(12, "LvBarInk2");
            _keep = s.Pill(k.KeepText, "settings.keep." + v.Id);
            _back = s.Pill(k.BackText, "settings.back." + v.Id);
            _keep.Click += (_, _) => Press("keep");
            _back.Click += (_, _) => Press("back");
            C = _keep;
            Side.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _t, _keep, _back } });
        }
        protected override void Enable(bool on) { _keep.IsEnabled = _back.IsEnabled = on; }
        protected override void Show(RowView? old)
        {
            _t.Text = V.Value.IsNone ? "" : V.Value.ToString();
            var see = V.KeepOrBack ? Visibility.Visible : Visibility.Collapsed;
            bool asks = V.KeepOrBack && old is not { KeepOrBack: true };
            _keep.Visibility = _back.Visibility = see;
            if (!asks) return;
            Announce(Name);
            Root.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }
    }
}
