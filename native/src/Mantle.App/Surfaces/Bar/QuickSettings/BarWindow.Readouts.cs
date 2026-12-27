using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;

namespace Mantle.App;

/// <summary>
/// Lane n-bar-qs: the speaker, network and battery readouts (bar.js volumeGlyph / renderNet / renderBattery and
/// openMixer). What they say and draw is Mantle.Core (VolumeView, NetView, BatteryView); the readings are the host's
/// (BarReadouts), pushed on "volume", "net" and "battery" and read once at the start. The network button's drawing is in
/// BarWindow.Network.cs.
/// The wheel over the speaker moves the volume 2 % a notch; a right or a middle click opens the per-app volumes, and quick
/// settings with the reason when they do not open.
/// </summary>
public sealed partial class BarWindow
{
    const double WheelGapMs = 16, WheelIdleMs = 400;
    const string MixerChip = "osdmixer", MixerFailed = "App volumes did not open", WheelChip = "volumewheel";

    SurfaceLink? _roLink;
    double? _volLevel;                       // 0-100; null = not read
    bool _volMuted, _volHeard;
    string? _volReason = "it has not been read yet";
    string _volDrawn = "";
    JsonObject? _volWaiting;                 // a reading that came while the slider or the wheel had the volume
    int? _wheelTarget;
    LatestSender<int>? _wheel;
    DispatcherQueueTimer? _wheelGap, _wheelIdle;
    bool _battHeard, _battFixture, _roClosed;
    string _battDrawn = "";

    /// From StartQuickSettings: the first frames (nothing read yet) and the speaker's wheel and clicks.
    void StartReadouts()
    {
        _battFixture = FixtureHas("battery");
        PaintVolume("start");

        _wheel = NewWheel();
        VolumeBtn.PointerWheelChanged += (_, e) => {
            e.Handled = true;
            int delta = e.GetCurrentPoint(VolumeBtn).Properties.MouseWheelDelta;
            if (delta != 0) WheelStep(delta > 0);
        };
        VolumeBtn.RightTapped += (_, e) => { e.Handled = true; _ = BarPress.Hold(VolumeBtn, OpenMixerAsync("a right click")); };
        VolumeBtn.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => {
            if (e.GetCurrentPoint(VolumeBtn).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonReleased) return;
            e.Handled = true;
            _ = BarPress.Hold(VolumeBtn, OpenMixerAsync("a middle click"));
        }), true);
        foreach (var b in new[] { NetworkBtn, BatteryBtn }) {
            var anchor = b;
            anchor.RightTapped += (_, e) => { e.Handled = true; OpenQuickSettings(anchor); };
        }
        if (_qs is { } qs) {
            qs.VolumeMoved += v => { _volLevel = v; PaintVolume("the slider moved"); };   // bar.js slider(input): the glyph follows the hand
            qs.VolumeFree += TakeWaitingVolume;
        }
        if (Popups != null) Popups.OnScreen += _ => FadeOsd();
        Closed += (_, _) => { _roClosed = true; _wheelGap?.Stop(); _wheelIdle?.Stop(); };
    }

    /// From AttachQuickSettings (UI thread): the pushes first, then one read of each; a push that came first wins.
    void AttachReadouts(SurfaceLink link)
    {
        _roLink = link;
        link.On<Readout>(BarReadouts.VolumeEvent, r => { if (r.Json() is JsonObject j) HearVolume(j, "pushed"); });
        link.On<Readout>(BarReadouts.BatteryEvent, r => { if (r.Json() is JsonObject j) HearBattery(j); });
        _ = ReadAsync(link, "volume.get", "volume.get was refused: ", () => _volHeard, j => HearVolume(j, "volume.get"));
        _ = ReadAsync(link, "battery.get", BatteryView.RefusedLead, () => _battHeard, HearBattery);
        if (_netForcedOff) return;   // MANTLE_TEST_NET=off: the button stays the offline one
        link.On<Readout>(BarReadouts.NetEvent, r => {
            if (r.Json() is not JsonObject j) return;
            HearNet(j);
            if (_qs is { Open: true }) _qs.Refresh();   // the Wi-Fi tile's words, from the same change
        });
        _ = ReadAsync(link, "net.get", NetView.RefusedLead, () => _netHeard, HearNet);
    }

    static async Task ReadAsync(SurfaceLink link, string command, string refused, Func<bool> heard, Action<JsonObject> take)
    {
        var r = await link.CallAsync(command);
        if (heard()) return;
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && JsonNode.Parse(r.Result.GetRawText()) is JsonObject j) { take(j); return; }
        string why = refused + (string.IsNullOrWhiteSpace(r.Error) ? "it gave no reason" : r.Error);
        Host.Log.Line("bar readouts: " + why);
        take(new JsonObject { ["ok"] = false, ["state"] = "unknown", ["reason"] = why });
    }

    static bool FixtureHas(string part)
    {
        if (!Host.Args.Test || Host.Env("MANTLE_TEST_QS") is not { Length: > 0 } json) return false;
        try { return JsonNode.Parse(json) is JsonObject o && o[part] is JsonObject; }
        catch (JsonException) { return false; }   // QsService says what is wrong with the fixture
    }

    /// One run of <paramref name="a"/> after <paramref name="wait"/>, on the timer kept in <paramref name="slot"/>; asking again starts it over.
    void Once(ref DispatcherQueueTimer? slot, TimeSpan wait, Action a)
    {
        slot?.Stop();
        if (_roClosed) return;
        var t = DispatcherQueue.CreateTimer();
        slot = t;
        t.IsRepeating = false;
        t.Interval = wait;
        t.Tick += (_, _) => {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (!_roClosed) a();
        };
        t.Start();
    }

    /// Core's glyph parts on a 16 DIP canvas. <paramref name="ink"/>: null = the bar's own glyph ink.
    static void DrawGlyph(Canvas host, IReadOnlyList<GlyphPart> parts, string? ink = null)
    {
        host.Children.Clear();
        foreach (var p in parts) {
            var el = PathEl(p.Path, p.Fill, p.Stroke > 0 ? p.Stroke : 1.2, p.Ink ?? ink);
            el.Opacity = p.Opacity;
            host.Children.Add(el);
        }
    }

    // ------------------------------------------------------------------ the speaker

    void HearVolume(JsonObject r, string why)
    {
        _volHeard = true;
        if (_wheelTarget != null || _qs is { VolumeHeld: true }) { _volWaiting = r; return; }   // the hand has it; read when it lets go
        _volWaiting = null;
        bool ok = QsParts.IsOk(r);
        _volLevel = ok ? QsParts.Num(r["level"]) : null;
        _volMuted = QsParts.IsTrue(r["muted"]);
        _volReason = _volLevel != null ? null : QsParts.Str(r["reason"]) is { Length: > 0 } s ? s : VolumeView.NoLevel;
        PaintVolume(why);
    }

    void TakeWaitingVolume()
    {
        if (_volWaiting is { } r) HearVolume(r, "read back");
    }

    void PaintVolume(string why)
    {
        int waves = VolumeView.Waves(_volLevel, _volMuted);
        string glyph = waves + (_volMuted ? " muted" : "");
        string words = VolumeView.Words(_volLevel, _volMuted, _volReason);
        if (_volDrawn != glyph) {
            _volDrawn = glyph;
            DrawGlyph(VolumeHost, VolumeView.Parts(waves, _volMuted));
            Host.Log.Line($"bar volume: {words}, {waves} waves ({why})");
        }
        if (AutomationProperties.GetName(VolumeBtn) == words) return;
        AutomationProperties.SetName(VolumeBtn, words);
        ToolTipService.SetToolTip(VolumeBtn, VolumeView.Tip(_volLevel, _volMuted, _volReason));
    }

    LatestSender<int> NewWheel() => new(SendWheelAsync, (t, a) => Once(ref _wheelGap, t, a), () => Environment.TickCount64, WheelGapMs,
        () => Once(ref _wheelIdle, TimeSpan.FromMilliseconds(WheelIdleMs), WheelDone));

    void WheelStep(bool up)
    {
        if (_wheel == null || (_volLevel == null && _wheelTarget == null)) return;   // nothing read yet: the tooltip says why
        int v = VolumeView.Wheel(_wheelTarget ?? _volLevel ?? 0, up);
        _wheelTarget = v;
        _wheelIdle?.Stop();
        _volLevel = v;
        PaintVolume("the wheel");
        if (!_wheel.Push(v) && !_wheel.Busy) Once(ref _wheelIdle, TimeSpan.FromMilliseconds(WheelIdleMs), WheelDone);   // at an end already: nothing to send
        _ = _roLink?.CallAsync("osd.show", new JsonObject {   // a refused pop-up is no failure of the volume: the glyph still moved
            ["via"] = "wheel",
            ["state"] = new JsonObject { ["ok"] = true, ["level"] = v, ["muted"] = _volMuted, ["reason"] = null },
        }).AsTask();
    }

    async Task<bool> SendWheelAsync(int v)
    {
        if (_roLink == null) return false;
        var r = await _roLink.CallAsync("qs.set", new JsonObject { ["part"] = "volume", ["value"] = v });
        if (r.Ok) {
            if (_chips.Clear(WheelChip)) RenderPip(force: true);
            return true;
        }
        Host.Log.Line($"bar volume: the wheel's {v}% was not set: {r.Error}");
        if (_chips.Fail(WheelChip, "The volume did not change", r.Error ?? VolumeView.NoReason, "warn")) RenderPip(force: true);
        var now = await _roLink.CallAsync("volume.get");   // the glyph goes back to what Windows has
        if (now.Ok && now.Result.ValueKind == JsonValueKind.Object) _volWaiting = JsonNode.Parse(now.Result.GetRawText()) as JsonObject;
        return false;
    }

    /// The wheel has rested: the next notch counts from the real level again, and is sent even when it lands on the last
    /// value the wheel sent (the slider or another app may have moved the volume since).
    void WheelDone()
    {
        _wheelTarget = null;
        _wheel = NewWheel();
        TakeWaitingVolume();
    }

    /// main.js 'bar.popover' open: the volume pop-up goes at once, so no pop-up of the bar opens under it.
    async void FadeOsd()
    {
        if (_roLink == null) return;
        // the surface's own hide: "osd.faded" is what the pop-up says after it went, it takes nothing down. CallAsync does not throw
        var r = await _roLink.CallAsync("surface.hide", new JsonObject { ["name"] = "osd", ["why"] = "a pop-up of the bar opened" });
        if (!r.Ok) Host.Log.Line("bar volume: the volume pop-up was not taken down for the bar's pop-up: " + r.Error);
    }

    /// bar.js openMixer: any pop-up closes and the per-app volumes open; if they do not, quick settings opens and says why.
    async Task OpenMixerAsync(string via)
    {
        if (Popups == null) return;
        if (Popups.OpenKey != null) Popups.Close("the app volumes were asked for");
        string? raw = "Quick settings is still starting";
        if (_roLink != null) {
            var r = await _roLink.CallAsync("osd.mixer", BarPress.Opens("osd", new JsonObject {
                ["state"] = new JsonObject { ["ok"] = _volLevel != null, ["level"] = _volLevel, ["muted"] = _volMuted, ["reason"] = null },
            }));
            if (r.Ok) {
                Host.Log.Line($"app volumes: opened by {via} on the speaker");
                if (_chips.Clear(MixerChip)) RenderPip(force: true);
                return;
            }
            raw = r.Error;
        }
        string why = string.IsNullOrWhiteSpace(raw) ? "Mantle could not open it" : char.ToUpperInvariant(raw[0]) + raw[1..].TrimEnd('.');
        Host.Log.Line($"app volumes: did not open by {via}: {raw}");
        if (_chips.Fail(MixerChip, MixerFailed, why + ". Quick settings opened instead", "warn")) RenderPip(force: true);
        if (Popups.OpenKey != "qs") OpenQuickSettings(VolumeBtn);
        if (Popups.OpenKey == "qs") _qs?.Say("mixer", MixerFailed + ": " + why);
    }

    // ------------------------------------------------------------------ the battery

    void HearBattery(JsonObject r)
    {
        _battHeard = true;
        var b = BatteryView.Describe(r);
        // better: a reading that failed on a machine Windows says has no battery shows no dead battery
        bool show = b.Show && (!b.Dead || _battFixture || IslandPower.HasBattery().Has);
        string now = $"{show} {b.State} {b.Short} {b.Saver} {b.Warn} {b.Tip}";
        if (now == _battDrawn) return;
        _battDrawn = now;
        if (show) ShowBattery(b); else HideBattery();
        Host.Log.Line(show ? $"bar battery: {b.State}, {b.Words}" : $"bar battery: not shown ({b.Words})");
        if (_qs is { Open: true }) _qs.Refresh();   // the panel's battery line, from the same change
    }

    /// The islands look: the glyph alone, the percentage in its fill, name and tooltip. The electron face: glyph and percentage.
    void ShowBattery(BatteryShow b)
    {
        bool islands = BarGeometry.Islands;
        var host = new Canvas { Width = BarIslands.GlyphIcon, Height = BarIslands.GlyphIcon };
        DrawGlyph(host, BatteryView.Glyph(b, islands, islands ? "LvBarWarn" : "LgWarn"), b.Dead && !islands ? "LgInk3" : null);
        if (islands) {
            host.Opacity = b.Dead ? BarIslands.OfflineOpacity : 1;
            BatteryBtn.Width = BarIslands.GlyphW;
            BatteryBtn.Content = host;
        } else {
            // battery.css .pct: 12.5 px tabular figures; its ink follows the theme, so it is loaded like PathEl's
            var pct = (TextBlock)XamlReader.Load("<TextBlock xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' FontSize='12.5' "
                + "VerticalAlignment='Center' Typography.NumeralAlignment='Tabular' Foreground='{ThemeResource " + (b.Dead ? "LgInk3" : "LgInk2") + "}'/>");
            pct.Text = b.Short;
            AutomationProperties.SetAutomationId(pct, "bar.battery.pct");
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            row.Children.Add(host);
            row.Children.Add(pct);
            BatteryBtn.Width = double.NaN;
            BatteryBtn.Padding = new Thickness(7, 0, 7, 0);
            BatteryBtn.Content = row;
        }
        BatteryBtn.Visibility = Visibility.Visible;
        AutomationProperties.SetName(BatteryBtn, b.Tip.Split('\n')[0]);
        AutomationProperties.SetItemStatus(BatteryBtn, b.State);
        ToolTipService.SetToolTip(BatteryBtn, b.Tip);
    }

    /// No battery: no button in the islands look; Electron's empty 14 px slot on the electron face.
    void HideBattery()
    {
        BatteryBtn.Content = null;
        AutomationProperties.SetName(BatteryBtn, "Battery");
        AutomationProperties.SetItemStatus(BatteryBtn, "none");
        ToolTipService.SetToolTip(BatteryBtn, null);
        if (BarGeometry.Islands) BatteryBtn.Visibility = Visibility.Collapsed;
        else BatteryBtn.Width = 14;
    }
}
