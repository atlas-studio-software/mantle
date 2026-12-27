using System;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Args;
using Mantle.Core.Look;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>The one step that touches Windows' own wallpaper and lock screen (the App's goes through the sidecar). Never throws.</summary>
public interface IWindowsPictures
{
    Task<WindowsPicture> ReadAsync(bool lockScreen);
    /// Sets the file, filling the screen. <c>Note</c>: it is set, but something about it is not as asked.
    Task<(bool Ok, string Reason, string Note)> SetAsync(bool lockScreen, string file);
}

/// <summary>
/// Carries out <see cref="WindowsMatch"/> for the wallpaper and the lock screen after each share. A run that may not change Windows never
/// even reads it (<see cref="LeftAlone"/>). <paramref name="moved"/>: Windows' wallpaper was just set, so Explorer draws it again and the
/// desktop layer has to look at its place. <paramref name="lockScreen"/>: false = the lock screen stays the user's own.
/// </summary>
public sealed class WindowsFollow(IWindowsPictures? windows, Func<string?> leftAlone, Func<bool> lockScreen, Action moved, Action<string> log)
{
    readonly WindowsMatch _wall = new(false), _lock = new(true);
    readonly SemaphoreSlim _one = new(1, 1);
    string _said = "", _saidLock = "";

    public MatchState Wallpaper => _wall.State;
    public MatchState LockScreen => _lock.State;

    /// <summary>Why this run leaves Windows as it is, or null: only a <c>--live</c> run with a desktop layer, on the user's own folders, that
    /// no other shell shares them with. <paramref name="refused"/>: the write gate's answer about those folders; null = it may write there.</summary>
    public static string? LeftAlone(LaunchArgs args, DataPaths paths, string? refused)
        => args.Live && !args.Test && args.Desktop && paths.IsUserProfile && paths.IsUserLook && refused == null ? null : "Test run";

    /// <summary>After a share: <paramref name="pick"/> is what was shared, <paramref name="o"/> how that went.</summary>
    public async Task After(DesktopPick? pick, DesktopOutcome o)
    {
        // Windows' own picture (its id says so) is what Windows shows already
        if (pick == null || pick.Id.StartsWith("windows:", StringComparison.Ordinal) || o.What is not ("published" or "adopted" or "same")) return;
        await _one.WaitAsync().ConfigureAwait(false);
        try {
            string? no = leftAlone();
            if (await Set(_wall, false, pick, o.Still, no).ConfigureAwait(false)) moved();
            Say(_wall.State, ref _said);
            if (!lockScreen()) return;
            await Set(_lock, true, pick, o.Still, no).ConfigureAwait(false);
            Say(_lock.State, ref _saidLock);
        }
        catch (Exception e) { log($"matching Windows to the wallpaper failed ({e.GetType().Name})"); }
        finally { _one.Release(); }
    }

    async Task<bool> Set(WindowsMatch m, bool lockIt, DesktopPick pick, string? still, string? no)
    {
        // the still already has the chosen fit and colours in it, the file has not
        string? target = pick.Variant != "" ? still : m.Target(pick, still);
        if (no != null || windows == null) { m.Plan(target, null, no); return false; }
        if (m.IsDone(target)) return false;
        var now = await windows.ReadAsync(lockIt).ConfigureAwait(false);
        if (m.Plan(target, () => now) is not { } file) return false;
        var (ok, reason, note) = await windows.SetAsync(lockIt, file).ConfigureAwait(false);
        m.Done(file, ok, reason, note);
        return ok;
    }

    void Say(MatchState s, ref string said)
    {
        string t = s.Text + (s.Reason == "" ? "" : ": " + WallpaperPaths.Scrub(s.Reason));
        if (t == said || t == "") return;
        log(said = t);
    }
}
