using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Commands;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Platform;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

/// The bar's settings links (lib/open-route.js): Mantle Settings at the page asked for; when it does not open, Windows'
/// own page, and the strip says so with the reason for eight seconds. A test run never comes here: its links are dry.
public sealed partial class BarWindow
{
    const string FellBackChip = "fellback";
    const int FellBackMs = 8000;
    DispatcherQueueTimer? _fellBack;

    internal async Task<SettingsLink.Said> OpenSettingsLink(string target, string via)
    {
        var said = await SettingsLink.OpenAsync(target, async args => {
            args["via"] = via;
            return _r7Link == null ? CommandResult.Fail(BarAnswer.NoRoad) : await _r7Link.CallAsync("settings.open", BarPress.Opens("settings", args));
        }, at => {
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(at) { UseShellExecute = true })?.Dispose();
                return null;
            } catch (Exception e) { return PlatformWords.Why(e); }
        });
        Host.Log.Line($"bar: settings link {target}: " + (!said.Ok ? "did not open" : said.FellBack != null ? "Mantle Settings did not open, so Windows' did" : "opened"));
        if (said.FellBack == null) return said;
        if (_chips.Fail(FellBackChip, SettingsLink.FellBackTitle, "Mantle Settings did not open: " + said.FellBack, "warn")) RenderPip(force: true);
        if (_fellBack == null) {
            _fellBack = DispatcherQueue.CreateTimer();
            _fellBack.Interval = TimeSpan.FromMilliseconds(FellBackMs);
            _fellBack.IsRepeating = false;
            _fellBack.Tick += (_, _) => {
                if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
                if (_chips.Clear(FellBackChip)) RenderPip(force: true);
            };
        }
        _fellBack.Stop(); _fellBack.Start();
        return said;
    }
}
