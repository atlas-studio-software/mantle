using System;
using System.Text.Json.Nodes;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App;

/// <summary>
/// The network button (Electron ui/bar/net.js, bar.js renderNet): the glyph, name and tooltip of the newest "net" reading
/// (Mantle.Core <see cref="NetView"/>), "Not read yet" before the first. Not connected in the islands look is the approved
/// drawing (lane r13-bar-islands; the prototype's ?net=off): the globe with a slash at .55.
/// Test runs: MANTLE_TEST_NET=off draws the offline state whatever the network is, with the Wi-Fi part's words.
/// </summary>
public sealed partial class BarWindow
{
    const string NetTestEnv = "MANTLE_TEST_NET";
    bool _netForcedOff, _netHeard;
    NetOffline _netNow;
    NetShow? _netShown;

    /// From the bar's start, after quick settings (its Wi-Fi part gives the forced-off state's words).
    void StartNetwork()
    {
        _netForcedOff = Host.Args.Test && string.Equals(Host.Env(NetTestEnv), "off", StringComparison.OrdinalIgnoreCase);
        if (!_netForcedOff) { PaintNet(NetView.Describe(null), "start"); return; }
        Host.Log.Line($"network: {NetTestEnv}=off: this test run draws the offline network button");
        DrawOffline();
        if (_qs != null) {
            _qs.WifiChanged += () => PaintForcedOff("the Wi-Fi part was read");
            // lane r15-quick-settings: the Wi-Fi tile follows the same test switch, so the tile and this button never disagree
            _qs.ForcedOffline = true;
        }
        PaintForcedOff("start");
    }

    void HearNet(JsonObject r)
    {
        _netHeard = true;
        PaintNet(NetView.Describe(r), "a reading");
    }

    void PaintNet(NetShow n, string why)
    {
        if (n == _netShown) return;
        _netShown = n;
        if (n.State == "disconnected" && BarGeometry.Islands) DrawOffline();
        else {
            DrawGlyph(NetworkHost, NetView.Glyph(n), n.Dead && !BarGeometry.Islands ? "LgInk3" : null);
            NetworkHost.Opacity = 1;
        }
        AutomationProperties.SetName(NetworkBtn, n.Label);
        AutomationProperties.SetItemStatus(NetworkBtn, n.State);
        ToolTipService.SetToolTip(NetworkBtn, n.Tip);
        Host.Log.Line($"network: {n.State}, {n.Kind} ({why})");   // never the network's name
    }

    void PaintForcedOff(string why)
    {
        var n = BarIslands.Offline(false, _qs?.Wifi.On, false);
        if (n == _netNow) return;
        _netNow = n;
        AutomationProperties.SetName(NetworkBtn, n.Label);
        AutomationProperties.SetItemStatus(NetworkBtn, "disconnected");
        ToolTipService.SetToolTip(NetworkBtn, n.Tip);
        Host.Log.Line($"network: offline ({why}): {n.Label}");
    }

    /// net.js globe() + SLASH, on the 16 DIP grid.
    void DrawOffline()
    {
        NetworkHost.Children.Clear();
        NetworkHost.Children.Add(PathEl(Circle(8, 8, 5.6), false, 1.2));
        NetworkHost.Children.Add(PathEl("M2.6 8h10.8M8 2.4c-1.8 1.9-1.8 9.3 0 11.2M8 2.4c1.8 1.9 1.8 9.3 0 11.2", false, 1.1));
        NetworkHost.Children.Add(PathEl("M2.2 2.2l11.6 11.6", false, 1.3));
        NetworkHost.Opacity = BarIslands.OfflineOpacity;
    }
}
