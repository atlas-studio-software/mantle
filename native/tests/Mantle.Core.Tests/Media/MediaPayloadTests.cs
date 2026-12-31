using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Media;
using Xunit;

namespace Mantle.Core.Tests.Media;

/// <summary>What makes the bar draw a "media" payload again, and what does not.</summary>
public class MediaPayloadTests
{
    const string Cover = "data:image/jpeg;base64,AAAA+/BBBB==", Other = "data:image/jpeg;base64,CCCC+/DDDD==";

    static JsonObject Payload() => (JsonObject)JsonNode.Parse("""
        {"ok":true,"present":true,"reason":null,"rev":4,"why":"media changed (media)","guard":{"on":false,"apps":[]},"events":true,"eventsReason":null,
         "sessions":[{"aumid":"Player","app":{"name":"Player","icon":"data:image/png;base64,ICON"},"title":"Song 1","artist":"Artist 1","status":"playing","playing":true,"current":true}],
         "shown":{"aumid":"Player","app":{"name":"Player","icon":"data:image/png;base64,ICON"},"title":"Song 1","artist":"Artist 1","status":"playing","playing":true,"rate":1,
           "timeline":{"available":true,"durationMs":200000,"positionMs":1000,"positionAtMs":5,"positionNowMs":1500,"seekMinMs":0,"seekMaxMs":200000}},
         "pick":{"aumid":"Player","by":"waiting","reason":"away","waiting":{"aumid":"Other","name":"Other","goneMs":10,"graceMs":60000,"leftMs":59990,"reason":"away"}}}
        """)!;
    static JsonObject With(Action<JsonObject> change, string? cover = Cover)
    {
        var p = Payload();
        p["shown"]!["artwork"] = cover;
        change(p);
        return p;
    }
    static MediaPayload Read(MediaPayloadReader r, JsonObject p) => r.Read(MediaService.El(p));

    [Fact]
    public void What_is_new_at_every_read_is_not_a_change()
    {
        var r = new MediaPayloadReader();
        string key = Read(r, With(_ => { })).Key;
        var later = Read(r, With(p => {
            p["rev"] = 9; p["why"] = "the bar asked";
            var t = p["shown"]!["timeline"]!; t["positionMs"] = 3000; t["positionAtMs"] = 77; t["positionNowMs"] = 3500; t["seekMaxMs"] = 199000;
            var w = p["pick"]!["waiting"]!; w["goneMs"] = 4000; w["leftMs"] = 56000;
        }));
        Assert.Equal(key, later.Key);
        // the position still came with it, for the card's progress line
        Assert.Equal(3500, MediaView.Pos(later.Body!["shown"] as JsonObject, 0)!.Value.Pos);
    }

    public static IEnumerable<object[]> Changes()
    {
        object[] C(string what, Action<JsonObject> a) => new object[] { what, a };
        yield return C("title", p => p["shown"]!["title"] = "Song 2");
        yield return C("play/pause", p => { p["shown"]!["playing"] = false; p["shown"]!["status"] = "paused"; });
        yield return C("cover", p => p["shown"]!["artwork"] = Other);
        yield return C("no cover", p => { p["shown"]!["artwork"] = null; p["shown"]!["artworkReason"] = "none"; });
        yield return C("icon", p => p["shown"]!["app"]!["icon"] = "data:image/png;base64,ICO2");
        yield return C("a button", p => p["shown"]!["can"] = new JsonObject { ["next"] = false });
        yield return C("no position", p => p["shown"]!["timeline"] = new JsonObject { ["available"] = false, ["reason"] = "none" });
        yield return C("the list", p => ((JsonArray)p["sessions"]!).Add((JsonNode)new JsonObject { ["aumid"] = "Other" }));
        yield return C("the pick", p => p["pick"]!["by"] = "you");
        yield return C("the app closed", p => { p["shown"] = null; p["sessions"] = new JsonArray(); });
        yield return C("a failure", p => { p["ok"] = false; p["reason"] = "why"; });
        yield return C("no live events", p => p["events"] = false);
    }

    [Theory, MemberData(nameof(Changes), DisableDiscoveryEnumeration = true)]
    public void What_is_drawn_is_a_change(string what, Action<JsonObject> change)
    {
        var r = new MediaPayloadReader();
        string key = Read(r, With(_ => { })).Key;
        Assert.True(key != Read(r, With(change)).Key, what);
        Assert.Equal(key, Read(r, With(_ => { })).Key);   // and back is what it was
    }

    [Fact]
    public void The_same_picture_is_the_same_string_and_nothing_is_lost_from_the_payload()
    {
        var r = new MediaPayloadReader();
        var want = With(_ => { });
        var a = Read(r, want).Body!;
        var b = Read(r, With(p => p["rev"] = 5)).Body!;
        Assert.True(JsonNode.DeepEquals(want, a));
        string one = MediaService.Str(a["shown"]!["artwork"])!;
        Assert.Equal(Cover, one);
        Assert.Same(one, MediaService.Str(b["shown"]!["artwork"]));
        Assert.Same(MediaService.Str(a["shown"]!["app"]!["icon"]), MediaService.Str(b["sessions"]![0]!["app"]!["icon"]));
    }

    [Fact]
    public void A_payload_that_is_no_object_has_no_body()
    {
        Assert.Null(new MediaPayloadReader().Read(default).Body);
        Assert.Null(new MediaPayloadReader().Read(JsonDocument.Parse("null").RootElement).Body);
    }

    [Fact]
    public async Task An_older_songs_picture_that_is_ready_late_never_replaces_the_newer_one()
    {
        var slot = new PictureSlot();
        var drawn = new List<string?>();
        var ready = new Dictionary<string, TaskCompletionSource<string?>> { ["old"] = new(), ["new"] = new() };
        Task Put(string src) => slot.Put(src, s => ready[s!].Task, drawn.Add, Quiet);
        var first = Put("old"); var second = Put("new");
        ready["new"].SetResult("the new one"); await second;
        ready["old"].SetResult("the old one"); await first;
        Assert.Equal(new[] { "the new one" }, drawn);
        await Put("new");
        Assert.Single(drawn);   // asked for already
        slot.Forget(); await Put("new");
        Assert.Equal(2, drawn.Count);
    }

    static void Quiet(string line) => Assert.Fail(line);

    [Theory, InlineData(false), InlineData(true)]
    public async Task A_picture_that_cannot_be_read_is_said_and_drawn_as_none(bool atOnce)
    {
        var drawn = new List<string?>(); var said = new List<string>();
        Task<string?> Bad(string? s) => atOnce ? throw new FormatException("private words") : Task.FromException<string?>(new FormatException("private words"));
        await new PictureSlot().Put("x", Bad, drawn.Add, said.Add);
        Assert.Equal(new string?[] { null }, drawn);
        string line = Assert.Single(said);
        Assert.StartsWith("media: a picture could not be read (", line);
        Assert.DoesNotContain("private words", line);
    }

    [Fact]
    public async Task A_picture_that_cannot_be_drawn_is_said_and_drawn_as_none()
    {
        var drawn = new List<string?>(); var said = new List<string>();
        void Draw(string? p) { if (p != null) throw new InvalidOperationException("private words"); drawn.Add(p); }
        await new PictureSlot().Put("x", s => Task.FromResult(s), Draw, said.Add);
        Assert.Equal(new string?[] { null }, drawn);
        Assert.StartsWith("media: a picture could not be drawn (", Assert.Single(said));
        // and when even that fails, both are said and nothing is thrown
        said.Clear();
        await new PictureSlot().Put<string>("x", s => Task.FromResult(s), _ => throw new InvalidOperationException("private words"), said.Add);
        Assert.Equal(2, said.Count);
        Assert.DoesNotContain(said, l => l.Contains("private words"));
    }

    [Fact]
    public async Task A_late_failure_of_an_older_picture_draws_nothing()
    {
        var slot = new PictureSlot(); var drawn = new List<string?>(); var said = new List<string>();
        var old = new TaskCompletionSource<string?>();
        var first = slot.Put("old", _ => old.Task, drawn.Add, said.Add);
        await slot.Put("new", s => Task.FromResult(s), drawn.Add, said.Add);
        old.SetException(new FormatException()); await first;
        Assert.Equal(new[] { "new" }, drawn);
        Assert.Single(said);
    }

    [Fact]
    public async Task Two_apps_without_an_icon_are_two_letters()
    {
        var slot = new PictureSlot(); var box = new List<string>();
        Task App(string name) => slot.Put<string>(null, _ => { box.Add(name[..1]); return Task.FromResult<string?>(null); }, _ => { }, Quiet, name);
        await App("Player"); await App("Player"); await App("Other");
        Assert.Equal(new[] { "P", "O" }, box);
    }
}
