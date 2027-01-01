using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Bar.Frame;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.Launcher;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Mantle.Core.Platform;

namespace Mantle.App;

// Lane n-bar: the Mantle mark opens and closes the launcher (ui/bar/bar.js el.start; BAR-044, BAR-045), and any click the
// bar passes on to Mantle or to Windows says so on the "more" pip when it did not work (bar.js act and keys; BAR-070).
public sealed partial class BarWindow
{
    // The press itself can take the keyboard off an open launcher, which closes it: that click has done its job and must not
    // open the launcher again (lib/surface-gate.js "the same click closed it"; LAU-260). Core's StartClick settles it.
    long _startPressAt = -1;

    void StartMark()
    {
        StartBtn.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _startPressAt = Environment.TickCount64), true);
        StartBtn.Click += (_, _) => {
            long press = _startPressAt;
            _startPressAt = -1;
            Popups?.Close("the Mantle mark");
            StartAsk ask = Surfaces.Launcher.LauncherSurface.StartSees.Click(press);
            if (ask == StartAsk.Nothing) Host.Log.Line("launcher: the Start button: this click has already closed it");
            else _ = BarPress.Hold(StartBtn, AskLauncher(ask == StartAsk.Close));
        };
    }

    async Task<bool> AskLauncher(bool close)
    {
        JsonObject args = BarPress.Only(new JsonObject { ["name"] = "launcher", ["why"] = "the Start button" });
        if (!close) return await Ask("surface.show", args, "launcher", "Launcher did not open");
        try { return await Ask("surface.hide", args, "launcher", "Launcher did not close"); }
        finally { Surfaces.Launcher.LauncherSurface.StartSees.CloseAnswered(); }
    }

    /// One command for one click; a refusal is a warn chip under <paramref name="key"/> until the next one that works.
    async Task<bool> Ask(string command, JsonObject? args, string key, string label, Func<string, string>? words = null)
    {
        string? why;
        if (_r7Link == null) why = BarAnswer.NoRoad;
        else {
            try { why = BarAnswer.Failure(await _r7Link.CallAsync(command, args)); }
            catch (Exception e) { why = PlatformWords.Why(e); }
        }
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return why == null;
        if (why != null) Host.Log.Line($"bar: {command} failed: {why}");
        if (why == null ? _chips.Clear(key) : _chips.Fail(key, label, words?.Invoke(why) ?? why, "warn")) RenderPip(force: true);
        return why == null;
    }

    /// Windows' own panel through its key (sys.keys, a dry run in a test).
    Task PressKeys(string combo, string what)
        => Ask("sys.keys", new JsonObject { ["combo"] = combo }, "keys", "Windows panel did not open", why => $"Windows did not open its {(what.StartsWith("Windows ", StringComparison.Ordinal) ? what[8..] : what)} panel: {why}");

    // ------------------------------------------------------------------ sleep and wake (BAR-154, BAR-180)
    long _sleptAt = -1;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _wake;

    /// WM_POWERBROADCAST, on the UI thread.
    void PowerSaid(long what)
    {
        const long Suspend = 0x04, ResumeAutomatic = 0x12;
        if (what == Suspend) { _qs?.Asleep(true); _sleptAt = Environment.TickCount64; Host.Log.Line("bar: " + BarWake.Asleep); return; }
        if (what != ResumeAutomatic) return;
        _qs?.Asleep(false);
        Host.Log.Line("bar: " + BarWake.Say(_sleptAt < 0 ? null : Environment.TickCount64 - _sleptAt));
        _sleptAt = -1;
        Timer(ref _wake, BarWake.PutBackMs, () => PutBack(BarWake.Why));
    }

    /// Put the bar where it belongs even when the screen looks unchanged: Windows may have moved it while the PC woke.
    void PutBack(string why)
    {
        Replace(why);
        if (FrameMode == "dock" || !IsUp) return;   // dock: Replace asked Windows for the edge again; hidden: the next reveal places it
        Move();
        RaiseBar(why);
    }
}
