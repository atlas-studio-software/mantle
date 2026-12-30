using System;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Player;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Player;

/// <summary>The transport: what plays, its buttons, the seek bar and the volume. Over a picture it lies on a dark plate and its ink is white in both themes.</summary>
internal sealed partial class PlayerWindow
{
    LauncherGrid _bar = null!;
    Border _barPlate = null!, _artBox = null!, _playDisc = null!;
    Grid _seekRow = null!, _names = null!, _left = null!;
    StackPanel _right = null!, _mid = null!, _keys = null!;
    Image _art = null!;
    FrameworkElement _artIcon = null!;
    TextBlock _npT = null!, _npS = null!, _t0 = null!, _t1 = null!, _speedT = null!;
    TaskButton _play = null!, _prev = null!, _next = null!, _shuf = null!, _rep = null!, _ccB = null!, _soundB = null!, _speedB = null!, _muteB = null!, _fullB = null!;
    PlayerSlider _seek = null!, _vol = null!;
    Border _tip = null!;
    TextBlock _tipT = null!;
    string _playIcon = "", _repIcon = "", _muteIcon = "", _fullIcon = "";

    void BuildBar()
    {
        _bar = new LauncherGrid(AutomationControlType.ToolBar) { ColumnSpacing = 16, Padding = new Thickness(16, 0, 16, 0) };
        TaskUi.Named(_bar, "Player controls", "player.transport");
        _barPlate = new Border { CornerRadius = new CornerRadius(12), Visibility = Visibility.Collapsed, BorderThickness = new Thickness(1), Background = _ui.B("PlOver"), BorderBrush = _ui.B("PlOverEdge"), Margin = new Thickness(-16, 0, -16, 0) };
        Grid.SetColumnSpan(_barPlate, 3);
        _bar.Children.Add(_barPlate);
        _bar.ColumnDefinitions.Add(Star(1)); _bar.ColumnDefinitions.Add(Star(2.2)); _bar.ColumnDefinitions.Add(Star(1));

        // left: the picture and the names
        _left = new Grid { ColumnSpacing = 12, VerticalAlignment = VerticalAlignment.Center };
        _left.ColumnDefinitions.Add(AutoCol()); _left.ColumnDefinitions.Add(Star(1));
        _art = new Image { Stretch = Stretch.UniformToFill };
        _artIcon = Icon(_tui, "music", 18, "LvBarInk3");
        _artBox = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(6), Background = _tui.B("LvBarFillStrong"), Child = new Grid { Children = { _artIcon, _art } } };
        AutomationProperties.SetAccessibilityView(_artBox, AccessibilityView.Raw);
        _names = new Grid { VerticalAlignment = VerticalAlignment.Center };
        _names.RowDefinitions.Add(AutoRow()); _names.RowDefinitions.Add(AutoRow());
        _npT = _tui.T("", 13, semi: true); _npS = _tui.T("", 12, "LvBarInk2");
        foreach (var t in new[] { _npT, _npS }) { t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; }
        AutomationProperties.SetAutomationId(_npT, "player.now.title"); AutomationProperties.SetAutomationId(_npS, "player.now.sub");
        _names.Children.Add(_npT); _names.Children.Add(TaskUi.At(_npS, 1));
        _left.Children.Add(_artBox); _left.Children.Add(TaskUi.At(_names, 0, 1));
        _bar.Children.Add(_left);

        // middle: the buttons over the seek bar
        _keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        _shuf = IconButton(_tui, "shuffle", _m.ShuffleTitle, "player.shuffle", () => _m.ToggleShuffle()); _shuf.Checked = false;
        _prev = IconButton(_tui, "prev", "Previous (Shift+P)", "player.previous", _m.Previous, 36);
        _play = new TaskButton(_tui, 21) { Width = 42, Height = 42, Act = () => _m.PlayPause(), VerticalAlignment = VerticalAlignment.Center };
        _playDisc = new Border { CornerRadius = new CornerRadius(21), Background = _tui.B("LvBarInk") };
        _play.Plate.Child = _playDisc;
        TaskUi.Named(_play, _m.PlayName, "player.play", _m.PlayTitle);
        _next = IconButton(_tui, "next", "Next (Shift+N)", "player.next", () => _m.Next(), 36);
        _rep = IconButton(_tui, "repeat", _m.RepeatTitle, "player.repeat", () => _m.StepRepeat()); _rep.Checked = false;
        foreach (var b in new[] { _shuf, _prev, _play, _next, _rep }) _keys.Children.Add(b);
        _seekRow = new Grid { ColumnSpacing = 8 };
        _seekRow.ColumnDefinitions.Add(AutoCol()); _seekRow.ColumnDefinitions.Add(Star(1)); _seekRow.ColumnDefinitions.Add(AutoCol());
        _t0 = _tui.T("0:00", 11.5, "LvBarInk2"); _t1 = _tui.T("0:00", 11.5, "LvBarInk2");
        _t0.MinWidth = _t1.MinWidth = 38; _t0.TextAlignment = TextAlignment.Right; _t0.VerticalAlignment = _t1.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_t0, "player.position"); AutomationProperties.SetAutomationId(_t1, "player.duration");
        _seek = new PlayerSlider(_tui) { Down = _m.SeekDrag, Move = _m.SeekDrag, Up = _m.SeekDrop, Lost = _m.SeekCancel, SetTo = f => { _m.SeekDrag(f); _m.SeekDrop(); }, Hover = SeekTip };
        TaskUi.Named(_seek, "Seek", "player.seek");
        _seekRow.Children.Add(_t0); _seekRow.Children.Add(TaskUi.At(_seek, 0, 1)); _seekRow.Children.Add(TaskUi.At(_t1, 0, 2));
        _mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { _keys, _seekRow } };
        _bar.Children.Add(TaskUi.At(_mid, 0, 1));

        // right: tracks, speed, volume, full screen
        _right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _ccB = IconButton(_tui, "cc", _m.SubtitlesTitle, "player.subtitles", () => _m.ToggleMenu(PlayerMenuKind.Subtitles)); _ccB.Opened = () => _m.Menu?.Kind == PlayerMenuKind.Subtitles; _ccB.Checked = false;
        _soundB = IconButton(_tui, "music", _m.SoundTitle, "player.sound", () => _m.ToggleMenu(PlayerMenuKind.Sound)); _soundB.Opened = () => _m.Menu?.Kind == PlayerMenuKind.Sound;
        _speedB = new TaskButton(_tui) { Height = 32, MinWidth = 40, Act = () => _m.ToggleMenu(PlayerMenuKind.Speed), Opened = () => _m.Menu?.Kind == PlayerMenuKind.Speed, VerticalAlignment = VerticalAlignment.Center };
        _speedT = _tui.T("", 12.5); _speedT.HorizontalAlignment = HorizontalAlignment.Center; _speedT.VerticalAlignment = VerticalAlignment.Center; _speedT.Margin = new Thickness(6, 0, 6, 0);
        _speedB.Plate.Child = _speedT;
        TaskUi.Named(_speedB, "Speed (< and >)", "player.speed", "Speed (< and >)");
        _muteB = IconButton(_tui, "high", _m.MuteTitle, "player.mute", _m.ToggleMute);
        _vol = new PlayerSlider(_tui) { Width = 92, Max = 100, Down = _m.SetVolume, Move = _m.SetVolume, SetTo = _m.SetVolume, VerticalAlignment = VerticalAlignment.Center };
        TaskUi.Named(_vol, "Volume", "player.volume");
        var volBox = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Background = _ui.B(""), Children = { _muteB, _vol } };
        volBox.PointerWheelChanged += (_, e) => { e.Handled = true; int d = e.GetCurrentPoint(null).Properties.MouseWheelDelta; if (d != 0) _m.Wheel(Math.Sign(d)); };
        _fullB = IconButton(_tui, "full", _m.FullTitle, "player.full", () => _m.SetFull(!_m.Full));
        foreach (var e in new UIElement[] { _ccB, _soundB, _speedB, volBox, _fullB }) _right.Children.Add(e);
        _bar.Children.Add(TaskUi.At(_right, 0, 2));

        Grid.SetColumnSpan(_bar, 2);
        _body.Children.Add(TaskUi.At(_bar, 2));

        _tipT = _ui.T("", 12);
        AutomationProperties.SetAutomationId(_tipT, "player.seek.tip");
        _tip = new Border { Background = _ui.B("LvBarFillStrong"), BorderBrush = _ui.B("LvBarHair"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 3), Child = _tipT, IsHitTestVisible = false, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAccessibilityView(_tip, AccessibilityView.Raw);
        _body.Children.Add(_tip);
        Grid.SetRowSpan(_tip, 3); Grid.SetColumnSpan(_tip, 2);
    }

    void SeekTip(double? share, double x)
    {
        string? words = share is { } f ? _m.PreviewText(f) : null;
        Vis(_tip, words != null);
        if (words == null) return;
        Put(_tipT, words);
        var at = _seek.TransformToVisual(_body).TransformPoint(new(x, 0));
        double w = _tip.ActualWidth > 0 ? _tip.ActualWidth : 44;
        _tip.Margin = new Thickness(Math.Clamp(at.X - w / 2, 4, Math.Max(4, _body.ActualWidth - w - 4)), Math.Max(0, at.Y - 28), 0, 0);
    }

    /// What the buttons right of the seek bar need: four of 32, the speed (up to "1.75x"), the volume's 92, and the gaps.
    const double RightW = 290;

    /// The transport's place and which of its parts there is room for.
    void LayBar(bool over)
    {
        bool mini = _m.Mini, sound = mini && !over;
        Grid.SetRow(_bar, over ? 1 : 2);
        _bar.VerticalAlignment = over ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        _bar.Height = over ? (mini ? MiniBarH : BarH) : double.NaN;
        _bar.Margin = !over ? default : mini ? new Thickness(0) : new Thickness(24, 0, 24, 22);
        _barPlate.CornerRadius = new CornerRadius(mini ? 0 : 12);
        Vis(_barPlate, over);
        Vis(_right, !mini);
        Vis(_left, !over || !mini);
        Vis(_names, !_tight || sound);
        bool some = !mini && !_tight;
        Vis(_shuf, some); Vis(_rep, some);
        Vis(_t0, !(mini && over)); Vis(_t1, !(mini && over));
        Vis(_vol, !_narrow); Vis(_speedB, !_narrow); Vis(_soundB, !_narrow);
        var c = _bar.ColumnDefinitions;
        c[0].Width = mini && over ? new GridLength(0) : _tight && !mini ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        c[1].Width = new GridLength(mini ? 1.4 : 2.2, GridUnitType.Star);
        c[2].Width = mini ? new GridLength(0) : _narrow ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        c[2].MinWidth = mini || _narrow ? 0 : RightW;
        _bar.ColumnSpacing = mini && over ? 0 : 16;
        bool hidden = over && _m.ControlsHidden;
        _bar.Opacity = hidden ? 0 : 1; _bar.IsHitTestVisible = !hidden;
        _backB.Opacity = mini && hidden ? 0 : 1;
        _cue.Margin = new Thickness(24, 0, 24, over && !hidden ? (mini ? MiniBarH + 8 : BarH + 34) : 24);
        _cueT.FontSize = mini ? 14 : _m.Full ? 28 : 22;
    }

    /// One icon on a button, made again only when it is another one.
    void Swap(TaskButton b, ref string was, string icon)
    {
        if (was == icon) return;
        was = icon;
        b.Plate.Child = Icon(_tui, icon);
    }

    void DrawPlay()
    {
        string icon = (_m.ShowsPause ? "pause" : "play") + (_tui.Dark ? " d" : " l");
        if (icon == _playIcon) return;
        _playIcon = icon;
        _playDisc.Child = Icon(_tui, _m.ShowsPause ? "pause" : "play", 18, _tui.Dark ? "PlStage" : "PlOnStage");
    }

    void DrawBar(PlayerPart p)
    {
        if ((p & (PlayerPart.Now | PlayerPart.Transport | PlayerPart.Queue)) != 0)
        {
            var n = _m.NowShown;
            Put(_npT, n?.Title ?? PlayerModel.NothingPlaying); Put(_npS, n?.Sub);
            Vis(_npS, !string.IsNullOrEmpty(n?.Sub));
            Cover(_art, n?.Cover, 48);
            Vis(_artIcon, n?.Cover == null);
            DrawPlay();
            if (AutomationProperties.GetName(_play) != _m.PlayName) AutomationProperties.SetName(_play, _m.PlayName);
            if (ToolTipService.GetToolTip(_play) as string != _m.PlayTitle) ToolTipService.SetToolTip(_play, _m.PlayTitle);
            _play.Off = _m.Items.Count == 0;
            _prev.Off = !_m.CanPrevious; _next.Off = !_m.CanNext;
            _shuf.Checked = _m.State.Shuffle; Say(_shuf, _m.ShuffleTitle);
            bool rep = _m.State.Repeat != RepeatMode.Off;
            _rep.Checked = rep; Say(_rep, _m.RepeatTitle); Swap(_rep, ref _repIcon, _m.State.Repeat == RepeatMode.One ? "repeat1" : "repeat");
            _ccB.Off = !_m.CanSubtitles; _ccB.Checked = _m.SubtitlesOn; Say(_ccB, _m.SubtitlesTitle);
            _soundB.Off = !_m.CanSound; Say(_soundB, _m.SoundTitle);
            Put(_speedT, _m.SpeedText);
            Swap(_muteB, ref _muteIcon, _m.VolumeIcon); Say(_muteB, _m.MuteTitle);
            _vol.Value = _m.ShownVolume; AutomationProperties.SetHelpText(_vol, _m.VolumeText);
            _fullB.Off = !_m.CanFull;
            _seek.IsEnabled = _m.CanSeek;
        }
        if ((p & PlayerPart.Window) != 0) { Swap(_fullB, ref _fullIcon, _m.Full ? "unfull" : "full"); Say(_fullB, _m.FullTitle); }
        if ((p & (PlayerPart.Position | PlayerPart.Now | PlayerPart.Transport)) != 0)
        {
            Put(_t0, _m.PositionText); Put(_t1, _m.DurationText);
            _seek.Value = _m.Fraction;
            if (AutomationProperties.GetHelpText(_seek) != _m.PositionName) AutomationProperties.SetHelpText(_seek, _m.PositionName);
        }
    }

    // ---- subtitles ----

    DispatcherQueueTimer? _subT;
    /// One shot at the moment the line changes; nothing ticks while paused, unseen or without subtitles.
    void SubtitleClock()
    {
        _subT?.Stop();
        if (_minimized || Closing || !_m.Playing || _m.SubtitleNext is not { } at) return;
        double ms = (at - _m.Position) / Math.Max(0.1, _m.State.Speed) * 1000;
        Again(ref _subT, Math.Clamp(ms, 15, 60_000), _engine.TellPlace);
    }
    void DrawSubtitle()
    {
        string line = _m.SubtitleLine ?? "";
        Vis(_cue, line.Length > 0 && IsVideo);
        Put(_cueT, line);
    }
}
