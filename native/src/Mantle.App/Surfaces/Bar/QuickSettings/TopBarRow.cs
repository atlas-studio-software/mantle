using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// The Top bar row in quick settings (round 2 C), the FUNCTION of Electron master 6f5735bb ui/bar/topbarhide.js (attach
/// :78-127): the header "Top bar" with ONE status on the right, one button that hides or shows the top bar
/// (topbar.hidden {on, via: "quick settings"}, "Hiding…" / "Showing…" while it runs, dead when it can do nothing), and one
/// line under it only when something needs reading (warning ink for a fault or a refused press). It reads topbar.state on
/// open and follows its push. Words from Core <see cref="TopBarQsRow"/>. Drawn in native's own quick-settings look (the
/// Game mode row's tile button and type). Ids: qs.topbar (Name "Top bar"), qs.topbar.sub, qs.topbar.button, qs.topbar.why.
/// Log: <c>qs: top bar row: hide|show asked (...)</c>.
/// </summary>
internal sealed partial class TopBarRow : IDisposable
{
    readonly Func<string, Brush> _b;
    readonly Action<string> _log;
    readonly Action _refit;
    readonly FontFamily _font;
    SurfaceLink? _link;
    IDisposable? _sub;
    JsonObject? _st;
    bool _busy, _dark;
    string? _note;

    public readonly StackPanel Root = new() { Margin = new Thickness(0, 2, 0, 9) };
    readonly TextBlock _head, _status, _btnText, _why;
    /// The heading's two texts and the line under the row: the More page gives all four rows the same ones
    /// (QsPanel.MoreSettings.cs). Paint below writes only words and colours, so what it sets there stands.
    public (TextBlock Name, TextBlock Value, FrameworkElement Why) Lines => (_head, _status, _why);
    readonly Button _btn;

    public TopBarRow(Func<string, Brush> brush, FontFamily font, Action<string> log, Action refit)
    {
        _b = brush; _font = font; _log = log; _refit = refit;
        AutomationProperties.SetAutomationId(Root, "qs.topbar");
        AutomationProperties.SetName(Root, TopBarQsRow.Name);
        var head = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _head = Text(TopBarQsRow.Name, 12.5);
        _status = Text("", 12.5); _status.HorizontalAlignment = HorizontalAlignment.Right; _status.TextTrimming = TextTrimming.CharacterEllipsis; _status.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_status, 1);
        AutomationProperties.SetAutomationId(_status, "qs.topbar.sub");
        head.Children.Add(_head); head.Children.Add(_status);
        Root.Children.Add(head);
        _btnText = Text(TopBarQsRow.Hide, 12); _btnText.VerticalAlignment = VerticalAlignment.Center; _btnText.TextTrimming = TextTrimming.CharacterEllipsis;
        _btn = MakeButton("qs.topbar.button", TopBarQsRow.Hide, _btnText);
        _btn.HorizontalAlignment = HorizontalAlignment.Stretch; _btn.HorizontalContentAlignment = HorizontalAlignment.Left;
        _btn.Click += (_, _) => _ = Press();
        Root.Children.Add(_btn);
        _why = Text("", 12); _why.Margin = new Thickness(0, 5, 0, 0); _why.TextWrapping = TextWrapping.Wrap; _why.LineHeight = 16.8;
        AutomationProperties.SetAutomationId(_why, "qs.topbar.why");
        Root.Children.Add(_why);
        Paint();
    }

    public void Attach(SurfaceLink link)
    {
        _link = link;
        _sub = link.On<JsonElement>("topbar.state", e => { if (e.ValueKind == JsonValueKind.Object && JsonNode.Parse(e.GetRawText()) is JsonObject st) { _st = st; Paint(); _refit(); } });
    }

    /// The panel opens: a fresh read (the push covers changes after it); no answer is said on the row.
    public async Task Opened(bool dark)
    {
        _dark = dark; _note = null;
        Paint();
        if (_link == null) return;
        var r = await _link.CallAsync("topbar.state");
        _st = r.Ok && r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : new JsonObject { ["error"] = r.Error ?? "no answer" };
        Paint(); _refit();
    }

    public void Theme(bool dark) { _dark = dark; Paint(); }

    async Task Press()
    {
        var v = TopBarQsRow.Of(_st);
        if (_link == null || TopBarQsRow.PressWants(v, _busy) is not bool want) return;
        _busy = true; _note = null; Paint();
        var r = await _link.CallAsync("topbar.hidden", new JsonObject { ["on"] = want, ["via"] = "quick settings" });
        _busy = false;
        var st = r.Ok && r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : null;
        bool refused = st == null || st["ok"] is JsonValue ok && ok.TryGetValue(out bool b) && !b;
        string? reason = st?["reason"] is JsonValue rv && rv.TryGetValue(out string? rs) ? rs : st?["error"] is JsonValue ev && ev.TryGetValue(out string? es) ? es : r.Error;
        if (refused) _note = TopBarQsRow.Failed(want, reason);
        else _st = st;
        _log($"qs: top bar row: {(want ? "hide" : "show")} asked ({(refused ? "refused: " + (reason ?? "no reason") : "hidden=" + (TopBarQsRow.Of(_st).Hidden ? "true" : "false"))})");
        Paint(); _refit();
    }

    void Paint()
    {
        var v = TopBarQsRow.Of(_st);
        _head.Foreground = _b("LgInk");
        _status.Text = v.Sub; _status.Foreground = _b("LgInk2");
        ToolTipService.SetToolTip(_status, v.Sub.Length > 0 ? v.Sub : null);
        AutomationProperties.SetName(_status, v.Sub);
        string label = _busy ? (v.Hidden ? "Showing…" : "Hiding…") : v.Label;
        _btnText.Text = label;
        _btnText.Foreground = v.Dead ? _b("LgInk3") : _b("LgInk");
        AutomationProperties.SetName(_btn, label);
        AutomationProperties.SetItemStatus(_btn, (v.Hidden ? "hidden" : "shown") + (_busy ? "; pending" : "") + (v.Dead ? "; dead" : ""));
        AutomationProperties.SetHelpText(_btn, v.Title);
        ToolTipService.SetToolTip(_btn, v.Title.Length > 0 ? v.Title : null);
        _btn.IsEnabled = !v.Dead && !_busy;
        double h = _dark ? 30 : 28;
        _btn.Height = h;
        _btn.Padding = new Thickness(_dark ? 12 : 10, 0, _dark ? 12 : 10, 0);
        _btn.Background = v.Dead ? _b("LgSunk") : v.Hidden ? _b("LgAcc") : _dark ? _b("LgCard") : _b("LgTile");
        if (v.Hidden && !v.Dead) _btnText.Foreground = _b("LgAccOn");   // .tbbtn.on: the way back stands out
        _btnText.FontSize = _dark ? 13 : 12;
        string words = string.Join(". ", new[] { _note, v.Why.Length > 0 ? v.Why : null }.Where(s => !string.IsNullOrEmpty(s)));
        _why.Text = words; _why.Visibility = words.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _why.Foreground = _note != null || v.Warn ? _b("LgWarn") : _b("LgInk2");
        AutomationProperties.SetName(_why, words);
        AutomationProperties.SetItemStatus(_why, _note != null || v.Warn ? "warn" : "");
    }

    TextBlock Text(string s, double size) => new() { Text = s, FontSize = size, FontFamily = _font };

    static Style? _style;
    /// The Game mode row's flat tile face (GameModeRow.MakeButton): the element's own Background, hover and press over it.
    static Button MakeButton(string id, string name, UIElement face)
    {
        _style ??= (Style)XamlReader.Load(
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
            "<Setter Property='BorderThickness' Value='0'/><Setter Property='CornerRadius' Value='6'/><Setter Property='UseSystemFocusVisuals' Value='False'/>" +
            "<Setter Property='VerticalContentAlignment' Value='Center'/>" +
            "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>" +
            "<Grid Background='{TemplateBinding Background}' CornerRadius='{TemplateBinding CornerRadius}'>" +
            "<Border x:Name='Over' CornerRadius='{TemplateBinding CornerRadius}'/>" +
            "<ContentPresenter Padding='{TemplateBinding Padding}' HorizontalContentAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalContentAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
            "<VisualStateManager.VisualStateGroups><VisualStateGroup x:Name='CommonStates'><VisualState x:Name='Normal'/>" +
            "<VisualState x:Name='PointerOver'><VisualState.Setters><Setter Target='Over.Background' Value='{ThemeResource LgHover}'/></VisualState.Setters></VisualState>" +
            "<VisualState x:Name='Pressed'><VisualState.Setters><Setter Target='Over.Background' Value='{ThemeResource LgPress}'/></VisualState.Setters></VisualState>" +
            "<VisualState x:Name='Disabled'/></VisualStateGroup></VisualStateManager.VisualStateGroups>" +
            "</Grid></ControlTemplate></Setter.Value></Setter></Style>");
        var b = new Button { Style = _style, Content = face };
        AutomationProperties.SetAutomationId(b, id);
        AutomationProperties.SetName(b, name);
        return b;
    }

    public void Dispose() { _sub?.Dispose(); _sub = null; }
}
