using System;
using System.Globalization;
using System.Text.Json;
using Mantle.App.Shell;
using Mantle.Core.Commands;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.Clips;

/// <summary>What the record panel and the gallery share: their words, one button look, ids, and reading a reply.</summary>
internal static class ClipsUi
{
    public const string Ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
    public const string Icons = "FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets'";

    // ---- replies --------------------------------------------------------------------------------------------------------------

    public static JsonElement Get(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : default;
    public static string Str(JsonElement o, string k) => Get(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";
    public static double Num(JsonElement o, string k, double or = 0) => Get(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) ? d : or;
    public static bool Yes(JsonElement o, string k) => Get(o, k).ValueKind == JsonValueKind.True;

    /// Why a command did not work, in its own words.
    public static string Why(CommandResult r)
    {
        string why = Str(r.Result, "why");
        return why.Length > 0 ? why : !string.IsNullOrEmpty(r.Error) ? r.Error! : "no reason given";
    }

    // ---- words ---------------------------------------------------------------------------------------------------------------

    /// A reason as a sentence: a capital first, a full stop last.
    public static string Sentence(string why)
    {
        why = why.Trim();
        if (why.Length == 0) return "";
        why = char.ToUpper(why[0], CultureInfo.CurrentCulture) + why[1..];
        return why[^1] is '.' or '!' or '?' ? why : why + ".";
    }

    /// A reason inside a sentence: its own full stop goes.
    public static string Bare(string why) => why.Trim().TrimEnd('.');

    /// m:ss, h:mm:ss from an hour, and m:ss.t for the trim.
    public static string Clock(double ms, bool tenths = false)
    {
        long t = (long)Math.Floor(Math.Max(0, ms) / 100), s = t / 10;
        string end = tenths ? "." + (t % 10).ToString(CultureInfo.InvariantCulture) : "";
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}{end}" : $"{s / 60}:{s % 60:00}{end}";
    }

    static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    public static DateTime When(double ms) => DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Clamp(ms, 0, 4102444800000)).LocalDateTime;
    public static string Time(double ms) => When(ms).ToString("h:mm tt", En);
    public static string Day(double ms) => When(ms).ToString("MMM d", En);

    public static string Ago(double ms)
    {
        double min = Math.Floor(ms / 60000);
        return min < 1 ? "just now" : min < 60 ? $"{min:0} min ago" : min < 1440 ? $"{Math.Floor(min / 60):0} h ago" : "";
    }

    // ---- pieces --------------------------------------------------------------------------------------------------------------

    public static string Txt(string id, string size, string ink, string more = "") =>
        $"<TextBlock{(id.Length > 0 ? $" x:Name='{id}'" : "")} FontFamily='{{ThemeResource LgFont}}' FontSize='{size}' Foreground='{{ThemeResource {ink}}}' {more}/>";

    public static string Glyph(string code, string size, string ink, string more = "") =>
        $"<TextBlock {Icons} Text='&#x{code};' FontSize='{size}' Foreground='{{ThemeResource {ink}}}' {more}/>";

    /// Points at a style this window makes for itself with Style(key, ...) below, not at one from the theme files.
    public static string Ref(string key) => "{StaticResource " + key + "}";

    /// One look for every button: its fill ("" = none), a hover layer over it, a dimmed press and a dimmed "cannot".
    public static string Style(string key, string bg, string ink, string radius, string align = "Center", string type = "Button")
    {
        string hover = "<Setter Target='H.Opacity' Value='1'/>", press = "<Setter Target='P.Opacity' Value='1'/>", off = "<Setter Target='R.Opacity' Value='0.45'/>";
        string State(string name, string set) => $"<VisualState x:Name='{name}'><VisualState.Setters>{set}</VisualState.Setters></VisualState>";
        string states = "<VisualState x:Name='Normal'/>" + State("PointerOver", hover) + State("Pressed", press) + State("Disabled", off);
        if (type == "ToggleButton") states += "<VisualState x:Name='Checked'/>" + State("CheckedPointerOver", hover) + State("CheckedPressed", press) + State("CheckedDisabled", off);
        return $"<Style x:Key='{key}' TargetType='{type}'><Setter Property='Background' Value='{(bg.Length > 0 ? "{ThemeResource " + bg + "}" : "Transparent")}'/><Setter Property='Foreground' Value='{{ThemeResource {ink}}}'/>" +
            "<Setter Property='FontFamily' Value='{ThemeResource LgFont}'/><Setter Property='FontSize' Value='12.5'/><Setter Property='Padding' Value='0'/>" +
            $"<Setter Property='HorizontalContentAlignment' Value='{align}'/><Setter Property='UseSystemFocusVisuals' Value='True'/><Setter Property='MinWidth' Value='0'/><Setter Property='MinHeight' Value='0'/>" +
            $"<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{type}'>" +
            $"<Grid x:Name='R' Background='{{TemplateBinding Background}}' CornerRadius='{radius}'>" +
            $"<Border x:Name='H' CornerRadius='{radius}' Background='{{ThemeResource LgHover}}' Opacity='0'/><Border x:Name='P' CornerRadius='{radius}' Background='{{ThemeResource LgPress}}' Opacity='0'/>" +
            "<ContentPresenter Padding='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' Content='{TemplateBinding Content}' Foreground='{TemplateBinding Foreground}'/>" +
            $"<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'>{states}</VisualStateGroup></VisualStateManager.VisualStateGroups></Grid></ControlTemplate></Setter.Value></Setter></Style>";
    }

    public static T Named<T>(this FrameworkElement root, string name) where T : class => (T)root.FindName(name);

    public static void Id(DependencyObject o, string id, string? name = null, string? tip = null)
    {
        AutomationProperties.SetAutomationId(o, id);
        if (name != null) AutomationProperties.SetName(o, name);
        if (tip != null) Tip(o, tip);
    }

    public static void Tip(DependencyObject o, string tip)
    {
        if (AutomationProperties.GetHelpText(o) == tip) return;
        ToolTipService.SetToolTip(o, tip);
        AutomationProperties.SetHelpText(o, tip);
    }

    public static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// A one-shot timer: Start arms it, its tick runs once. Nothing ticks once Mantle is closing.
    public static DispatcherQueueTimer Timer(ISurfaceContext ctx, int ms, Action tick)
    {
        DispatcherQueueTimer t = ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); tick(); };
        return t;
    }
}
