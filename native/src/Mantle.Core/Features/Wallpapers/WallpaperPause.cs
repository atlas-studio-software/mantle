using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>The window in front. Its rectangle and the work area are physical pixels: left, top, right, bottom.</summary>
public sealed record FrontWindow(long Hwnd, int Pid, string Exe, string Title, bool FullScreen, (int L, int T, int R, int B) Rect);

/// <summary>Everything the pause rules look at. The defaults mean "nothing is going on".</summary>
public sealed record PauseInputs
{
    /// He pressed pause.
    public bool PausedByUser { get; init; }
    /// The reason game mode gives while a game runs (paused, not unloaded), else null.
    public string? Game { get; init; }
    /// What runs while Mantle rests ("a game runs"), else null. Unloads.
    public string? Resting { get; init; }
    public bool Locked { get; init; }
    public bool Asleep { get; init; }
    public bool OnBattery { get; init; }
    public bool Remote { get; init; }
    public FrontWindow? Front { get; init; }
    public (int L, int T, int R, int B) WorkArea { get; init; }
    /// Mantle's own process: its windows never pause the wallpaper.
    public int OwnPid { get; init; }
}

/// <summary>What the wallpaper does now. <paramref name="Kinds"/> are the only words of it the log may carry.</summary>
public sealed record PauseDecision(bool Paused, bool Unload, string Reason, IReadOnlyList<string> Kinds)
{
    public static readonly PauseDecision Unknown = new(false, false, "not checked yet", Array.Empty<string>());
    public bool Same(PauseDecision o) => Paused == o.Paused && Unload == o.Unload && Reason == o.Reason;
}

/// <summary>What came of asking which window is in front.</summary>
public enum FrontCheck
{
    Answered,
    /// The helper is still starting: not a fault, asked again.
    Starting,
    NotRunning, NotAnswering,
    /// This answer did not come in time.
    Late,
    Failed,
    /// It answered without saying whether the window is full screen.
    OldHelper,
}

public static class WallpaperPause
{
    const int Slack = 4;   // an auto-hide taskbar leaves a maximised window a pixel or two short of the edge

    /// <summary>Play, pause or unload, and why. Pure.</summary>
    public static PauseDecision Decide(PauseInputs i, WallpaperRules rules)
    {
        var why = new List<(string Rule, string Kind, string Text)>();
        void Add(string rule, string kind, string text) { if (rule != "ignore") why.Add((rule, kind, text)); }
        if (i.PausedByUser) Add("pause", "you", "you paused it");
        if (!string.IsNullOrEmpty(i.Game)) Add("pause", "game", i.Game);
        if (!string.IsNullOrEmpty(i.Resting)) Add("kill", "rest", $"Mantle is resting while {i.Resting}");
        if (i.Locked) Add("pause", "locked", "the screen is locked");
        if (i.Asleep) Add("pause", "sleep", "the PC is going to sleep");
        if (i.OnBattery) Add(rules.Battery, "battery", "the PC is on battery (your Lively rule)");
        if (i.Remote) Add(rules.Remote, "remote", "this is a remote desktop session (your Lively rule)");
        string front = "";
        if (i.Front is { Hwnd: not 0 } f) {
            string exe = Path.GetFileName(f.Exe ?? ""), who = exe != "" ? exe : f.Title is { Length: > 0 } t ? t : "an unnamed window";
            // The desktop itself covers the whole screen, and is where the wallpaper shows.
            bool shell = exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && f.Title is null or "" or "Program Manager";
            if (f.Pid != i.OwnPid && !shell) {
                front = who;
                string name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
                var app = rules.Apps.FirstOrDefault(r => r.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (app.Key != null) Add(app.Value, "app rule", $"{who} is in front (your Lively rule for {app.Key})");
                else if (f.FullScreen || Fills(f.Rect, i.WorkArea)) Add(rules.Fullscreen, "full screen", $"{who} {(f.FullScreen ? "is full screen" : "fills the screen")} in front");
                else Add(rules.Focus, "focus", $"{who} has focus (your Lively rule)");
            }
        }
        if (why.Count == 0) return new(false, false, front == "" ? "playing" : $"playing ({front} is in front, which does not pause it)", Array.Empty<string>());
        return new(true, why.Any(w => w.Rule == "kill"), string.Join("; ", why.Select(w => w.Text)), why.Select(w => w.Kind).ToArray());
    }

    static bool Fills((int L, int T, int R, int B) w, (int L, int T, int R, int B) area)
        => area.R > area.L && area.B > area.T && w.L <= area.L + Slack && w.T <= area.T + Slack && w.R >= area.R - Slack && w.B >= area.B - Slack;

    /// <summary>How long one front-window question may take: longer while the helper starts and just after, its busiest moment.</summary>
    public static TimeSpan Budget(bool starting, TimeSpan? sinceReady)
        => TimeSpan.FromMilliseconds(starting || sinceReady is { } s && s >= TimeSpan.Zero && s < TimeSpan.FromSeconds(5) ? 4000 : 1500);

    /// Was this session started over remote desktop? <paramref name="sessionName"/> is %SESSIONNAME%.
    public static bool IsRemote(string? sessionName) => sessionName?.StartsWith("RDP-", StringComparison.OrdinalIgnoreCase) == true;

    static string Word(string rule) => rule switch { "pause" => "pause", "ignore" => "keep playing", "kill" => "unload the wallpaper", _ => rule };

    /// <summary>The rules as the picker lists them.</summary>
    /// <param name="videoOnGraphicsCard">null = not known</param>
    public static IReadOnlyList<WallpaperRuleLine> Lines(WallpaperRules r, bool? videoOnGraphicsCard) => new WallpaperRuleLine[] {
        new("An app is full screen or maximised", Word(r.Fullscreen), true, "Mantle asks which window is in front once a second (and at once when a full-screen app takes the screen)."),
        new("Another app has focus", Word(r.Focus), true, ""),
        new("Which windows count", "the window in front", r.Algorithm == "foreground", r.Algorithm == "foreground" ? ""
            : $"Lively was set to \"{r.Algorithm}\", which also counts windows BEHIND the one in front. Mantle only looks at the front window, so a small window over a maximised one keeps the wallpaper playing."),
        new("On battery", Word(r.Battery), true, ""),
        new("Remote desktop", Word(r.Remote), true, "Checked when Mantle starts; a session that becomes remote later is not noticed."),
        new("Battery saver", Word(r.PowerSave), r.PowerSave == "ignore", r.PowerSave == "ignore" ? "" : "Mantle cannot read battery saver, so this rule is not applied."),
        new("Per-app rules", r.Apps.Count > 0 ? string.Join(", ", r.Apps.Select(a => $"{a.Key}: {Word(a.Value)}")) : "none", true, ""),
        new("Mouse to web wallpapers", r.InputForward >= 1 ? "cursor position" : "off", true, r.InputForward >= 1 ? "Movement only: the desktop layer sits under the icons, so clicks go to the icons." : ""),
        new("Video decoding", videoOnGraphicsCard switch { true => "on the graphics card", false => "on the processor", _ => "not known yet" }, true,
            videoOnGraphicsCard == false ? "The graphics card cannot decode video right now, so playing a video wallpaper costs more processor time." : ""),
        new("Sound", "muted", true, r.SoundVolume is double v
            ? $"Lively played sound at {Data.JsJson.Number(v)}%{(r.SoundOnlyOnDesktop ? " (only while the desktop was in view)" : "")}; Mantle plays every wallpaper muted." : ""),
    };
}

/// <summary>One pause rule in the picker. <paramref name="Honoured"/> false = Mantle cannot do it, and the note says why.</summary>
public sealed record WallpaperRuleLine(string Label, string Value, bool Honoured, string Note);

/// <summary>
/// Holds what is known and decides again when it changes. It has no timer and asks nothing itself: the host asks which window is
/// in front (each second while <see cref="WantsChecks"/>, and at once on <see cref="CheckNow"/>) and gives the answer to <see cref="Front"/>.
/// </summary>
public sealed class WallpaperPauser
{
    readonly object _lock = new();
    readonly Action<string> _log;
    readonly WallpaperRules _rules;
    PauseInputs _in;
    int _late;
    bool _logged;

    public WallpaperPauser(WallpaperRules rules, int ownPid = 0, bool remote = false, Action<string>? log = null)
    {
        _rules = rules;
        _log = log ?? (_ => { });
        _in = new PauseInputs { OwnPid = ownPid, Remote = remote };
    }

    public WallpaperRules Rules => _rules;
    public PauseDecision Now { get; private set; } = PauseDecision.Unknown;
    /// "" or why the front window is not known, so a full-screen app does not pause the wallpaper.
    public string Trouble { get; private set; } = "";
    /// Is there a wallpaper to pause?
    public bool HasPick { get; private set; }

    /// <summary>Is there any point in asking for the front window? No while nothing is picked, while Mantle rests, and while the
    /// wallpaper is held for a reason no window can change: then nothing at all runs.</summary>
    public bool WantsChecks { get { lock (_lock) return HasPick && _in is { Resting: null, Game: null, PausedByUser: false, Locked: false, Asleep: false }; } }

    /// The decision changed.
    public event Action<PauseDecision>? Changed;
    /// <see cref="Trouble"/> changed.
    public event Action? TroubleChanged;
    /// Ask for the front window now, not at the next second.
    public event Action? CheckNow;

    void Set(Func<PauseInputs, PauseInputs> change, bool check)
    {
        PauseDecision? tell = null;
        lock (_lock) {
            _in = change(_in);
            var d = WallpaperPause.Decide(HasPick ? _in : _in with { Front = null }, _rules);
            if (!d.Same(Now)) tell = Now = d;
            if (d.Paused != _logged) { _logged = d.Paused; _log(d.Paused ? $"paused ({string.Join(", ", d.Kinds)})" : "playing again"); }
        }
        if (tell != null) Changed?.Invoke(tell);
        if (check && WantsChecks) CheckNow?.Invoke();
    }

    public void Pick(bool has) { lock (_lock) HasPick = has; Set(i => has ? i : i with { Front = null }, true); }
    public void PausedByUser(bool on) => Set(i => i with { PausedByUser = on }, !on);
    public void Locked(bool on) => Set(i => i with { Locked = on }, !on);
    public void Asleep(bool on) => Set(i => i with { Asleep = on }, !on);
    public void OnBattery(bool on) => Set(i => i with { OnBattery = on }, true);
    /// <summary>Game mode holds it paused with this reason, or lets go (null).</summary>
    public void Game(string? reason) => Set(i => i with { Game = string.IsNullOrEmpty(reason) ? null : reason }, string.IsNullOrEmpty(reason));

    /// <summary>Mantle rests while this runs ("a game runs"): the wallpaper is unloaded. Null brings it back.</summary>
    public (bool Unloaded, bool Had) Rest(string? what)
    {
        what = string.IsNullOrEmpty(what) ? null : what;
        Set(i => i with { Resting = what }, what == null);
        return (what != null, HasPick);
    }

    /// <summary>What came of asking for the front window. One late answer changes nothing: the wallpaper stays as it was, and only
    /// two in a row are said.</summary>
    public void Front(FrontCheck what, FrontWindow? window = null, (int L, int T, int R, int B) workArea = default)
    {
        const string so = ", so a full-screen app does not pause the wallpaper";
        bool told;
        string trouble;
        lock (_lock) {
            if (what == FrontCheck.Late && ++_late < 2) return;
            if (what != FrontCheck.Late) _late = 0;
            trouble = what switch {
                FrontCheck.NotRunning => "Mantle's helper is not running" + so,
                FrontCheck.NotAnswering => "Mantle's helper is not answering" + so,
                FrontCheck.OldHelper => "Mantle's helper is out of date" + so + ". Updating Mantle fixes this",
                FrontCheck.Late or FrontCheck.Failed => "Mantle could not check which window is in front" + so,
                _ => "",
            };
            told = trouble != Trouble;
            Trouble = trouble;
        }
        if (told) { if (trouble != "") _log(trouble); TroubleChanged?.Invoke(); }
        Set(i => i with { Front = what is FrontCheck.Answered or FrontCheck.OldHelper ? window : null, WorkArea = workArea }, false);
    }

    /// Lock and sleep cannot be heard: said in the log.
    public void NoPowerEvents(string why) => _log($"power events are not available ({WallpaperPaths.Scrub(why)}); lock and sleep do not pause the wallpaper");
}
