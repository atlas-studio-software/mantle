using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.Pinned;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// What a pin or a launcher row opens. <paramref name="TargetKnown"/>: the caller already read the shortcut (even when
/// it found no target), so it is not read again.
/// </summary>
public sealed record SpotifyItem(string? Exe = null, string? Target = null, string? Args = null, string? LnkPath = null,
    string? Path = null, string? Aumid = null, bool TargetKnown = false);

/// <summary>
/// What became of it. Handled false: the caller opens the item as before; Why then says why (null: it is not Spotify),
/// and Quiet that nobody needs to be told. Why and Detail never carry a path.
/// </summary>
public sealed record SpotifyLaunched(bool Handled, bool Spotify, string? Action = null, string? Why = null, bool Quiet = true,
    bool Running = false, int Pid = 0, string? Via = null, string? Hide = null, string? Detail = null);

/// <summary>
/// Between the launches and the Spotify feature. Launched: a hidden Spotify was started, its window is to be put away.
/// Opening: a running one was brought forward, so the user wants to see it. Host thread only.
/// </summary>
public sealed class SpotifyBus
{
    public static SpotifyBus Shared { get; } = new();

    readonly List<(Action<int, string> Launched, Action<string> Opening)> _all = new();

    public IDisposable Listen(Action<int, string> launched, Action<string> opening)
    {
        var one = (launched, opening);
        _all.Add(one);
        return new Off(() => _all.Remove(one));
    }

    /// False: nobody listened.
    public bool Launched(int pid, string source)
    {
        var all = _all.ToArray();
        foreach (var l in all) l.Launched(pid, source);
        return all.Length > 0;
    }

    public void Opening(string source)
    {
        foreach (var l in _all.ToArray()) l.Opening(source);
    }

    sealed class Off : IDisposable
    {
        Action? _undo;
        public Off(Action undo) { _undo = undo; }
        public void Dispose() { var u = _undo; _undo = null; u?.Invoke(); }
    }
}

/// <summary>
/// A pin or a launcher row that is Spotify starts it hidden, with the port that Up next needs, as the card's Start does
/// (lib/spotify-launch.js). Only while it is not running: a running one is brought forward by the normal open, never
/// restarted. The Store build is not matched (it lives elsewhere), nor a shortcut with its own arguments (they would be
/// lost). Never throws. Host thread only.
/// </summary>
public sealed class SpotifyLauncher
{
    const string RoamingAppData = "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}";
    static readonly Regex Folder = new(@"\A(\{[0-9A-Fa-f-]{36}\})(?=[\\/])", RegexOptions.CultureInvariant);
    static readonly Regex Quoted = new("\\A\"(.*)\"\\z", RegexOptions.CultureInvariant);
    static readonly Regex Rooted = new(@"\A(?:[A-Za-z]:[\\/]|\\\\)", RegexOptions.CultureInvariant);
    static readonly Regex AnyPath = new(@"[A-Za-z]:\\[^\s]*", RegexOptions.CultureInvariant);

    readonly ISpotifyProc _proc;
    readonly string _exe;
    readonly SpotifyBus _bus;
    readonly Func<string, string?> _env;
    readonly Func<string, (string? Target, string? Args)?> _readLnk;
    bool _starting;
    int _startingPid;

    /// <param name="env">Environment variables (null: this process's).</param>
    /// <param name="readLnk">Reads a shortcut (null: the pins' own reader). It may throw.</param>
    public SpotifyLauncher(ISpotifyProc proc, string exe, SpotifyBus? bus = null, Func<string, string?>? env = null,
        Func<string, (string? Target, string? Args)?>? readLnk = null)
    {
        _proc = proc;
        _exe = exe;
        _bus = bus ?? SpotifyBus.Shared;
        _env = env ?? Environment.GetEnvironmentVariable;
        _readLnk = readLnk ?? (lnk => { var p = LnkFile.ParseFile(lnk); return (p.Target, p.Args); });
    }

    /// Every argument of the hidden start.
    public static IReadOnlyList<string> Arguments { get; } = AllArguments();
    static string[] AllArguments()
    {
        var a = new List<string> { SpotifyRules.Flag };
        a.AddRange(SpotifyRules.HiddenArgs);
        return a.ToArray();
    }

    /// <summary>How the item names this Spotify.exe ("exe", "target", "path", "lnk", "aumid"), or null.</summary>
    public string? Match(SpotifyItem? item)
    {
        var want = Norm(_exe);
        if (item == null || want.Length == 0) return null;
        if (Norm(item.Exe) == want) return string.IsNullOrWhiteSpace(item.Args) ? "exe" : null;
        if (Norm(item.Target) == want) return string.IsNullOrWhiteSpace(item.Args) ? "target" : null;
        foreach (var lnk in new[] { item.LnkPath, item.Path })
        {
            if (string.IsNullOrEmpty(lnk)) continue;
            if (Norm(lnk) == want) return "path";
            if (item.TargetKnown || !lnk.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) continue;
            (string? Target, string? Args)? r;
            try { r = _readLnk(lnk); } catch (Exception) { r = null; }   // unreadable: opened as before, and Windows says why
            if (r is { } l && Norm(l.Target) == want && string.IsNullOrWhiteSpace(l.Args)) return "lnk";
        }
        var aumid = (item.Aumid ?? "").Trim();
        if (aumid.Equals("Spotify.exe", StringComparison.OrdinalIgnoreCase) || (aumid.Length > 0 && Norm(aumid) == want)) return "aumid";
        return null;
    }

    /// <param name="enabled">Whether the Spotify queue is on.</param>
    /// <param name="dryRun">A test run: says what it would start.</param>
    /// <param name="source">Who asked, for the log ("the pinned icon", "the launcher").</param>
    public async Task<SpotifyLaunched> Launch(SpotifyItem? item, bool enabled, bool dryRun, string source)
    {
        string? via;
        try { via = Match(item); }
        catch (Exception e) { return new(false, false, Why: $"the Spotify check failed: {PlatformWords.Why(e)}"); }
        if (via == null) return new(false, false);
        if (!enabled) return As("the Spotify queue is off in Mantle’s tray menu, so Spotify opens the normal way", quiet: true);
        if (_starting)
            return new(true, true, "already-starting", Pid: _startingPid, Via: via,
                Hide: "a click a moment ago is still starting Spotify, so this one started nothing");

        _starting = true;
        _startingPid = 0;
        try
        {
            if (!_proc.Exists(_exe))
                return As("Spotify isn’t installed where Mantle starts it from (Spotify.exe in your AppData folder), so it opens the normal way, without Up next");
            IReadOnlyList<int> pids;
            try { pids = await _proc.Running().ConfigureAwait(true); }
            catch (Exception e) { return As($"could not tell whether Spotify is running ({PlatformWords.Why(e)}), so it opens the normal way, without Up next"); }
            if (pids.Count > 0)
            {
                _bus.Opening(source);
                return As("Spotify is already running, so opening it only brings it forward", quiet: true) with { Running = true };
            }
            if (dryRun)
                return new(true, true, "dry-run", Via: via, Why: $"dry run: would start Spotify.exe {string.Join(' ', Arguments)}");
            var (pid, reason) = await _proc.Launch(_exe, Arguments).ConfigureAwait(true);
            if (pid <= 0) return As("Spotify would not start with Up next, so it opens the normal way") with { Detail = Short(reason ?? "no answer") };
            _startingPid = pid;
            bool heard;
            try { heard = _bus.Launched(pid, source); } catch (Exception) { heard = false; }   // it did start: the answer says that its window was not hidden
            return new(true, true, "launched", Pid: pid, Via: via, Hide: heard
                ? "the Spotify feature hides its window once its page is up"
                : "nothing was listening to hide the window, so Spotify stays minimized");
        }
        catch (Exception e) { return As($"starting Spotify with Up next failed ({PlatformWords.Why(e)}), so it opens the normal way"); }
        finally { _starting = false; }
    }

    static SpotifyLaunched As(string why, bool quiet = false) => new(false, true, Why: why, Quiet: quiet);

    static string Short(string s)
    {
        s = AnyPath.Replace(s, "<path>");
        return s.Length > 120 ? s[..120] : s;
    }

    /// An absolute path, its variables and known folder filled in, lower case; "" for anything else.
    string Norm(string? p)
    {
        var s = Quoted.Replace((p ?? "").Trim(), "$1").Trim();
        if (s.Length == 0) return "";
        s = PinnedReader.ExpandVars(s, _env);
        var g = Folder.Match(s);
        if (g.Success && g.Groups[1].Value.Equals(RoamingAppData, StringComparison.OrdinalIgnoreCase) && _env("APPDATA") is { Length: > 0 } roaming)
            s = roaming + s[g.Length..];
        if (!Rooted.IsMatch(s)) return "";
        var parts = new List<string>();
        foreach (var part in s.Split('\\', '/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count > 1) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(part);
        }
        return (s[0] == '\\' ? "\\\\" : "") + string.Join('\\', parts).ToLowerInvariant();
    }
}
