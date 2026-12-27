// WindowsPictures.cs - Windows' own wallpaper and lock screen through the sidecar, the calls Electron makes (main.js, look-desktop's
// windows and lock). Only WindowsFollow uses it, and only in a live run that is the only shell.
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.App.Features.Wallpapers;

internal sealed class WindowsPictures(IPlatform platform, IHostScheduler host) : IWindowsPictures
{
    public async Task<WindowsPicture> ReadAsync(bool lockScreen)
    {
        var (r, why) = await Ask(lockScreen ? "perso.lock" : "perso.background", new JsonObject(), 8).ConfigureAwait(false);
        if (why != "") return new(false, null, "", why);
        if (lockScreen && r.TryGetProperty("canSet", out var can) && can.ValueKind == JsonValueKind.False) return new(false, null, "", Text(r, "pictureWhy"));
        return new(true, Text(r, "picture"), lockScreen ? "" : Text(r, "fit"));
    }

    public async Task<(bool, string, string)> SetAsync(bool lockScreen, string file)
    {
        if (lockScreen) {
            var (_, bad) = await Ask("perso.lockPicture", new JsonObject { ["path"] = file, ["dryRun"] = false }, 30).ConfigureAwait(false);
            return (bad == "", bad, "");
        }
        var (r, why) = await Ask("perso.set", new JsonObject { ["key"] = "picture", ["value"] = file, ["dryRun"] = false }, 15).ConfigureAwait(false);
        if (why != "") return (false, why, "");
        string fit = r.TryGetProperty("background", out var b) && b.ValueKind == JsonValueKind.Object ? Text(b, "fit") : "";
        if (fit is "" or "fill") return (true, "", "");
        (_, why) = await Ask("perso.set", new JsonObject { ["key"] = "fit", ["value"] = "fill", ["dryRun"] = false }, 15).ConfigureAwait(false);
        return (true, "", why == "" ? "" : $"its fit stays \"{fit}\": {why}");
    }

    static string Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// The answer, or why there is none. The platform is asked on the host thread.
    async Task<(JsonElement R, string Why)> Ask(string verb, JsonObject args, int seconds)
    {
        var done = new TaskCompletionSource<PlatformReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Post(async () => {
            try { done.TrySetResult(await platform.CallAsync(verb, args, TimeSpan.FromSeconds(seconds))); }
            catch (Exception e) { done.TrySetResult(PlatformReply.Fail(PlatformOutcome.Refused, PlatformWords.Why(e))); }
        });
        PlatformReply r;
        // a host that is shutting down never runs the post
        try { r = await done.Task.WaitAsync(TimeSpan.FromSeconds(seconds + 5)).ConfigureAwait(false); }
        catch (TimeoutException) { return (default, "Windows did not answer"); }
        if (!r.Ok) return (default, r.Error ?? "Windows did not say");
        if (r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.False) {
            string why = Text(r.Result, "reason");
            if (why == "") why = Text(r.Result, "error");
            return (default, why == "" ? "Windows did not say" : why);
        }
        return (r.Result, "");
    }
}
