using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.App.Surfaces.Bar.Media;
using Mantle.Core.Features.Osd;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Osd;

// The apps in the open pop-up (osd.js renderApps, appRow, stateBlock). Which rows there are, what they say and when Windows
// is asked is OsdApps' (Mantle.Core); this draws it. One element per row object, kept while the app is listed.
internal sealed partial class OsdSurface
{
    OsdApps _mix = null!;
    ScrollViewer _scroll = null!;
    readonly Dictionary<OsdAppRow, AppView> _views = new();
    StackPanel? _block;

    void BuildApps()
    {
        _mix = new OsdApps(AskAsync, new UiClock(_ctx.Dispatcher), Listed, r => { if (_views.TryGetValue(r, out var v)) v.Paint(); }, Hold);
        _apps = new StackPanel();
        AutomationProperties.SetAutomationId(_apps, "apps");
        _scroll = new ScrollViewer { Content = _apps, MaxHeight = 336, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false };
        // over the list the wheel scrolls it, also when all of it fits: never the level
        _scroll.AddHandler(UIElement.PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) => e.Handled = true), true);
    }

    async Task<JsonObject> AskAsync(string name, JsonObject args)
    {
        var r = await _ctx.CallAsync(name, args);
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && JsonNode.Parse(r.Result.GetRawText()) is JsonObject o) return o;
        return new JsonObject { ["ok"] = false, ["reason"] = r.Error ?? name + " gave no answer" };
    }

    /// Which rows there are changed, or the words in their place.
    void Listed()
    {
        _apps.Children.Clear();
        _block = null;
        foreach (var gone in new List<OsdAppRow>(_views.Keys)) if (!Has(gone)) _views.Remove(gone);
        for (int i = 0; i < _mix.Rows.Count; i++)
        {
            var row = _mix.Rows[i];
            if (!_views.TryGetValue(row, out var v)) _views[row] = v = new AppView(this, row);
            v.First = i == 0;
            v.Paint();
            _apps.Children.Add(v.Root);
        }
        if (_mix.Block is { } b) _apps.Children.Add(_block = StateBlock(b.Title, b.Text, b.Bad));
        PaintDevice();
        if (_ctx.Test && _open) _ctx.Log.Line(_mix.Block is { } said ? "app volumes: " + said.Title : "app volumes: " + _mix.Rows.Count.ToString(CultureInfo.InvariantCulture) + " listed");
    }

    bool Has(OsdAppRow r) { foreach (var x in _mix.Rows) if (ReferenceEquals(x, r)) return true; return false; }

    void PaintDevice()
    {
        string d = _mix.Device;
        if (_dev.Text == d) return;
        _dev.Text = d;
        if (_devTip == null) return;
        _devTip.Content = d.Length == 0 ? null : "Playing on " + d;
        ToolTipService.SetToolTip(_devBox, d.Length == 0 ? null : _devTip);
    }

    ToolTip? _devTip;   // one for as long as the window lives: only its words change

    /// --test: the pointer coming to and leaving the speaker's name, its tooltip opening and closing, and which of Mantle's windows lie under the pointer then.
    void WatchTip()
    {
        _devBox.PointerEntered += (_, _) => _ctx.Log.Line("osd: pointer on the speaker's name, " + Under());
        _devBox.PointerExited += (_, _) => _ctx.Log.Line("osd: pointer left the speaker's name, " + Under());
        _devTip!.Opened += (_, _) => _ctx.Log.Line("osd: the speaker's tooltip opened, " + Under());
        _devTip.Closed += (_, _) => _ctx.Log.Line("osd: the speaker's tooltip closed, " + Under());
    }

    /// Where the pointer is and Mantle's visible windows there, topmost first: classes and places, never a title.
    static string Under()
    {
        FrameNative.GetCursorPos(out var p);
        var there = new List<string>();
        Win32.EnumWindows((h, _) =>
        {
            Win32.GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Environment.ProcessId && Win32.IsWindowVisible(h) && FrameNative.GetWindowRect(h, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
                there.Add(FormattableString.Invariant($"{Win32.ClassName(h)} {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}"));
            return true;
        }, IntPtr.Zero);
        return FormattableString.Invariant($"at {p.X},{p.Y} over ") + (there.Count > 0 ? string.Join(" | ", there) : "nothing of Mantle's");
    }

    /// Theme change: the same elements in the other theme's colours.
    void PaintApps()
    {
        foreach (var v in _views.Values) v.Paint();
        if (_block == null || _mix.Block is not { } b) return;
        int i = _apps.Children.IndexOf(_block);
        if (i >= 0) _apps.Children[i] = _block = StateBlock(b.Title, b.Text, b.Bad);
    }

    double Small => _dark ? 13 : 12.5;

    StackPanel StateBlock(string title, string text, bool bad)
    {
        var block = new Launcher.LauncherStack(AutomationControlType.Group) { Padding = new Thickness(2, 12, 2, 10) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 2) };
        if (bad) head.Children.Add(WarnGlyph());
        head.Children.Add(new TextBlock { Text = title, FontFamily = TextFont, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = B(bad ? "LgWarn" : "LgInk"), FontSize = Small });
        block.Children.Add(head);
        var words = new TextBlock { Text = Sentence(text), FontFamily = TextFont, TextWrapping = TextWrapping.Wrap, Foreground = B("LgInk2"), FontSize = Small, LineHeight = Small * 1.45 };
        AutomationProperties.SetAutomationId(words, "stateText");
        block.Children.Add(words);
        if (bad)
        {
            _retryFill.Color = C(_dark ? "LgCard" : "LgSunk");
            var again = Btn(new TextBlock { Text = "Try again", FontFamily = TextFont, Foreground = B("LgInk"), FontSize = Small }, double.NaN, "retry",
                () => { _fader.Poke(); _ = _mix.RetryAsync(); }, _ => { }, _retryFill, _moreOver, _morePress, _fill0);
            again.Padding = new Thickness(10, 0, 10, 0); again.Margin = new Thickness(0, 8, 0, 0); again.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(again, "Try again");
            block.Children.Add(again);
        }
        AutomationProperties.SetAutomationId(block, "state");
        AutomationProperties.SetName(block, title);
        return block;
    }
    readonly SolidColorBrush _retryFill = new();

    /// One app: icon | name and level number over the slider | mute, and a line of why under them.
    sealed class AppView
    {
        readonly OsdSurface _o;
        readonly OsdAppRow _r;
        public readonly Launcher.LauncherGrid Root = new(AutomationControlType.Group) { ColumnSpacing = 9, RowSpacing = 2, Padding = new Thickness(0, 6, 0, 6) };
        public bool First;
        readonly Border _tile = new() { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _letter = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        readonly TextBlock _name = new() { TextTrimming = TextTrimming.CharacterEllipsis };
        readonly Border _nameBox = new();   // its tooltip is on this, not on the bare words
        readonly Run _nameRun = new(), _stopped = new();
        readonly TextBlock _val = new() { HorizontalAlignment = HorizontalAlignment.Right };
        readonly OsdRange _level;
        readonly Button _mute;
        readonly Viewbox _muteBox = new() { Width = 16, Height = 16 };
        readonly SolidColorBrush _muteFill = new(), _muteOver = new(), _mutePress = new(), _muteEdge = new();
        readonly Grid _err = new() { ColumnSpacing = 6, Visibility = Visibility.Collapsed };
        readonly TextBlock _errText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        string? _icon, _iconBad, _muteDrawn;
        ImageSource? _pic;
        bool _overMute;

        public AppView(OsdSurface o, OsdAppRow r)
        {
            _o = o; _r = r;
            foreach (double w in new[] { 26.0, -1, 28 }) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            for (int i = 0; i < 3; i++) Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.Background = o._fill0;
            AutomationProperties.SetAutomationId(Root, "app:" + r.Key);

            Grid.SetRowSpan(_tile, 2);
            Root.Children.Add(_tile);

            var top = new Grid { ColumnSpacing = 8 };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _name.Inlines.Add(_nameRun); _name.Inlines.Add(_stopped);
            AutomationProperties.SetAutomationId(_name, "aname");
            AutomationProperties.SetAutomationId(_val, "aval");
            Grid.SetColumn(_val, 1);
            _nameBox.Background = o._fill0; _nameBox.Child = _name;
            top.Children.Add(_nameBox); top.Children.Add(_val);
            Grid.SetColumn(top, 1);
            Root.Children.Add(top);

            _level = new OsdRange(o._fill0) {
                Set = v => { o._fader.Poke(); o._mix.Level(r, v); },
                Held = on => { o._mix.Drag(r, on); o._fader.Poke(); },
            };
            AutomationProperties.SetAutomationId(_level, "alevel");
            Grid.SetColumn(_level, 1); Grid.SetRow(_level, 1);
            Root.Children.Add(_level);

            _mute = o.Btn(_muteBox, 28, "amute", () => { o._fader.Poke(); _ = o._mix.Mute(r); }, on => { _overMute = on; Paint(); }, _muteFill, _muteOver, _mutePress, _muteEdge);
            _mute.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_mute, 2); Grid.SetRowSpan(_mute, 2);
            Root.Children.Add(_mute);

            _err.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            _err.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _err.Children.Add(WarnGlyph());
            AutomationProperties.SetAutomationId(_errText, "aerr");
            Grid.SetColumn(_errText, 1);
            _err.Children.Add(_errText);
            Grid.SetRow(_err, 2); Grid.SetColumnSpan(_err, 3);
            Root.Children.Add(_err);

            Root.PointerEntered += (_, _) => r.Hover = true;
            Root.PointerExited += (_, _) => r.Hover = false;
        }

        public void Paint()
        {
            bool dark = _o._dark;
            var line = First ? new Thickness(0) : new Thickness(0, 1, 0, 0);
            if (Root.BorderThickness != line) Root.BorderThickness = line;
            Root.BorderBrush = _o.B(dark ? "LgDivider" : "LgSunk");

            PaintIcon();
            Say(_nameRun, _r.Name);
            Name(Root, _r.Name);
            Say(_stopped, _r.Active ? "" : "  ·  stopped");
            _name.FontFamily = _val.FontFamily = _errText.FontFamily = _letter.FontFamily = TextFont;
            _name.FontSize = _val.FontSize = _letter.FontSize = _o.Small;
            _name.Foreground = _o._inkT;
            _stopped.Foreground = _val.Foreground = _o._inkT2;
            Tip(_nameBox, _r.Tip);
            Say(_val, _r.Level.ToString(CultureInfo.InvariantCulture));

            _level.Value = _r.Level;
            _level.Ink(_o.B("LgTile"), _r.Muted ? _o.B("LgInk3") : _o.B("LgAcc"), _o.B(dark ? "LgInk" : "LgAccOn"), _o.B("LgEdgeOut"));
            Name(_level, "Volume for " + _r.Name);

            bool on = _r.Muted;
            string ink = dark ? (on || _overMute ? "LgInk" : "LgInk2") : on ? "LgAccOn" : "LgInk";
            string drawn = FormattableString.Invariant($"{ink}|{on}|{(on ? 0 : _r.Level)}");
            if (drawn != _muteDrawn) { _muteDrawn = drawn; _muteBox.Child = GlyphCanvas(OsdModel.VolumeGlyph(on ? 0 : _r.Level, on), ink); }
            _muteFill.Color = _o.C(on ? (dark ? "LgPress" : "LgAcc") : "LgFill0");
            _muteOver.Color = on ? _muteFill.Color : _o.C(dark ? "LgPress" : "LgHover");
            _mutePress.Color = on ? _muteFill.Color : _o.C(dark ? "LgCard" : "LgPress");
            _muteEdge.Color = _o.C(on && dark ? "LgEdgeOut" : "LgFill0");
            _mute.BorderThickness = new Thickness(on && dark ? 1 : 0);
            _mute.Opacity = _r.MutePending ? .6 : 1;
            Name(_mute, _r.MuteTip);
            Tip(_mute, _r.MuteTip);

            string why = _r.Error is { } e ? Sentence(e) : "";
            if (_errText.Text != why) _errText.Text = why;
            _errText.Foreground = _o._inkWarn;
            _err.Visibility = why.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void PaintIcon()
        {
            if (_r.Icon != _icon) { _icon = _r.Icon; _iconBad = null; _pic = null; if (_icon != null) _ = LoadAsync(_icon); }
            _tile.CornerRadius = new CornerRadius(_o.D("LgRCtl"));
            if (_pic != null)
            {
                if (_tile.Child is not Image) _tile.Child = new Image { Width = 24, Height = 24, Source = _pic };
                _tile.Background = null;
                Tip(_tile, _r.Name);
                return;
            }
            if (_letter.Text != _r.Letter) _letter.Text = _r.Letter;
            if (!ReferenceEquals(_tile.Child, _letter)) _tile.Child = _letter;
            _letter.Foreground = _o._inkT;
            _tile.Background = _o.B("LgTile");
            Tip(_tile, _iconBad ?? (_icon != null ? _r.Name : _r.NoIcon));
        }

        async Task LoadAsync(string src)
        {
            var got = await MediaPics.Load(src);
            if (_icon != src) return;
            _pic = got;
            if (got == null) _iconBad = "the icon did not load";
            PaintIcon();
        }

        static void Say(TextBlock t, string s) { if (t.Text != s) t.Text = s; }
        static void Say(Run t, string s) { if (t.Text != s) t.Text = s; }
        static void Name(DependencyObject e, string s) { if (AutomationProperties.GetName(e) != s) AutomationProperties.SetName(e, s); }
        static void Tip(DependencyObject e, string s) { if (ToolTipService.GetToolTip(e) as string != s) ToolTipService.SetToolTip(e, s); }
    }
}
