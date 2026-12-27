using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;

namespace Mantle.Core.Features.LookAway;

// lookaway.status, and the commands only a --test run has.
public sealed partial class LookAwayFeature
{
    /// Numbers, times and decisions. Never a picture, an app or a window.
    private JsonElement Status()
    {
        long now = _clock.NowMs;
        Pause p = PauseNow();
        LookStats cost = _cam?.Camera.Stats ?? default;
        var s = new JsonObject
        {
            ["on"] = _on, ["watching"] = _cam is { Watching: true }, ["ok"] = p.Kind is not (Pausing.Down or Pausing.Failed) && !_leaving.Any(Stuck), ["reason"] = _said,
            ["pauses"] = new JsonObject
            {
                ["locked"] = _lockSignal || _lockRead, ["asleep"] = _asleep, ["otherApp"] = _testOthers ?? _others, ["fullscreen"] = _testFull ?? _full,
                ["cover"] = !_cover.State.Available, ["failed"] = _failed,
            },
            ["reads"] = new JsonObject { ["fullscreen"] = _fullFails == 0 ? "ok" : $"failed {_fullFails} times", ["camera"] = _useError ?? "ok" },
            ["core"] = new JsonObject
            {
                ["paused"] = _core.Paused.Length > 0 ? _core.Paused : null, ["covered"] = _core.Covered, ["needsFreshLook"] = _core.NeedsFreshLook,
                ["awayMs"] = _core.AwaySince is { } since ? now - since : null, ["last"] = _core.Last is { } l ? $"{l.Verdict.ToString().ToLowerInvariant()}: {l.Why}" : null,
                ["learned"] = _core.Usual?.Pictures ?? 0, ["usual"] = _core.Usual is { } u ? new JsonObject { ["yaw"] = u.Yaw, ["pitch"] = u.Pitch, ["size"] = u.Size } : null, ["delayMs"] = _core.DelayMs, ["turn"] = _core.Turn,
            },
            ["camera"] = _cam is { } c ? new JsonObject { ["hz"] = c.Hz, ["width"] = c.Video.Width, ["height"] = c.Video.Height, ["fps"] = c.Video.Fps } : null,
            ["lettingGo"] = _leaving.Count, ["fails"] = _fails,
            ["cost"] = new JsonObject { ["frames"] = cost.Frames, ["looked"] = cost.Looked, ["rejected"] = cost.Rejected, ["meanMs"] = cost.MeanMs, ["p95Ms"] = cost.P95Ms },
            ["cover"] = new JsonObject { ["available"] = _cover.State.Available, ["covered"] = _cover.State.Covered, ["covers"] = _covers, ["reveals"] = _reveals },
        };
        return FeatureOptions.Parse(s.ToJsonString());
    }

    private void TestCommands()
    {
        Add("testInput", _ => _core.Input(_clock.NowMs));
        Add("testFullscreen", on => _testFull = on);
        Add("testOtherApp", on => _testOthers = on);
        Add("testLock", OnSession);

        void Add(string verb, Action<bool> set) => _ctx.Command(verb, a =>
        {
            set(a.Args.ValueKind == JsonValueKind.Object && a.Args.TryGetProperty("on", out JsonElement on) && on.ValueKind == JsonValueKind.True);
            Sync();
            return new(CommandResult.Success(Status()));
        });
    }
}
