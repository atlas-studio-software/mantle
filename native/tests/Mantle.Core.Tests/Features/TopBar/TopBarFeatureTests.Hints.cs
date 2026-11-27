using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// Kept hints with no colour layer (look-sync CONTRACT "Top-row hints (v1)", "v2 Mantle (native, 2026-11-27)"): native
/// paints its bar on the islands look, so a kept hint is never sent to the sidecar's `underhint` (the sidecar would queue
/// it for a layer that never drains it); the log says "kept ... (not painted ...)", rate-limited per app. A layer that
/// runs turns forwarding back on.
/// </summary>
public sealed partial class TopBarFeatureTests
{
    static JsonObject Top(string kind) => kind switch
    {
        "wash" => new JsonObject { ["kind"] = "wash", ["rgb"] = new JsonArray(9, 10, 11), ["alpha"] = 0.3 },
        "flat" => new JsonObject { ["kind"] = "flat", ["rgb"] = new JsonArray(20, 30, 40) },
        _ => new JsonObject { ["kind"] = "cols", ["cols"] = new JsonArray(1, 2, 3, 4, 5, 6) },
    };
    static HintMeta M(long seq) => new(seq, 0, 0);
    static int Kept(Rig r, string app) => r.Lines.Count(l => l.Contains("hints: kept a ", StringComparison.Ordinal) && l.Contains(" hint from " + app + " (not painted: native has no colour layer)", StringComparison.Ordinal));

    [Fact]
    public void With_no_colour_layer_no_hint_reaches_the_sidecar_and_the_log_says_it_is_kept() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        for (int i = 0; i < 100; i++) f.ForwardHint("4242", "quartz", Top("wash"), M(i));
        f.ForwardHint("4242", "quartz", null, M(100));   // a forget: nothing to say, nothing to send
        await Tick(r, 200);
        Assert.Equal(0, Calls(r, "underhint"));
        Assert.True(r.Logged("hints: kept a wash hint from quartz (not painted: native has no colour layer)"), string.Join("\n", r.Lines));
        Assert.Equal(1, Kept(r, "quartz"));   // 100 hints, one line: never per message
    });

    [Fact]
    public void The_kept_line_is_said_per_app_on_a_change_of_kind_and_once_a_minute() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        f.ForwardHint("1", "helm", Top("cols"), M(1));
        f.ForwardHint("1", "helm", Top("cols"), M(2));
        f.ForwardHint("2", "quartz", Top("flat"), M(1));   // another app: its own line
        Assert.Equal(1, Kept(r, "helm"));
        Assert.Equal(1, Kept(r, "quartz"));
        await Tick(r, 1000);
        f.ForwardHint("1", "helm", Top("wash"), M(3));      // a new kind: said
        Assert.True(r.Logged("hints: kept a wash hint from helm"), string.Join("\n", r.Lines));
        f.ForwardHint("1", "helm", Top("cols"), M(4));      // flipped back within the 1 s floor: held
        Assert.Equal(2, Kept(r, "helm"));
        await Tick(r, 1000);
        f.ForwardHint("1", "helm", Top("cols"), M(5));      // the flip, after the floor
        Assert.Equal(3, Kept(r, "helm"));
        f.ForwardHint("1", "helm", Top("cols"), M(6));
        Assert.Equal(3, Kept(r, "helm"));
        r.Time.AdvanceMs(HintKeptLog.EveryMs);
        f.ForwardHint("1", "helm", Top("cols"), M(7));      // the same kind a minute later: said again
        Assert.Equal(4, Kept(r, "helm"));
        Assert.Equal(0, Calls(r, "underhint"));
    });

    [Fact]
    public void A_colour_layer_that_runs_turns_forwarding_back_on() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        using var got = new ManualResetEventSlim();
        r.Platform.Handle("underhint", _ => { got.Set(); return PlatformReply.Success(JsonDocumentRoot("{\"ok\":true}")); });
        f.HintLayerForTest = () => true;
        f.ForwardHint("4242", "quartz", Top("flat"), M(1));
        for (int i = 0; i < 400 && !got.IsSet; i++) { got.Wait(5); await Tick(r, 50); }   // the send runs on the pool; the loop keeps turning
        Assert.True(got.IsSet, "underhint was not sent while a layer runs");
        Assert.Equal(0, Kept(r, "quartz"));
        f.HintLayerForTest = () => throw new InvalidOperationException("the layer check broke");   // a broken check = no layer
        got.Reset();
        f.ForwardHint("4242", "quartz", Top("flat"), M(2));
        await Tick(r, 200);
        Assert.False(got.IsSet);
        Assert.Equal(1, Kept(r, "quartz"));
    });

    static System.Text.Json.JsonElement JsonDocumentRoot(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
}
