using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Tests.Features;

namespace Mantle.Core.Tests.Spotify;

/// <summary>A pretend debugging port with one pretend Spotify page. Never a real port, never the real Spotify.</summary>
sealed class FakeWire : ISpotifyWire
{
    public const string GoodUrl = "https://xpui.app.spotify.com/index.html";
    public string? Fault { get; set; }
    public string Body { get; set; } = Page(GoodUrl, "ws://127.0.0.1:47292/devtools/page/AB12");
    /// "open" | "refuse" | "silent" (never lands by itself)
    public string Connecting { get; set; } = "open";
    /// op, argument -> the page's own answer (null: it never answers).
    public Func<string, JsonNode?, JsonNode?> Answer { get; set; } = (_, _) => new JsonObject { ["ok"] = true };
    public List<(string Op, JsonNode? Arg)> Ops { get; } = new();
    public List<Socket> Sockets { get; } = new();
    public int Lists { get; private set; }

    public static string Page(string url, string socket) =>
        new JsonArray(new JsonObject { ["type"] = "page", ["url"] = url, ["webSocketDebuggerUrl"] = socket }).ToJsonString();

    public Task<SpotifyListing> List(double timeoutMs)
    {
        Lists++;
        return Task.FromResult(Fault == null ? new SpotifyListing(Body) : new SpotifyListing(null, Fault, Fault));
    }

    public ISpotifySocket Connect(string url, Action opened, Action<string> message, Action closed)
    {
        var s = new Socket(this, url, opened, message, closed);
        Sockets.Add(s);
        if (Connecting == "open") opened();
        if (Connecting == "refuse") closed();
        return s;
    }

    public sealed class Socket : ISpotifySocket
    {
        readonly FakeWire _wire;
        readonly Action<string> _message;
        public Socket(FakeWire wire, string url, Action opened, Action<string> message, Action closed)
        {
            _wire = wire; Url = url; Opened = opened; _message = message; Closed = closed;
        }
        public string Url { get; }
        public Action Opened { get; }
        public Action Closed { get; }
        public bool IsClosed { get; private set; }
        public bool Dead { get; set; }
        public void Close() => IsClosed = true;
        public void Say(string text) => _message(text);

        public void Send(string text)
        {
            if (Dead) return;
            var m = JsonNode.Parse(text)!;
            var id = m["id"]!.GetValue<long>();
            var code = m["params"]!["expression"]!.GetValue<string>();
            if (code == "1") { Reply(id, JsonValue.Create(1)); return; }
            // SpotifyPage.Expression: (source)("op",{arg})
            var at = code.LastIndexOf(")(\"", StringComparison.Ordinal) + 2;
            var call = JsonNode.Parse("[" + code[at..^1] + "]")!.AsArray();
            var op = call[0]!.GetValue<string>();
            _wire.Ops.Add((op, call[1]?.DeepClone()));
            if (_wire.Answer(op, call[1]) is { } v) Reply(id, v);
        }

        void Reply(long id, JsonNode? value) =>
            _message(new JsonObject { ["id"] = id, ["result"] = new JsonObject { ["result"] = new JsonObject { ["value"] = value?.DeepClone() } } }.ToJsonString());
    }
}

/// <summary>A pretend Spotify.exe: what runs, whether its window shows, and everything Mantle asked for.</summary>
sealed class FakeSpotify : ISpotifyProc
{
    public bool Installed { get; set; } = true;
    public List<int> Pids { get; } = new();
    public List<SpotifyProc> Rows { get; } = new();
    public string? ListFails { get; set; }
    public string? RunningFails { get; set; }
    public bool Showing { get; set; }
    public string? VisibleFails { get; set; }
    public List<GameProc> Playing { get; } = new();
    public List<string> Did { get; } = new();
    public Action<int> OnClose { get; set; } = _ => { };
    public Action<int> OnKill { get; set; } = _ => { };
    public string? LaunchFails { get; set; }
    public Action OnLaunch { get; set; } = () => { };
    public const int NewPid = 500;

    /// Something nobody planned for: the service itself breaks.
    public string? ExistsBreaks { get; set; }
    public bool Exists(string exe) => ExistsBreaks == null ? Installed : throw new InvalidOperationException(ExistsBreaks);
    public Task<IReadOnlyList<int>> Running() => RunningFails != null
        ? Task.FromException<IReadOnlyList<int>>(new SpotifyException(RunningFails)) : Task.FromResult<IReadOnlyList<int>>(Pids.ToList());
    public Task<IReadOnlyList<SpotifyProc>> List() => ListFails != null
        ? Task.FromException<IReadOnlyList<SpotifyProc>>(new SpotifyException(ListFails)) : Task.FromResult<IReadOnlyList<SpotifyProc>>(Rows.ToList());
    /// The start time (a Windows file time) the helper gives for every pid.
    public string? Created { get; set; }
    public Task<SpotifyMem> Mem(int root, string? created) =>
        Task.FromResult(new SpotifyMem(Pids.Contains(root), Pids.Contains(root) ? null : $"the Spotify Mantle started (pid {root}) has exited", Created, Showing ? 1 : 0, 300));
    public Task<SpotifyTrimmed> TrimTree(int root, string? created, IReadOnlyList<int> skip)
    {
        Did.Add("trim " + root.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(new SpotifyTrimmed(1, 500, 100));
    }
    public Task<SpotifyAudio> Audio() => Task.FromResult(new SpotifyAudio(Array.Empty<int>()));
    public Task<bool> Visible() => VisibleFails != null ? Task.FromException<bool>(new SpotifyException(VisibleFails)) : Task.FromResult(Showing);
    public string? SnapshotFails { get; set; }
    public Task<SpotifySnapshot> Snapshot() => SnapshotFails != null
        ? Task.FromException<SpotifySnapshot>(new SpotifyException(SnapshotFails)) : Task.FromResult(new SpotifySnapshot(Pids.Count, 300, 200, 150, Showing ? 1 : 0));
    public Task<IReadOnlyList<GameProc>> Games() => Task.FromResult<IReadOnlyList<GameProc>>(Playing.ToList());
    public Task<(int Pid, string? Reason)> Launch(string exe, IReadOnlyList<string> args)
    {
        Did.Add("launch " + string.Join(' ', args));
        if (LaunchFails != null) return Task.FromResult((0, (string?)LaunchFails));
        Pids.Add(NewPid);
        OnLaunch();
        return Task.FromResult((NewPid, (string?)null));
    }
    public Task<string?> ClosePid(int pid) { Did.Add("close " + pid.ToString(CultureInfo.InvariantCulture)); OnClose(pid); return Task.FromResult<string?>(null); }
    public Task<string?> KillPid(int pid) { Did.Add("kill " + pid.ToString(CultureInfo.InvariantCulture)); OnKill(pid); return Task.FromResult<string?>(null); }
}

static class SpotifyWait
{
    /// Move the clock in small steps until the task is done, so a flow with many waits reads as one line.
    public static async Task<T> Finish<T>(this ManualTime time, Task<T> task, double upToMs = 400_000)
    {
        for (double t = 0; t < upToMs && !task.IsCompleted; t += 50)
        {
            await Task.Yield();
            time.AdvanceMs(50);
        }
        return await task;
    }

    public static string? S(this JsonNode? o, string key) => SpotifyRules.Text(o, key);
    public static bool Is(this JsonNode? o, string key) => SpotifyRules.Bool(o, key);
}
