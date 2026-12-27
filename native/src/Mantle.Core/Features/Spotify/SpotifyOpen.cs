using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Pinned;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the Spotify feature said about an item on its way to Windows.</summary>
/// <param name="Handled">true: Spotify was started (or a start is on its way), so the caller opens nothing</param>
/// <param name="Say">the words for the log; null = the item is not Spotify, or nothing answered</param>
/// <param name="Note">why it opens the normal way though Mantle should have started it, for the row that was picked</param>
public readonly record struct SpotifyAnswer(bool Handled, string? Say = null, string? Note = null);

/// <summary>
/// The question a pin or a launcher row asks before Windows opens it (main.js launchItem): is this Spotify, and did
/// Mantle start it with Up next? The answer comes from the Spotify feature's own command, so a click works the same
/// with the feature off, resting or gone: the item opens the ordinary way. Never throws.
/// </summary>
public static class SpotifyOpen
{
    public const string Command = "spotify.open";

    /// <param name="log">Gets one line whenever the item is Spotify, with the name it was given.</param>
    /// <returns>True: Spotify was started (or a start is on its way), so the caller opens nothing.</returns>
    public static async ValueTask<bool> TryAsync(ICommandBus? bus, SpotifyItem item, string name, string source, Action<string> log)
        => (await AskAsync(bus, item, name, source, log).ConfigureAwait(true)).Handled;

    /// <summary><see cref="TryAsync"/> with the words of the answer, for the launcher, whose row shows them.</summary>
    /// <param name="dryRun">Say what would start and start nothing (a test run never starts anything).</param>
    public static async ValueTask<SpotifyAnswer> AskAsync(ICommandBus? bus, SpotifyItem item, string name, string source, Action<string> log,
        bool dryRun = false, string caller = "bar")
    {
        if (bus == null) return default;
        var args = new JsonObject { ["source"] = source };
        if (dryRun) args["dryRun"] = true;
        void Put(string key, string? v) { if (!string.IsNullOrEmpty(v)) args[key] = v; }
        Put("exe", item.Exe); Put("target", item.Target); Put("args", item.Args);
        Put("lnk", item.LnkPath); Put("path", item.Path); Put("aumid", item.Aumid);
        CommandResult r;
        try { r = await bus.CallAsync(Command, args, caller).ConfigureAwait(true); }
        catch (Exception e) { log($"mantle: launch {name}: the Spotify check failed ({e.GetType().Name}), so it opens the normal way"); return default; }
        if (!r.Ok || r.Result.ValueKind != JsonValueKind.Object) return default;   // no such feature here, or it rests
        bool handled = r.Result.TryGetProperty("handled", out var h) && h.ValueKind == JsonValueKind.True;
        string? Words(string key) => r.Result.TryGetProperty(key, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        string? say = Words("say");
        if (say != null) log($"mantle: launch {name}: {say}");
        return new(handled, say, Words("note"));
    }

    public static SpotifyItem Of(Pin? pin, string? aumid) => pin == null ? new SpotifyItem(Aumid: aumid)
        : new SpotifyItem(pin.Exe, pin.Target, pin.Args, pin.LnkPath, Aumid: aumid);

    /// What the command answers: whether it is dealt with, and the words for the log.
    internal static JsonObject Answer(SpotifyLaunched l)
    {
        var o = new JsonObject { ["ok"] = true, ["handled"] = l.Handled };
        string? say = !l.Handled ? l.Why == null ? null : l.Detail == null ? l.Why : $"{l.Why} ({l.Detail})"
            : l.Action == "launched" ? $"started Spotify.exe {string.Join(' ', SpotifyLauncher.Arguments)}, pid {l.Pid}; {l.Hide}"
            : l.Why ?? l.Hide;
        if (say != null) o["say"] = say;
        if (l is { Handled: false, Spotify: true, Quiet: false, Why: { } why }) o["note"] = why;
        return o;
    }
}
