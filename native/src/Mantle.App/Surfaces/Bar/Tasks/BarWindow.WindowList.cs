using System;
using System.Linq;
using Mantle.App.Shell.Popups;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace Mantle.App;

/// <summary>
/// The window list (ui/bar/bar.js#flyList; BAR-226, BAR-234): the previews' fallback when more windows than fit as
/// 128 DIP cards (BarWindow.Previews.cs opens it, with the reason as its note). One row per window: its title
/// ("(untitled window)" if none; tooltip with "(minimized)"), the active one in accent with the 3x14 accent bar, a
/// minimised one in quiet ink; a row's click closes the list and focuses that window, or minimises it if it is the
/// active one (bar.window toggle); its X ("Close this window") closes the list and asks the window to close.
/// In the islands look it is the design's .jw list (WindowListLook): a 14 px name, 36 rows, titles in the full ink (a minimised one quieter)
/// and the accent bar alone for the one in front.
/// Clicking the same icon again closes the list (the pop-up's own toggle). UI Automation: `bar.winlist`, rows `bar.winlist.<n>`, X `bar.winlist.<n>.close`.
/// </summary>
public sealed partial class BarWindow
{
    const string WlNs = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'";

    // bar.css .pop .item / .pop .wrow / .pop .x, on the bar's tokens
    const string RowTemplate =
        "<ControlTemplate " + WlNs + " TargetType='Button'>" +
        "<Grid x:Name='Face' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>" +
        "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'>" +
        "<VisualState x:Name='Normal'/>" +
        "<VisualState x:Name='PointerOver'><VisualState.Setters><Setter Target='Face.Background' Value='{ThemeResource HOVER}'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Pressed'><VisualState.Setters><Setter Target='Face.Background' Value='{ThemeResource PRESS}'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Disabled'/>" +
        "</VisualStateGroup></VisualStateManager.VisualStateGroups>" +
        "<ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' Foreground='{TemplateBinding Foreground}'/>" +
        "</Grid></ControlTemplate>";

    /// The list with its reason on top, in the look the bar wears.
    UIElement WindowListBody(TaskItem it, string note)
    {
        if (PanelInk.Islands) return IslandsWindowList(it, note);
        var panel = (StackPanel)XamlReader.Load(
            "<StackPanel " + WlNs + " Padding='12,11,12,11' Spacing='0'>" +
            "<TextBlock Margin='0,0,0,8' FontSize='12.5' FontWeight='SemiBold' CharacterSpacing='40' Foreground='{ThemeResource LgInk3}' FontFamily='{ThemeResource LgFont}' TextTrimming='CharacterEllipsis'/>" +
            "<TextBlock Margin='0,-2,0,6' FontSize='13' LineHeight='19' TextWrapping='WrapWholeWords' Foreground='{ThemeResource LgInk3}' FontFamily='{ThemeResource LgFont}'/>" +
            "</StackPanel>");
        AutomationProperties.SetAutomationId(panel, "bar.winlist");
        AutomationProperties.SetName(panel, it.Name + " windows");
        ((TextBlock)panel.Children[0]).Text = (it.Name.Length > 0 ? it.Name : it.Exe ?? "windows").ToUpperInvariant();
        ((TextBlock)panel.Children[1]).Text = note;
        int n = 0;
        foreach (var w in it.Windows) panel.Children.Add(WindowRow(w, n++));
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        return scroll;
    }

    /// How high the islands list is: the reason is measured, it wraps with the number of windows in it.
    double IslandsWindowListHeight(int windows, string note)
    {
        var t = JlLine(note, "LgInk3", "bar.winlist.why");
        t.Measure(new global::Windows.Foundation.Size(WindowListLook.Width - 2 * WindowListLook.Pad, double.PositiveInfinity));
        double noteH = t.DesiredSize.Height > 0 ? t.DesiredSize.Height : 16 + 2 * 17.4;   // two lines when it cannot be measured
        var g = Geometry;
        return WindowListLook.Height(windows, noteH, PopupLevitate.Cap((g.Monitor.Bottom - g.Monitor.Top) / g.Scale));
    }

    /// jumplist.css .jw: the name, the reason, then the rows, which alone scroll when they pass the cap.
    UiaGrid IslandsWindowList(TaskItem it, string note)
    {
        var root = new UiaGrid { Padding = new Thickness(WindowListLook.Pad) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(WindowListLook.HeadH) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(root, "bar.winlist");
        AutomationProperties.SetName(root, it.Name + " windows");
        var head = (TextBlock)XamlReader.Load(InkXaml(
            "<TextBlock " + WlNs + " Margin='8,0,8,0' FontSize='14' FontWeight='SemiBold' VerticalAlignment='Center' Foreground='{ThemeResource LgInk}' FontFamily='{ThemeResource LgFont}' TextTrimming='CharacterEllipsis' TextWrapping='NoWrap'/>"));
        head.Text = it.Name.Length > 0 ? it.Name : it.Exe ?? "windows";
        var why = JlLine(note, "LgInk3", "bar.winlist.why");
        var rows = new StackPanel();
        int n = 0;
        foreach (var w in it.Windows) rows.Children.Add(WindowRow(w, n++));
        var scroll = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(why, 1);
        Grid.SetRow(scroll, 2);
        root.Children.Add(head);
        root.Children.Add(why);
        root.Children.Add(scroll);
        return root;
    }

    /// A row's three parts in the islands look, in WindowRow's order: the window, its accent bar, its X.
    Grid IslandsRowParts(bool on, bool minimized)
    {
        string xTpl = CardTemplate.Replace("FGHOVER", "<Setter Target='Cp.Foreground' Value='{ThemeResource LgInk}'/>")
            .Replace("CORNER", Px(WindowListLook.Radius)).Replace("HOVER", "LgPress").Replace("PRESS", "LvBarFillPressed");
        return (Grid)XamlReader.Load(InkXaml(
            "<Grid " + WlNs + " Height='" + Px(WindowListLook.RowH) + "' ColumnSpacing='" + Px(WindowListLook.Gap) + "'>" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='" + Px(WindowListLook.XBox) + "'/></Grid.ColumnDefinitions>" +
            "<Button HorizontalAlignment='Stretch' VerticalAlignment='Stretch' HorizontalContentAlignment='Left' MinHeight='" + Px(WindowListLook.RowH) + "' Padding='" + Px(WindowListLook.RowPadX) + ",0,8,0' IsTabStop='False' UseSystemFocusVisuals='False'" +
            " Foreground='{ThemeResource " + (minimized ? "LgInk3" : "LgInk") + "}'><Button.Template>" + IslandsRowTemplate(WindowListLook.Radius, null) + "</Button.Template>" +
            "<TextBlock FontSize='13' FontFamily='{ThemeResource LgFont}' TextTrimming='CharacterEllipsis' TextWrapping='NoWrap'/></Button>" +
            "<Rectangle Width='" + Px(WindowListLook.BarW) + "' Height='" + Px(WindowListLook.BarH) + "' RadiusX='1.5' RadiusY='1.5' Margin='" + Px(WindowListLook.BarLeft) + ",0,0,0' HorizontalAlignment='Left' VerticalAlignment='Center' IsHitTestVisible='False'" +
            " Fill='{ThemeResource LgAcc}' Visibility='" + (on ? "Visible" : "Collapsed") + "'/>" +
            "<Button Grid.Column='1' Width='" + Px(WindowListLook.XBox) + "' Height='" + Px(WindowListLook.XBox) + "' Padding='0' HorizontalContentAlignment='Center' VerticalContentAlignment='Center' IsTabStop='False' UseSystemFocusVisuals='False'" +
            " Foreground='{ThemeResource LgInk3}'><Button.Template>" + xTpl + "</Button.Template>" +
            "<TextBlock FontSize='16' Text='&#x00D7;' HorizontalAlignment='Center' VerticalAlignment='Center'/></Button>" +
            "</Grid>"));
    }

    UIElement WindowRow(TaskWindow w, int n)
    {
        string title = w.Title.Length > 0 ? w.Title : "(untitled window)";
        bool on = RunningWindows.IsActive(w);
        string ink = on ? "LgAcc" : w.Minimized ? "LgInk3" : "LgInk2";
        string tpl = RowTemplate.Replace("HOVER", "LgHover").Replace("PRESS", "LgPress");
        string xTpl = RowTemplate.Replace("HOVER", "LgWarnSoft").Replace("PRESS", "LgWarnSoft");
        var row = PanelInk.Islands ? IslandsRowParts(on, w.Minimized) : (Grid)XamlReader.Load(
            "<Grid " + WlNs + " ColumnSpacing='6'>" +
            "<Grid.ColumnDefinitions><ColumnDefinition Width='*'/><ColumnDefinition Width='26'/></Grid.ColumnDefinitions>" +
            "<Button HorizontalAlignment='Stretch' HorizontalContentAlignment='Left' Padding='15,7,8,7' IsTabStop='False' UseSystemFocusVisuals='False'" +
            " Foreground='{ThemeResource " + ink + "}'><Button.Template>" + tpl + "</Button.Template>" +
            "<TextBlock FontSize='13' FontFamily='{ThemeResource LgFont}' TextTrimming='CharacterEllipsis'/></Button>" +
            "<Rectangle Width='3' Height='14' RadiusX='1.5' RadiusY='1.5' Margin='5,0,0,0' HorizontalAlignment='Left' IsHitTestVisible='False'" +
            " Fill='{ThemeResource LgAcc}' Visibility='" + (on ? "Visible" : "Collapsed") + "'/>" +
            "<Button Grid.Column='1' Width='26' Height='26' Padding='0' HorizontalContentAlignment='Center' IsTabStop='False' UseSystemFocusVisuals='False'" +
            " Foreground='{ThemeResource LgInk3}'><Button.Template>" + xTpl + "</Button.Template>" +
            "<TextBlock FontSize='14' Text='&#x00D7;'/></Button>" +
            "</Grid>");
        var open = (Button)row.Children[0];
        var x = (Button)row.Children[2];
        ((TextBlock)open.Content).Text = title;   // not in the XAML text: a title that starts with { would be read as markup
        AutomationProperties.SetAutomationId(open, "bar.winlist." + n);
        AutomationProperties.SetName(open, title);
        AutomationProperties.SetItemStatus(open, (on ? "active" : "") + (w.Minimized ? "minimized" : ""));
        ToolTipService.SetToolTip(open, title + (w.Minimized ? "\n(minimized)" : ""));
        AutomationProperties.SetAutomationId(x, "bar.winlist." + n + ".close");
        AutomationProperties.SetName(x, "Close this window");
        ToolTipService.SetToolTip(x, "Close this window");
        open.Click += (_, _) => WindowAct(w.Hwnd, on ? "toggle" : "focus", "the list's row was clicked");
        x.Click += (_, _) => WindowAct(w.Hwnd, "close", "a window was closed from it");
        return row;
    }

    void WindowAct(string hwnd, string action, string why)
    {
        Popups?.Close(why);
        if (_tasks == null) return;
        _tasks.Window(hwnd, action, r => {
            Host.Log.Line($"bar tasks: window {action}: {(r.Ok ? "ok" : "failed")}{(r.Reason != null ? ": " + r.Reason : "")}");
            bool changed = r.Ok ? _chips.Clear("open") : _chips.Fail("open", "Window did not switch", r.Reason ?? "Mantle did not say why", "warn");   // bar.js ACT_LABEL.window, one act chip
            if (changed) RenderPip(force: true);
        });
    }
}
