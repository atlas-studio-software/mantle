using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The whole service over a pretend Spotify with a real little queue behind it.</summary>
sealed class SpotifyRig
{
    public const string Exe = @"C:\Test\Spotify\Spotify.exe";
    public sealed record Row(string Uri, string Uid);

    public FakeWire Wire { get; } = new();
    public FakeSpotify Proc { get; } = new();
    public List<string> Log { get; } = new();
    public List<JsonObject> Pushed { get; } = new();
    public ManualTime Time { get; }
    public SpotifyApp App { get; }
    public bool ReviveOn { get; set; } = true;
    public bool CloseOn { get; set; } = true;
    public bool? Media { get; set; }
    public Row? Current { get; set; }
    public List<Row> Queued { get; set; } = new();
    public List<Row> NextUp { get; set; } = new();
    /// A test's own answer for one operation; null as an answer means that the page never answers.
    public Dictionary<string, Func<JsonNode?, JsonNode?>> On { get; } = new(StringComparer.Ordinal);

    public SpotifyRig(ManualTime time, bool dryRun = false)
    {
        Time = time;
        Wire.Answer = (op, arg) => On.TryGetValue(op, out var f) ? f(arg) : Default(op, arg);
        App = new SpotifyApp(new SpotifyAppParts
        {
            Wire = Wire, Proc = Proc, Exe = Exe, DryRun = dryRun,
            Art = u => u.EndsWith("/bad", StringComparison.Ordinal)
                ? Task.FromException<(string, byte[])?>(new InvalidOperationException("no network"))
                : Task.FromResult<(string, byte[])?>(("image/png", new byte[] { 1, 2, 3 })),
            Log = Log.Add, Status = Pushed.Add,
            ReviveOn = () => ReviveOn, CloseOn = () => CloseOn, MediaPlaying = () => Media,
        }, new HostClock(time));
    }

    public static void Run(Func<SpotifyRig, Task> body, bool dryRun = false) => HostLoop.Run((_, time) => body(new SpotifyRig(time, dryRun)));

    /// A made-up song: one letter names it.
    public static string Track(char c) => "spotify:track:" + new string(c, 22);
    public static Row Song(char c, string? uid = null) => new(Track(c), uid ?? "id-" + c);
    public static JsonObject Refuse(string code, string reason = "refused") => new() { ["ok"] = false, ["code"] = code, ["reason"] = reason };

    static JsonObject? Out(Row? r) => r == null ? null : new JsonObject
    {
        ["uri"] = r.Uri, ["uid"] = r.Uid, ["name"] = "Song " + r.Uri[^1], ["artists"] = "Nobody", ["image"] = "https://i.scdn.co/image/" + r.Uri[^1],
    };
    static JsonArray Outs(IEnumerable<Row> rows) => new(rows.Select(r => (JsonNode?)Out(r)).ToArray());

    JsonNode? Default(string op, JsonNode? arg)
    {
        var ok = new JsonObject { ["ok"] = true };
        switch (op)
        {
            case "probe":
                ok["via"] = "queue";
                ok["version"] = "Spotify/1.2.3";
                ok["caps"] = new JsonObject { ["remove"] = true, ["move"] = true };
                return ok;
            case "queue":
                ok["caps"] = new JsonObject { ["remove"] = true, ["move"] = true };
                ok["current"] = Out(Current);
                ok["queued"] = Outs(Queued);
                ok["nextUp"] = Outs(NextUp);
                ok["totalQueued"] = Queued.Count;
                ok["totalNextUp"] = NextUp.Count;
                return ok;
            case "skipTo": SkipTo(arg.S("uid")!); return ok;
            case "next": SkipTo(Queued.Concat(NextUp).First().Uid); return ok;
            case "add": Queued.Add(new Row(arg!["uris"]![0]!.GetValue<string>(), "id-new")); return ok;
            case "remove": Queued.RemoveAll(r => r.Uid == arg.S("uid")); return ok;
            case "move":
            {
                string? id = arg!["item"].S("uid"), other = (arg!["before"] ?? arg!["after"]).S("uid");
                var before = arg!["before"] != null;
                var item = Queued.First(r => r.Uid == id);
                Queued.Remove(item);
                var at = Queued.FindIndex(r => r.Uid == other);
                Queued.Insert(before ? at : at + 1, item);
                return ok;
            }
            case "state": ok["player"] = new JsonObject { ["hasItem"] = true, ["paused"] = true, ["item"] = Track('A'), ["context"] = "" }; return ok;
            case "liked": ok["liked"] = new JsonArray(true); return ok;
            case "like": ok["liked"] = arg.Is("on"); return ok;
            default: return ok;
        }
    }

    void SkipTo(string uid)
    {
        while (Queued.Count + NextUp.Count > 0)
        {
            var from = Queued.Count > 0 ? Queued : NextUp;
            Current = from[0];
            from.RemoveAt(0);
            if (Current.Uid == uid) return;
        }
    }

    public Task<JsonObject> Finish(Task<JsonObject> task) => Time.Finish(task);
    public JsonNode? Window => App.View()["window"];
    public string? WindowState => Window.S("state");
    public int Count(string op) => Wire.Ops.Count(x => x.Op == op);
    public List<string> Launches => Proc.Did.Where(x => x.StartsWith("launch ", StringComparison.Ordinal)).ToList();

    /// Spotify started from the card, hidden and connected.
    public async Task<JsonObject> Started()
    {
        var r = await Finish(App.Start());
        if (WindowState != "hidden") throw new Xunit.Sdk.XunitException("the pretend Spotify did not start hidden: " + r.ToJsonString());
        return r;
    }

    public void Quits(string op = "quit") => On[op] = _ => { Proc.Pids.Clear(); return new JsonObject { ["ok"] = true }; };
    public void Plays(string game) => Proc.Playing.Add(new GameProc(9000, game));
}
