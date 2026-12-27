using System;
using Mantle.App.Surfaces.Bar.Frame;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App;

/// <summary>
/// The inks of the app buttons' pop-ups (the app menu, the window list, the previews, the apps that do not fit, the
/// "+N" discs). They name the --lg-* tokens; in the islands look (apps-r3/mantle-bar) each is drawn with its twin
/// (Frame/PanelInk.cs) and the pop-ups are levitated. The islands accent is a colour worked out in code, not a token,
/// so a part that carries it is built again when the bar's theme changes: <see cref="TasksTheme"/> does that for
/// whichever of them is open. In the Electron look nothing here changes anything.
/// </summary>
public sealed partial class BarWindow
{
    bool _tasksThemeHooked;

    /// XAML text with its --lg-* colours in the look the bar wears.
    string InkXaml(string xaml) => PanelInk.Xaml(_dark, xaml, Host.Log.Line);

    /// A --lg-* colour in the look the bar wears. Shared: never recolour it.
    Brush InkBrush(string lg) => PanelInk.Of(_dark, lg, Host.Log.Line) ?? (Brush)ThemeToken(lg);

    void HookTasksTheme()
    {
        if (_tasksThemeHooked) return;
        _tasksThemeHooked = true;
        Root.ActualThemeChanged += (_, _) => TasksTheme();
    }

    /// The bar's theme changed (SetTheme set _dark before the tree's theme).
    void TasksTheme()
    {
        if (!PanelInk.Islands) return;
        TasksRepaint("the app menu", JlTheme);
        TasksRepaint("the window previews", FlyTheme);
        TasksRepaint("the apps that do not fit", OverflowTheme);
    }

    void TasksRepaint(string what, Action paint)
    {
        try { paint(); }
        catch (Exception ex) { Host.Log.Line($"bar tasks: {what} could not take the theme ({PlatformWords.Kind(ex)})"); }
    }

    /// A button of these lists in the islands look (look.css .btn: radius 8, hover fill-1, pressed fill-press; the 2 px
    /// accent ring inside it on keyboard focus; the app menu's rows add the accent tick, jumplist.css .jl-i).
    /// <paramref name="tickInset"/>: the tick's space above and below, or null for none.
    string IslandsRowTemplate(double radius, double? tickInset) => InkXaml(
        "<ControlTemplate " + JlNs + " TargetType='Button'>" +
        "<Grid x:Name='Box' Background='Transparent' MinHeight='{TemplateBinding MinHeight}'>" +
        "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'>" +
        "<VisualState x:Name='Normal'/>" +
        "<VisualState x:Name='PointerOver'><VisualState.Setters><Setter Target='Face.Background' Value='{ThemeResource LgHover}'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Pressed'><VisualState.Setters><Setter Target='Face.Background' Value='{ThemeResource LvBarFillPressed}'/></VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Disabled'/>" +
        "</VisualStateGroup><VisualStateGroup x:Name='FocusStates'>" +
        "<VisualState x:Name='Focused'><VisualState.Setters><Setter Target='Face.BorderBrush' Value='{ThemeResource LgAcc}'/>" +
        (tickInset != null ? "<Setter Target='Tick.Opacity' Value='1'/>" : "") + "</VisualState.Setters></VisualState>" +
        "<VisualState x:Name='Unfocused'/><VisualState x:Name='PointerFocused'/>" +
        "</VisualStateGroup></VisualStateManager.VisualStateGroups>" +
        "<Border x:Name='Face' Background='Transparent' BackgroundSizing='OuterBorderEdge' BorderBrush='Transparent' BorderThickness='2' CornerRadius='" + Px(radius) + "'/>" +
        (tickInset is { } inset ? "<Border x:Name='Tick' Width='3' HorizontalAlignment='Left' Margin='4," + Px(inset) + ",0," + Px(inset) + "' CornerRadius='1.5' Opacity='0' Background='{ThemeResource LgAcc}'/>" : "") +
        "<ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='Stretch' VerticalAlignment='Center' Foreground='{TemplateBinding Foreground}'/>" +
        "</Grid></ControlTemplate>");
}
