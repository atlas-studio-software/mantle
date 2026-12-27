using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Osd;
using Mantle.Core.Tests.Features.Toasts;
using Xunit;

namespace Mantle.Core.Tests.Features.Osd;

/// The apps in the open volume pop-up, over a made-up bus: nothing here reads or changes a real sound session.
public sealed class OsdAppsTests
{
    sealed class Bench
    {
        public readonly FakeToastClock Clock = new(1000);
        public readonly List<(string Name, JsonObject Args)> Calls = new();
        public readonly Queue<TaskCompletionSource<JsonObject>> Held = new();
        public bool Hold;
        public JsonObject List = Apps(App("a", "Tunes", 40));
        public Func<JsonObject, JsonObject> Set = _ => J("{\"ok\":true}");
        public int Listed, HeldSaid;
        public readonly OsdApps A;
        public Bench() => A = new OsdApps(Call, Clock, () => Listed++, _ => { }, () => HeldSaid++);

        Task<JsonObject> Call(string name, JsonObject args)
        {
            Calls.Add((name, args));
            if (Hold) { var t = new TaskCompletionSource<JsonObject>(); Held.Enqueue(t); return t.Task; }
            return Task.FromResult(name == "qs.audio.sessions" ? (JsonObject)List.DeepClone() : Set(args));
        }
        public int Reads => Calls.Count(c => c.Name == "qs.audio.sessions");
        public JsonObject[] Sets => Calls.Where(c => c.Name == "qs.audio.session").Select(c => c.Args).ToArray();
        public OsdAppRow Row(string key = "a") => A.Rows.Single(r => r.Key == key);
    }

    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
    static JsonObject App(string key, string name, int level, bool active = true, bool muted = false, string more = "") =>
        J($"{{\"key\":\"{key}\",\"name\":\"{name}\",\"level\":{level},\"active\":{(active ? "true" : "false")},\"muted\":{(muted ? "true" : "false")}{more}}}");
    static JsonObject Apps(params JsonObject[] a) => new() { ["ok"] = true, ["device"] = J("{\"name\":\"Speakers\"}"), ["sessions"] = new JsonArray(a.Select(x => (JsonNode)x).ToArray()) };

    [Fact]
    public void Open_reads_at_once_and_every_1500_ms_and_closed_nothing_is_left_running()
    {
        var b = new Bench();
        b.A.Open();
        Assert.Equal(1, b.Reads);
        Assert.Equal("Speakers", b.A.Device);
        b.Clock.Advance(1499); Assert.Equal(1, b.Reads);
        b.Clock.Advance(1); Assert.Equal(2, b.Reads);
        b.Clock.Advance(3000); Assert.Equal(4, b.Reads);
        b.A.Close();
        Assert.Equal(0, b.Clock.Pending);
        Assert.Empty(b.A.Rows);
        b.Clock.Advance(10000); Assert.Equal(4, b.Reads);
    }

    [Fact]
    public void An_answer_that_comes_after_the_panel_closed_is_dropped()
    {
        var b = new Bench { Hold = true };
        b.A.Open();
        b.A.Close();
        b.Held.Dequeue().SetResult((JsonObject)b.List.DeepClone());
        Assert.Empty(b.A.Rows);
        Assert.Equal(0, b.Clock.Pending);
        b.A.Open();   // the answer to the first opening does not fill the second
        b.A.Close(); b.A.Open();
        b.Held.Dequeue().SetResult((JsonObject)b.List.DeepClone());
        Assert.Empty(b.A.Rows);
        b.Held.Dequeue().SetResult((JsonObject)b.List.DeepClone());
        Assert.Single(b.A.Rows);
    }

    [Fact]
    public void A_row_that_stays_is_the_same_row_and_the_list_is_only_redrawn_when_the_apps_change()
    {
        var b = new Bench();
        b.A.Open();
        var row = b.Row();
        Assert.Equal(1, b.Listed);
        b.List = Apps(App("a", "Tunes", 55));
        b.Clock.Advance(1500);
        Assert.Equal(1, b.Listed);
        Assert.Equal(55, row.Level);
        b.List = Apps(App("b", "Chat", 10), App("a", "Tunes", 55));
        b.Clock.Advance(1500);
        Assert.Equal(2, b.Listed);
        Assert.Equal(new[] { "a", "b" }, b.A.Rows.Select(r => r.Key));   // first seen stays first
        Assert.Same(row, b.Row());
    }

    [Fact]
    public void An_app_that_stopped_stays_dimmed_for_4_s_and_longer_while_its_row_is_used()
    {
        var b = new Bench();
        b.A.Open();
        b.List = Apps(App("a", "Tunes", 40, active: false));
        b.Clock.Advance(1500);
        Assert.False(b.Row().Active);
        b.Row().Hover = true;
        b.Clock.Advance(6000);
        Assert.Single(b.A.Rows);
        b.Row().Hover = false;
        b.Clock.Advance(1500);
        Assert.Empty(b.A.Rows);
        Assert.Equal(("No apps are playing sound", "An app appears here while it plays sound on Speakers", false), b.A.Block);
    }

    [Fact]
    public void A_list_that_cannot_be_read_says_why_and_try_again_asks_at_once()
    {
        var b = new Bench { List = J("{\"ok\":false,\"reason\":\"the helper is not running\"}") };
        b.A.Open();
        Assert.Equal(("The apps can’t be read", "the helper is not running", true), b.A.Block);
        b.List = Apps(App("a", "Tunes", 40));
        _ = b.A.RetryAsync();
        Assert.Equal(2, b.Reads);
        Assert.Null(b.A.Block);
        Assert.Single(b.A.Rows);
        Assert.Equal(1, b.Clock.Pending);   // one poll, not two
    }

    [Fact]
    public void A_drag_sends_the_first_and_the_newest_level_and_no_reading_moves_it()
    {
        var b = new Bench();
        b.A.Open();
        var row = b.Row();
        b.Hold = true;
        b.A.Drag(row, true);
        foreach (int v in new[] { 41, 45, 50, 58 }) b.A.Level(row, v);
        Assert.Single(b.Sets);
        Assert.True(b.A.Holding);
        Assert.Equal(58, row.Level);
        b.Held.Dequeue().SetResult(J("{\"ok\":true,\"session\":{\"key\":\"a\",\"level\":41}}"));
        Assert.Equal(58, row.Level);                       // the pointer's, not the read-back of an older step
        b.Clock.Advance(16);
        Assert.Equal(new[] { 41, 58 }, b.Sets.Select(s => (int)s["level"]!));
        b.A.Drag(row, false);
        Assert.True(b.A.Holding);                          // the last one is still on its way
        b.Held.Dequeue().SetResult(J("{\"ok\":true,\"session\":{\"key\":\"a\",\"level\":57}}"));
        Assert.False(b.A.Holding);
        Assert.Equal(57, row.Level);                       // what the app holds now
        Assert.All(b.Sets, s => Assert.Equal("a", (string)s["key"]!));
    }

    [Fact]
    public void Mute_shows_at_once_and_the_read_back_decides()
    {
        var b = new Bench();
        b.A.Open();
        var row = b.Row();
        b.Hold = true;
        var t = b.A.Mute(row);
        Assert.True(row.Muted); Assert.True(row.MutePending);
        Assert.Equal("Unmute Tunes", row.MuteTip);
        _ = b.A.Mute(row);                                  // a second click while it waits asks nothing
        Assert.Single(b.Sets);
        Assert.True((bool)b.Sets[0]["muted"]!);
        b.Held.Dequeue().SetResult(J("{\"ok\":true,\"session\":{\"key\":\"a\",\"muted\":false}}"));
        Assert.True(t.IsCompleted);
        Assert.False(row.Muted); Assert.False(row.MutePending); Assert.Null(row.Error);
    }

    [Theory]
    [InlineData(false, "Mute did not take: the app closed")]
    [InlineData(true, "Unmute did not take: the app closed")]
    public void A_refused_mute_goes_back_and_says_why_until_one_works(bool muted, string words)
    {
        var b = new Bench { List = Apps(App("a", "Tunes", 40, muted: muted)), Set = _ => J("{\"ok\":false,\"reason\":\"the app closed\"}") };
        b.A.Open();
        _ = b.A.Mute(b.Row());
        Assert.Equal(words, b.Row().Error);
        Assert.Equal(muted, b.Row().Muted);
        b.Set = a => J("{\"ok\":true,\"session\":{\"muted\":" + (muted ? "false" : "true") + "}}");
        _ = b.A.Mute(b.Row());
        Assert.Null(b.Row().Error);
        Assert.Equal(!muted, b.Row().Muted);
    }

    [Fact]
    public void A_refused_level_says_so_and_shows_what_the_app_holds()
    {
        var b = new Bench { Set = _ => J("{\"ok\":false,\"reason\":\"the app closed\",\"session\":{\"level\":40}}") };
        b.A.Open();
        b.A.Level(b.Row(), 70);
        Assert.Equal("The level did not take: the app closed", b.Row().Error);
        Assert.Equal(40, b.Row().Level);
    }

    [Fact]
    public void A_test_run_moves_the_row_and_says_nothing_was_sent()
    {
        var b = new Bench { Set = _ => J("{\"ok\":true,\"dryRun\":true,\"reason\":\"nothing was sent to Windows\"}") };
        b.A.Open();
        _ = b.A.Mute(b.Row());
        Assert.True(b.Row().Muted);
        Assert.Equal("A test run: nothing was sent to Windows", b.Row().Error);
        b.A.Level(b.Row(), 70);
        Assert.Equal(70, b.Row().Level);
    }

    [Fact]
    public void Names_tips_letters_and_the_kept_icon()
    {
        var b = new Bench { List = Apps(
            App("a", "(tunes)", 40, more: ",\"icon\":\"data:x\",\"path\":\"C:\\\\Apps\\\\tunes.exe\",\"sessions\":3"),
            App("s", "ignored", 20, more: ",\"system\":true"),
            App("n", "", 20, more: ",\"iconReason\":\"the program could not be opened\"")) };
        b.A.Open();
        Assert.Equal("T", b.Row().Letter);
        Assert.Equal("(tunes)\nC:\\Apps\\tunes.exe\n3 audio sessions, one slider", b.Row().Tip);
        Assert.Equal(("System sounds", "Windows system sounds", "S"), (b.Row("s").Name, b.Row("s").NoIcon, b.Row("s").Letter));
        Assert.Equal(("An app", "the program could not be opened"), (b.Row("n").Name, b.Row("n").NoIcon));
        b.List = Apps(App("a", "(tunes)", 40));   // a later answer without the picture
        b.Clock.Advance(1500);
        Assert.Equal("data:x", b.Row().Icon);
    }
}
