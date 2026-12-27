using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>Writes the plain <see cref="Write"/> does not make: a change that asks for administrator permission only sometimes.</summary>
public static class WriteMore
{
    /// <summary>Sends a change. When the sidecar answers that it needs an administrator (<c>needsAdmin</c> with
    /// <c>elevate {action, args}</c>), that one action is asked for, with one question from Windows. A test run never asks.</summary>
    public static Write VerbOrAdmin(string verb, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null, int timeoutMs = 20000)
        => new(async (p, v) => Take(await SendAsync(p, verb, args(p, v), timeoutMs).ConfigureAwait(true), back));

    /// <summary>Opens a page of Windows Settings (<c>ms-settings:about</c>). When it does not open, the row says so.</summary>
    public static Write WindowsPage(Func<PageRun, string> uri) => new(async (p, _) =>
    {
        var r = await p.Road.CommandAsync("settings.openWindows", new JsonObject { ["uri"] = uri(p) }).ConfigureAwait(true);
        return r.Ok ? Take(r) : Answer.No(Words.WindowsDidNotOpen(r.Reason));
    });

    /// The same without the reading of its answer, for a page that has more to say about it.
    public static async Task<Reading> SendAsync(PageRun p, string verb, JsonObject args, int timeoutMs)
    {
        var r = await p.Road.ChangeAsync(verb, args, timeoutMs).ConfigureAwait(true);
        if (r.Ok || p.Road.Test || !r.Yes("needsAdmin") || r.Text("elevate.action") is not { Length: > 0 } action) return r;
        var body = r.At("elevate.args").Body;
        var send = body.ValueKind == JsonValueKind.Object ? JsonNode.Parse(body.GetRawText())!.AsObject() : new JsonObject();
        return await p.Road.ElevateAsync(action, send, p.Section).ConfigureAwait(true);
    }

    /// What an answer says, as <see cref="Write.Verb(string, Func{Val, JsonObject}, Func{Reading, Val}?, int)"/> reads it.
    public static Answer Take(Reading r, Func<Reading, Val>? back = null) => Steps.Take(r, back);
}
