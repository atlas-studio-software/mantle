using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;

namespace Mantle.Core.Features;

// ---- one resting feature awake for a press on the bar (changed for native only, the user, 2026-11-16) ----
// Electron refuses everything a resting feature is asked. Here a panel that the user opens by PRESSING it on the bottom bar
// works during a rest: the one feature it asks is installed for it, and it rests again when that panel closes. Everything
// else keeps the old rule. While a guest is up its rest is still on (F.Resting stays set): its chords and watched keys stay
// with Windows, and only the panel that woke it is answered. Nothing here runs unless a press asks for it: no timer, no poll.
public sealed partial class FeatureHost
{
    /// Surfaces (the launcher, Mantle Settings) that a press on the bar opened during a rest: what they ask counts as the press.
    readonly HashSet<string> _pressed = new(StringComparer.Ordinal);

    /// <summary>Makes the window of a feature that has one, before the feature is woken (App: SurfaceSet.Ready on the UI
    /// thread). Null = ready, else why not. Only for a press whose panel IS the feature (settings.open).</summary>
    public Func<string, Task<string?>>? ReadyWindow { get; set; }
    /// The way back when the feature then did not wake: that window is not needed after all.
    public Action<string>? DropWindow { get; set; }

    /// <summary>A surface that a press on the bar opened during a rest opens (true) or is closed (false).</summary>
    public void PressedOpen(string surface, bool open)
    {
        if (open) { _pressed.Add(surface); return; }
        _pressed.Remove(surface);
        LetGo(surface);
    }

    /// Did a press on the bar open that surface during a rest, and is it still open?
    public bool IsPressed(string surface) => _pressed.Contains(surface);

    /// <summary>A row in a surface that a press on the bar opened (the launcher) asks for a feature's own window during a rest:
    /// the same press on that window, as the bar's icon sends. That window holds the feature awake, not the surface it was
    /// asked from, which closes at once. Null = no such press, or the feature is not resting: open it the usual way.</summary>
    public ValueTask<CommandResult>? OpenPressed(string feature, JsonObject args, string surface)
    {
        if (!_pressed.Contains(surface) || !_features.TryGetValue(feature, out var f) || f.Resting == null) return null;
        args[RestRule.PressField] = RestRule.PressBar;
        args[RestRule.PanelField] = feature;
        return _o.Commands.CallAsync(feature + ".open", args, surface);
    }

    /// <summary>A panel closed: every feature only it held awake goes back to resting. Nothing to do when it held none.</summary>
    public void LetGo(string panel)
    {
        foreach (var n in _order)
        {
            var f = _features[n];
            if (f.Holds.Remove(panel)) Again(f);
        }
    }

    /// The features awake for a press right now, although the rest goes on.
    public IReadOnlyList<string> Awake => _order.Select(n => _features[n]).Where(f => f.Awake).Select(f => f.Name).ToArray();

    static bool Held(F f) => f.Holds.Count > 0;

    /// Back to resting, when nothing holds it any more and its rest is still on.
    void Again(F f)
    {
        if (!f.Awake || f.Resting == null || Held(f) || f.Calls > 0 || f.WakeP != null || _stopping != null) return;
        Log($"{f.Name}: the panel that woke it is closed; it rests again");
        _ = RestOne(f, f.Resting);
    }

    /// Is this call a press on the bar, or a surface that such a press opened? And which panel holds the feature awake after
    /// it: null = none, only the call itself does (a row in a menu that is already closed).
    (bool Yes, string? Panel) PressOf(CommandCall call)
    {
        if (_pressed.Contains(call.Caller))
            return (true, (Str(call.Args, RestRule.PressField) == RestRule.PressBar ? Str(call.Args, RestRule.PanelField) : null) ?? call.Caller);
        if (RestRule.AskOf(call.Caller, Str(call.Args, RestRule.PressField)) != SurfaceAsk.BarPress) return (false, null);
        return (true, Str(call.Args, RestRule.PanelField));
    }

    static string RestingWords(F f) => $"{f.Label} is {FeatureRules.RestWords(f.Resting!)}; it is back when the game exits";

    /// A command of a feature that rests: refused in words, unless a press on the bar asks.
    async ValueTask<CommandResult> RestingCall(F f, string full, CommandCall call)
    {
        var (press, panel) = PressOf(call);
        if (!press) return CommandResult.Fail(RestingWords(f));
        if (panel != null) f.Holds.Add(panel);
        f.Calls++;
        try
        {
            if (await WakeOne(f, panel) is { } no) return CommandResult.Fail(no);
            if (_stopping != null || f.Stopped) return CommandResult.Fail($"{f.Label} is stopped (Mantle put Windows back)");
            if (!f.Handlers.TryGetValue(full, out var handler)) return CommandResult.Fail($"{f.Label} woke up without \"{full}\"");
            CommandResult r;
            try { r = await handler(call); }
            catch (Exception e) { return CommandResult.Fail($"{full} failed: {Words(e)}"); }
            if (!r.Ok && panel == f.Name) NotOpened(f, panel);   // its own window never opened, so nothing would ever let go of it
            return r;
        }
        finally { f.Calls--; Again(f); }
    }

    /// The window made for the press is not needed after all. One that is already on screen from an earlier press stays
    /// (SurfaceSet.Gone looks); with no window to ask, the hold itself goes.
    void NotOpened(F f, string panel)
    {
        if (DropWindow != null) DropWindow(panel); else f.Holds.Remove(panel);
    }

    /// Null = it runs now. Presses that come while it wakes share the one wake.
    async Task<string?> WakeOne(F f, string? panel)
    {
        if (f.WakeP != null) return await f.WakeP;
        if (f.Awake || f.Resting == null) return null;
        var t = Run();
        if (!t.IsCompleted) f.WakeP = t;
        return await t;

        async Task<string?> Run()
        {
            try
            {
                if (f.RestP != null) await f.RestP;   // the press came while it was still being stopped
                bool window = panel == f.Name && ReadyWindow != null;
                if (window && await ReadyWindow!(f.Name) is { } no)
                {
                    f.Holds.Remove(panel!);
                    return $"{f.Label} could not open: {no}";
                }
                if (_stopping != null) return $"{f.Label} is stopped (Mantle put Windows back)";
                if (f.Resting == null || f.Awake) return null;   // the rest ended meanwhile, and that woke it
                Log($"{f.Name}: woken for a press on the bar{(panel == null ? "" : $" ({panel})")}; the rest goes on");
                var names = f.Commands.Keys.ToArray();
                DropAll(f);
                f.Awake = true;
                f.Stopped = false;
                f.Handle = null;
                f.LateInstall = false;
                f.Ok = true;
                f.Reason = "starting";
                await InstallOne(f);
                if (f.Running) return f.LateInstall ? $"{f.Label} did not open: {f.Reason}" : null;
                var why = f.Reason;
                if (f.Resting != null)
                {
                    // back to resting, so the next press (or the end of the game) tries again
                    f.Awake = false;
                    f.Stopped = true;
                    f.Ok = true;
                    f.Reason = FeatureRules.RestWords(f.Resting);
                    f.Holds.Clear();
                    foreach (var name in names) KeepAnswering(f, name);
                    if (window) DropWindow?.Invoke(f.Name);
                    Publish(f);
                }
                return $"{f.Label} could not open: {why}";
            }
            catch (Exception e) { return $"{f.Label} could not open: {Words(e)}"; }
            finally { f.WakeP = null; }
        }
    }

    /// The command of a feature whose wake failed: it still answers while the rest goes on.
    void KeepAnswering(F f, string full)
        => f.Commands[full] = _o.Commands.Register(new CommandRegistration(full, $"the {f.Name} feature",
            call => f.Resting != null ? RestingCall(f, full, call) : new(CommandResult.Fail($"{f.Label} is not running: {f.Reason}"))));
}
