using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.TopBar;

// Which full-screen window counts as a video (lib/features/topbar.js videoFor, TOP-273..278). Pure: a window as the
// sidecar's focus snapshot says it, the media sessions as the media service says them, and the answer. Music in another
// app is never a video: a playing session counts only when it belongs to the window in front.

/// <summary>The full-screen window the bar stepped aside for as a video, and how it was recognised.</summary>
public sealed record TopBarVideoHit(string Hwnd, string App, string How, string? Aumid, string Why);
/// <summary>Any other full-screen window the bar stepped aside for.</summary>
public sealed record TopBarFullHit(string Hwnd, string App);

public static class TopBarVideo
{
    static readonly HashSet<string> PlayerExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc.exe", "mpv.exe", "mpvnet.exe", "potplayer.exe", "potplayer64.exe", "potplayermini.exe", "potplayermini64.exe",
        "mpc-hc.exe", "mpc-hc64.exe", "mpc-be.exe", "mpc-be64.exe", "video.ui.exe", "netflix.exe", "wmplayer.exe",
    };
    static readonly (string Pkg, string Name)[] PlayerPackages = { ("microsoft.zunevideo", "Movies & TV"), ("4df9e0f8.netflix", "Netflix") };
    const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex MozillaId = new("^[0-9a-f]{16}$", Rx);
    // a browser names its session with its own id, not with its exe
    static readonly Dictionary<string, Regex> BrowserIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = new("^chrome", Rx), ["msedge.exe"] = new("^msedge", Rx), ["brave.exe"] = new("^brave", Rx),
        ["opera.exe"] = new("^opera", Rx), ["vivaldi.exe"] = new("^vivaldi", Rx),
        ["firefox.exe"] = MozillaId, ["librewolf.exe"] = MozillaId, ["floorp.exe"] = MozillaId, ["waterfox.exe"] = MozillaId,
    };
    // words too common to prove that an exe and a session are the same app
    static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
        { "com", "app", "apps", "exe", "www", "microsoft", "windows", "google", "mozilla", "desktop", "player", "media", "electron", "client", "main" };
    static readonly Regex PackageId = new("_[a-z0-9]{13}$", Rx);
    static readonly Regex NotWord = new("[^a-z0-9]+", RegexOptions.CultureInvariant);

    static string S(JsonObject? o, string k) => o != null && o[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    static bool B(JsonObject? o, string k) => o != null && o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static string FileOf(string? path) => (path ?? "").Split('\\', '/').Last().ToLowerInvariant();
    static string NameOf(JsonObject f) => TopBarModel.AppName(f) is { Length: > 0 } n ? n : FileOf(S(f, "exe"));

    /// A full-screen window of another app (never the desktop, Mantle, or the lock screen).
    public static bool FullScreen(JsonObject? f) => f != null && !B(f, "self") && !B(f, "shell") && B(f, "fullscreen")
        && TopBarRules.LockScreen(S(f, "exe"), S(f, "desc"), false) == null;

    /// TOP-273: the name of a known video player, or null.
    public static string? KnownPlayer(JsonObject? f)
    {
        if (f == null) return null;
        string exe = S(f, "exe").ToLowerInvariant(), id = S(f, "appid").ToLowerInvariant();
        foreach (var (pkg, name) in PlayerPackages)
            if (exe.Contains("\\windowsapps\\" + pkg + "_", StringComparison.Ordinal) || id.StartsWith(pkg + "_", StringComparison.Ordinal)) return name;
        return PlayerExes.Contains(FileOf(exe)) ? NameOf(f) : null;
    }

    public static bool Playing(JsonObject? s) => B(s, "playing") || S(s, "status") == "playing";

    /// TOP-274: how this media session belongs to this window ("app id", "exe", "package", "browser", "name"), or null.
    public static string? SessionMatch(JsonObject? f, JsonObject? s)
    {
        string id = S(s, "aumid").Trim();
        if (f == null || id.Length == 0) return null;
        string exe = S(f, "exe").ToLowerInvariant(), file = FileOf(exe), appid = S(f, "appid");
        if (appid.Length > 0 && string.Equals(appid, id, StringComparison.OrdinalIgnoreCase)) return "app id";
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return file.Length > 0 && FileOf(id) == file ? "exe" : null;
        string head = id.Split('!')[0];
        if (id.Contains('!') || PackageId.IsMatch(head))
        {
            string pkg = head.Split('_')[0].ToLowerInvariant();
            if (pkg.Length > 0 && exe.Contains("\\windowsapps\\" + pkg + "_", StringComparison.Ordinal)) return "package";
        }
        if (BrowserIds.TryGetValue(file, out var rx) && rx.IsMatch(id)) return "browser";
        string stem = file.EndsWith(".exe", StringComparison.Ordinal) ? file[..^4] : file;
        return stem.Length >= 3 && !Generic.Contains(stem) && NotWord.Split(id.ToLowerInvariant()).Contains(stem) ? "name" : null;
    }

    /// Mantle Player's own full-screen picture (better: Electron's top bar stays over it). The focus events leave Mantle's windows
    /// out, so the player says it is full screen, and it counts while a window of Mantle's is in front: another app, or the
    /// player leaving full screen, brings the bar back.
    public static TopBarVideoHit? Own(bool full, bool selfInFront) => full && selfInFront ? OwnHit : null;
    public const string OwnHow = "its own word";
    static readonly TopBarVideoHit OwnHit = new("own", "Mantle Player", OwnHow, null, "Mantle Player is full screen");

    /// TOP-273..276, 280: the video in front, or null. A held one stays while its window is still full screen (a paused video,
    /// an ad between two sessions): only leaving full screen or the foreground ends it.
    public static TopBarVideoHit? VideoFor(JsonObject? f, IEnumerable<JsonObject> sessions, TopBarVideoHit? held)
    {
        if (!FullScreen(f)) return null;
        string hwnd = S(f, "hwnd");
        if (held != null && held.Hwnd == hwnd) return held;
        if (KnownPlayer(f) is { } player) return new(hwnd, player, "player", null, $"{player} is a video player");
        foreach (var s in sessions)
            if (Playing(s) && SessionMatch(f, s) is { } how)
                return new(hwnd, NameOf(f!), how, S(s, "aumid"), $"its media session ({S(s, "aumid")}) is playing, matched by {how}");
        return null;
    }

    /// TOP-260: any other full-screen window, latched on its handle the same way.
    public static TopBarFullHit? FullFor(JsonObject? f, TopBarFullHit? held)
    {
        if (!FullScreen(f)) return null;
        string hwnd = S(f, "hwnd");
        return held != null && held.Hwnd == hwnd ? held : new(hwnd, NameOf(f!));
    }

    /// TOP-262: why a latched window let go.
    public static string EndWord(JsonObject? f, string heldHwnd) => f == null || S(f, "hwnd") != heldHwnd ? "lost the foreground" : "left full screen";
}
