using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.BarShell;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Notifications;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App;

/// The More menu (lane native-r7-notif; bar.js buildMorePop, bar.css .pop .mprob / .hidtray / .item): "MANTLE", the
/// copy line of a test run, every chip in words (warn glyph, label, reason; the pip on "more" stands for them), the
/// "Tray icons not shown" line when the tray cannot be read, the icons Windows keeps in its hidden flyout (dimmed,
/// never clicked, the reason said under them) with the taskbar settings link, then Settings (Windows'), Mantle Settings
/// (Win+I), Restore Windows taskbar, Restart Mantle and Quit Mantle (behind a second click that lapses after 4 s). Built
/// afresh on every open. A theme change while it is open repaints the SAME elements in place (MoreTheme): nothing is
/// rebuilt or asked again. In --test every item is a dry run (logged, nothing opened, restored or quit) except Mantle
/// Settings, which opens Mantle's own Settings island (in a test run it is never activated). It replaces the
/// MANTLE_TEST_POPUPS stand-in only when that variable is unset. Ids: more.panel, more.head, more.who,
/// more.prob.&lt;key&gt;, more.hidden, more.hidwhy, more.taskbar, more.settings, more.mantle-settings, more.restore,
/// more.restart, more.quit.
public sealed partial class BarWindow
{
    const double MoreMin = 210, MoreMax = 340;
    Grid? _more;
    DispatcherTimerLite? _quitArm;

    /// A text of the open More list and how it is painted: its token (the hidden row's "why" turns LgWarn after a click),
    /// its size in dark and in light, and its line height (0: none). MoreTheme repaints these in place.
    sealed class MoreInk { public TextBlock T = null!; public string Key = ""; public double Dark, Light, Lh; }
    /// One .item row of the open More list: its label, its kbd (or none), and the padding it was given (null: the theme's).
    sealed class MoreRow { public Button B = null!; public TextBlock Text = null!; public TextBlock? Kbd; public Thickness? Pad; }
    readonly System.Collections.Generic.List<MoreInk> _moreInks = new();
    readonly System.Collections.Generic.List<MoreRow> _moreRows = new();
    StackPanel? _moreHidden;

    void StartMore()
    {
        if (Popups == null || Host.Env("MANTLE_TEST_POPUPS") == "1" && Host.Args.Kind != Mantle.Core.RunKind.Live) return;   // the framework's stand-in keeps "more"
        var popups = Popups;
        MoreBtn.Click += (_, _) => OpenMore();
        popups.Anchor(MoreBtn);
    }

    void OpenMore()
    {
        if (Popups == null) return;
        _popAnchor = MoreBtn;
        bool closing = Popups.OpenKey == "more";
        if (!closing) BuildMore();
        var body = _more!;
        var (w, h) = closing ? (MoreMin, 200.0) : MeasureMore();
        Popups.Toggle(new PopupKind("more", "More", w, h, Focusable: false, Instant: false, Away: true, () => body), MoreBtn);
        if (Popups.OpenKey == "more") Host.Log.Line($"more: the menu opened ({_chips.List(_shellState).Count} problem(s), {_trayHidden.Count} hidden tray icon(s))");
    }

    (double W, double H) MeasureMore()
    {
        _more!.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = Math.Clamp(Math.Ceiling(_more.DesiredSize.Width) + 2, MoreMin, MoreMax);
        _more.Width = w - 2;
        _more.Measure(new Windows.Foundation.Size(w - 2, double.PositiveInfinity));
        return (w, Math.Min(Math.Ceiling(_more.DesiredSize.Height) + 2, 640));
    }

    void ResizeMore() { if (_more != null && Popups?.OpenKey == "more") { var (w, h) = MeasureMore(); Popups.Resize("more", h, w); } }

    void BuildMore()
    {
        bool dark = _dark, test = Host.Args.Test;
        double fs = dark ? 13 : 12.5;
        _moreInks.Clear(); _moreRows.Clear(); _moreHidden = null;   // what this open paints, for MoreTheme
        var root = new Grid { RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light, MaxWidth = MoreMax - 2 };
        BarLook.Uia(root, "more.panel", "More");
        var s = new StackPanel { Padding = new Thickness(12, 11, 12, 11) };
        root.Children.Add(s);
        // a text in its token, its size per theme (dark, light) and its line height (0: none), kept for MoreTheme
        MoreInk Txt(string t, string ink, double sizeDark, double sizeLight, double lh, string? id = null)
        {
            var x = new TextBlock { Text = t, FontFamily = BarLook.Font, TextWrapping = TextWrapping.Wrap, MaxWidth = MoreMax - 2 - 24 };
            var i = new MoreInk { T = x, Key = ink, Dark = sizeDark, Light = sizeLight, Lh = lh };
            PaintMoreInk(i, dark);
            _moreInks.Add(i);
            if (id != null) BarLook.Uia(x, id, t);
            return i;
        }
        var h3 = Txt("MANTLE", "LgInk3", 11, 12.5, 0, "more.head").T;
        h3.FontWeight = FontWeights.SemiBold; h3.CharacterSpacing = 40; h3.Margin = new Thickness(0, 0, 0, 8);
        s.Children.Add(h3);
        if (test) {
            var who = Txt("Test copy: it changes nothing on this PC", "LgInk3", 13, 12.5, 1.45, "more.who").T;
            who.Margin = new Thickness(0, -4, 0, 8);
            s.Children.Add(who);
        }
        // problems first: each chip as a warn glyph and its label, the reason under it in quiet ink
        var probs = _chips.List(_shellState);
        if (_chips.TrayUnavailable is { } tu) probs.Add(new Mantle.Core.Features.BarShell.Chip("tray", "Tray icons not shown", tu, ""));
        foreach (var c in probs) {
            bool warn = c.Tone == "warn";
            var line = new Grid { ColumnSpacing = 7, Margin = new Thickness(0, 0, 0, 9) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ico = new Viewbox { Width = 14, Height = 14, Margin = new Thickness(0, 1, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                Child = BarLook.Glyph(new[] { "M8 2.4 14 13H2z", "M8 6.4v3.1", "M8 11.3h.01" }, 16, 1.3, warn ? "LgWarn" : "LgInk3") };
            line.Children.Add(ico);
            var tx = new StackPanel();
            var lb = Txt(c.Label, warn ? "LgWarn" : "LgInk", 13, 12.5, 1.35).T;
            var rs = Txt(c.Reason, "LgInk3", 13, 12.5, 1.4).T; rs.Margin = new Thickness(0, 1, 0, 0);
            tx.Children.Add(lb); tx.Children.Add(rs);
            Grid.SetColumn(tx, 1); line.Children.Add(tx);
            BarLook.Uia(line, "more.prob." + c.Key, c.Label);
            AutomationProperties.SetHelpText(line, (warn ? "warn: " : "") + c.Reason);
            s.Children.Add(line);
        }
        // the icons Windows keeps in its hidden flyout: listed dimmed, never clicked; a click says why under the row
        if (_trayHidden.Count > 0) {
            var hh = Txt("Hidden tray icons", "LgInk2", 13, 12.5, 0).T; hh.Margin = new Thickness(0, 2, 0, 3);
            s.Children.Add(hh);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(-4, 0, -4, 3) };
            BarLook.Uia(row, "more.hidden", "Hidden tray icons");
            var whyInk = Txt("Windows hides these, so Mantle can't click them. Turn one on in taskbar settings to use it here.", "LgInk3", 13, 12.5, 1.45, "more.hidwhy");
            var why = whyInk.T; why.Margin = new Thickness(0, 0, 0, 9);
            // a click says why under the row, in warn ink; the key is kept so a theme change keeps it warn
            foreach (var it in _trayHidden.ToList())
                row.Children.Add(TrayButton(it, reason => { why.Text = reason; whyInk.Key = "LgWarn"; PaintMoreInk(whyInk, _dark); AutomationProperties.SetName(why, reason); ResizeMore(); }));
            s.Children.Add(row); s.Children.Add(why);
            _moreHidden = row;
            var tbs = MoreItem("more.taskbar", "Open taskbar settings", null, false, fs, new Thickness(7, 5, 7, 5));
            tbs.HorizontalAlignment = HorizontalAlignment.Left; tbs.Margin = new Thickness(0, -4, 0, 8);
            ToolTipService.SetToolTip(tbs, "Settings › Personalization › Taskbar › Other system tray icons");
            tbs.Click += (_, _) => { Popups?.Close("taskbar settings was chosen"); OpenUri("ms-settings:taskbar", "taskbar settings"); };
            s.Children.Add(tbs);
        }
        var set = MoreItem("more.settings", "Settings", null, false, fs);
        ToolTipService.SetToolTip(set, "Open Windows Settings");
        set.Click += (_, _) => { Popups?.Close("Settings was chosen"); OpenUri("ms-settings:", "Settings"); };
        s.Children.Add(set);
        // Mantle Settings through settings.open (SettingsFeature.Open), the road the desktop menu and the calendar take; a
        // window that is already up is reused. The Win+I hint sits here because on native Win+I opens Mantle Settings
        // (SettingsFeature claims it). When the settings feature is off or unhealthy, Win+I goes back to Windows' own
        // Settings and this static hint is then wrong for that while.
        var mset = MoreItem("more.mantle-settings", "Mantle Settings", "Win+I", false, fs);
        ToolTipService.SetToolTip(mset, "Open Mantle Settings");
        mset.Click += (_, _) => {
            Popups?.Close("Mantle Settings was chosen");
            _ = Ask("settings.open", new JsonObject { ["via"] = "the bar's More menu" }, "settings", "Settings did not open");
        };
        s.Children.Add(mset);
        var restore = MoreItem("more.restore", "Restore Windows taskbar", null, false, fs);
        ToolTipService.SetToolTip(restore, "Bring back Windows' own taskbar in place of this bar");
        restore.Click += async (_, _) => {
            if (test) { Host.Log.Line("more: dry run (--test): would restore Windows' taskbar; nothing was changed"); Popups?.Close("Restore was chosen"); return; }
            restore.IsEnabled = false;
            string? why = _r7Link == null ? BarAnswer.NoRoad : BarAnswer.Failure(await _r7Link.CallAsync("shell.restore"));
            if (why == null) { Popups?.Close("Restore was chosen"); return; }
            restore.IsEnabled = true; Arm(restore, "Could not restore: " + why);
        };
        s.Children.Add(restore);
        var restart = MoreItem("more.restart", "Restart Mantle", null, false, fs);
        restart.Click += async (_, _) => {
            // The same clean quit as Quit, then Mantle comes back by itself; no second click, since it leaves nobody without
            // a bar. When the way back cannot be arranged, Mantle keeps running and the item says why (BAR-581).
            if (test) { Host.Log.Line("more: dry run (--test): would restart Mantle; nothing was closed"); Popups?.Close("Restart was chosen"); return; }
            restart.IsEnabled = false; Arm(restart, null, "Restarting…");
            string? why = _r7Link == null ? BarAnswer.NoRoad : BarAnswer.Failure(await _r7Link.CallAsync("shell.restart"));
            if (why == null) { Host.Log.Line("more: Mantle is restarting"); return; }
            Host.Log.Line("more: Mantle did not restart: " + why);
            if (why.StartsWith("unknown command", StringComparison.Ordinal)) why = "restarting is not part of this build yet";   // shell.restart is the core's to add (CORE-030)
            restart.IsEnabled = true; Arm(restart, "Could not restart: " + PlainWords.Plain(why));
        };
        s.Children.Add(restart);
        var quit = MoreItem("more.quit", "Quit Mantle", null, true, fs);
        ToolTipService.SetToolTip(quit, "Close Mantle; Windows' own taskbar comes back");
        bool armed = false;
        quit.Click += async (_, _) => {
            if (!armed) {
                armed = true; Arm(quit, "Click again to quit");
                _quitArm?.Stop();
                _quitArm = new DispatcherTimerLite(4000, () => { _quitArm?.Stop(); armed = false; Arm(quit, null, "Quit Mantle"); });
                _quitArm.Start();
                return;
            }
            _quitArm?.Stop();
            if (test) { Host.Log.Line("more: dry run (--test): would quit Mantle; nothing was closed"); armed = false; Arm(quit, null, "Quit Mantle"); Popups?.Close("Quit was chosen"); return; }
            quit.IsEnabled = false;
            var r = _r7Link != null ? await _r7Link.CallAsync("shell.quit") : Core.Commands.CommandResult.Fail("the bar is not connected to Mantle yet");
            if (!r.Ok) { quit.IsEnabled = true; armed = false; Arm(quit, "Could not quit: " + r.Error); }
        };
        s.Children.Add(quit);
        _more = root;
    }

    /// .pop .item (and .mitem with its kbd): a full-width row, ink-2, padding 7 8 (dark 5 10, at least 30 tall).
    /// <paramref name="pad"/>: a padding of its own (the taskbar settings link), else the theme's. Kept for MoreTheme.
    Button MoreItem(string id, string text, string? kbd, bool danger, double fs, Thickness? pad = null)
    {
        bool dark = _dark;
        var g = new Grid { ColumnSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var t = new TextBlock { Text = text, FontFamily = BarLook.Font, FontSize = fs, Foreground = BarLook.B(dark, "LgInk2", Host.Log.Line), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        g.Children.Add(t);
        TextBlock? k = null;
        if (kbd != null) {
            k = new TextBlock { Text = kbd, FontFamily = BarLook.Font, FontSize = dark ? 12 : 11.5, Foreground = BarLook.B(dark, "LgInk3", Host.Log.Line), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(k, 1); g.Children.Add(k);
        }
        var b = new Button { Style = BarLook.Flat(), Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = pad ?? (dark ? new Thickness(10, 5, 10, 5) : new Thickness(8, 7, 8, 7)), MinHeight = dark ? 30 : 0, Tag = danger ? "danger" : null };
        BarLook.Uia(b, id, text);
        _moreRows.Add(new MoreRow { B = b, Text = t, Kbd = k, Pad = pad });
        return b;
    }

    /// The bar's theme changed while the More list is OPEN (called from BarWindow.SetTheme): the SAME elements are repainted
    /// in the new theme at once, the way a fresh open in it would draw them. The list keeps its rows and their order, the
    /// hidden row's "why" (and its warn ink after a click) and an armed item; nothing is rebuilt and nothing is asked again
    /// (the chips, the tray list and the link are not read). The panel pins its own root theme, so the pop-up host's
    /// re-theme (PopupHost.Retheme) alone does not reach it. No Resources key is written: only the root's RequestedTheme
    /// (the glyphs' and the item faces' ThemeResource follow it) and each text's Foreground / size. --test says two inks.
    void MoreTheme()
    {
        if (_more == null || Popups?.OpenKey != "more") return;
        bool dark = _dark;
        _more.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        foreach (var i in _moreInks) PaintMoreInk(i, dark);
        foreach (var r in _moreRows) PaintMoreRow(r, dark);
        if (_moreHidden != null)
            foreach (var b in _moreHidden.Children.OfType<Button>()) {
                // TrayButton's tile (BarWindow.Tray.cs): a letter on LgTile, or a picture with the plate its tone needs (Plate)
                if (b.Content is not Border tile) continue;
                if (tile.Child is TextBlock letter) { tile.Background = BarLook.B(dark, "LgTile", Host.Log.Line); letter.Foreground = BarLook.B(dark, "LgInk", Host.Log.Line); }
                else if (tile.Child is Image) {
                    string st = AutomationProperties.GetItemStatus(b) ?? "";   // "<tone>" or "<tone> off" (TrayButton's Status)
                    Plate(tile, st.Split(' ')[0], st.EndsWith(" off", StringComparison.Ordinal));
                }
            }
        _more.ClearValue(FrameworkElement.WidthProperty);   // measured afresh, as an open in this theme is (MeasureMore)
        ResizeMore();
        if (Host.Args.Test) {
            var text = _moreInks.FirstOrDefault(i => AutomationProperties.GetAutomationId(i.T) == "more.who") ?? _moreInks.FirstOrDefault();
            var item = _moreRows.FirstOrDefault(r => AutomationProperties.GetAutomationId(r.B) == "more.settings");
            Host.Log.Line("more: theme " + (dark ? "dark" : "light") + ": text ink " + MoreHex(text?.T.Foreground) + ", item ink " + MoreHex(item?.Text.Foreground));
        }
    }

    void PaintMoreInk(MoreInk i, bool dark)
    {
        i.T.Foreground = BarLook.B(dark, i.Key, Host.Log.Line);
        double fs = dark ? i.Dark : i.Light;
        if (i.Lh > 0) BarLook.Line(i.T, fs, i.Lh); else i.T.FontSize = fs;
    }

    /// An item in the theme: as MoreItem draws it, and as Arm does while it is armed (warn ink on the warn-soft ground).
    void PaintMoreRow(MoreRow r, bool dark)
    {
        bool armed = AutomationProperties.GetItemStatus(r.B) == "armed";
        r.Text.FontSize = dark ? 13 : 12.5;
        r.Text.Foreground = BarLook.B(dark, armed ? "LgWarn" : "LgInk2", Host.Log.Line);
        if (r.Kbd != null) { r.Kbd.FontSize = dark ? 12 : 11.5; r.Kbd.Foreground = BarLook.B(dark, "LgInk3", Host.Log.Line); }
        r.B.Background = armed ? BarLook.B(dark, "LgWarnSoft", Host.Log.Line) : null;
        r.B.Padding = r.Pad ?? (dark ? new Thickness(10, 5, 10, 5) : new Thickness(8, 7, 8, 7));
        r.B.MinHeight = dark ? 30 : 0;
    }

    static string MoreHex(Brush? b) => b is SolidColorBrush s ? $"#{s.Color.A:X2}{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : b?.GetType().Name ?? "(none)";

    /// .item.armed: warn ink on the warn-soft ground, with its new words (null: back to rest with <paramref name="rest"/>).
    void Arm(Button b, string? words, string? rest = null)
    {
        if (b.Content is not Grid g || g.Children[0] is not TextBlock t) return;
        t.Text = words ?? rest ?? t.Text;
        t.Foreground = BarLook.B(_dark, words != null ? "LgWarn" : "LgInk2", Host.Log.Line);
        b.Background = words != null ? BarLook.B(_dark, "LgWarnSoft", Host.Log.Line) : null;
        AutomationProperties.SetName(b, t.Text);
        AutomationProperties.SetItemStatus(b, words != null ? "armed" : "");
        ResizeMore();
    }

    void OpenUri(string target, string what)
    {
        if (Host.Args.Test) { Host.Log.Line($"more: dry run (--test): would open {what} ({target}); nothing was opened"); return; }
        try {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            Host.Log.Line($"more: opened {what} ({target})");
        } catch (Exception e) {
            Host.Log.Line($"more: {what} did not open ({target}): {e.Message}");
            if (_chips.Fail("open", what + " did not open", e.Message, "warn")) RenderPip(force: true);
        }
    }
}
