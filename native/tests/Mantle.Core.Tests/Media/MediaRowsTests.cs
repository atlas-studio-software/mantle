using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Media;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Media;

// The now-playing chip's and card's parity rows one by one (docs/parity/bar.md; lane n-bar-1221): each test names its rows.
public class MediaRowsTests
{
    const string Song = "{\"aumid\":\"player\",\"app\":{\"name\":\"Player\",\"icon\":null},\"title\":\"Night Drive\",\"artist\":\"The Testers\",\"album\":\"Fixtures\"," +
        "\"status\":\"playing\",\"playing\":true,\"can\":{\"toggle\":true,\"next\":true,\"previous\":false}}";

    static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;
    static JsonObject With(string json, params (string Key, string Json)[] more)
    {
        var o = Obj(json);
        foreach (var (k, j) in more) o[k] = JsonNode.Parse(j);
        return o;
    }
    static JsonObject Payload(string pick, params string[] sessions) =>
        Obj("{\"ok\":true,\"sessions\":[" + string.Join(",", sessions) + "],\"pick\":" + pick + ",\"events\":true}");

    [Fact]
    public void BAR_910_the_chip_button_says_pause_or_play_with_the_app_or_why_it_is_dimmed()
    {
        Assert.Equal("Pause Player", MediaView.ToggleTip(Obj(Song)));
        Assert.Equal("Play Player", MediaView.ToggleTip(With(Song, ("playing", "false"))));
        var no = With(Song, ("can", "{\"next\":true}"));
        Assert.False(MediaView.Can(no, "toggle").Ok);
        Assert.Equal("Player does not accept play/pause right now", MediaView.ToggleTip(no));
        // an app with separate buttons still toggles: pause while it plays, play while it does not
        Assert.True(MediaView.Can(With(Song, ("can", "{\"pause\":true}")), "toggle").Ok);
        Assert.False(MediaView.Can(With(Song, ("can", "{\"pause\":true}"), ("playing", "false")), "toggle").Ok);
        Assert.Equal("Player did not say which buttons it accepts", MediaView.ToggleTip(With(Song, ("can", "null"))));
    }

    [Fact]
    public void BAR_912_936_941_a_press_is_sent_refused_with_a_reason_or_ignored_while_one_is_in_flight()
    {
        var s = Obj(Song);
        Assert.Equal((true, (string?)null), MediaView.Press(s, "toggle", ""));
        Assert.Equal((false, (string?)null), MediaView.Press(s, "next", "toggle"));
        Assert.Equal((false, (string?)"Player does not accept previous track right now"), MediaView.Press(s, "previous", ""));
        Assert.Equal((false, (string?)"nothing is playing"), MediaView.Press(null, "toggle", ""));
        Assert.Equal("play/pause did not happen: the app said no", MediaView.DidNotHappen("toggle", "the app said no"));
        Assert.Equal("next track did not happen: no reason was given", MediaView.DidNotHappen("next", " "));
    }

    [Fact]
    public void BAR_914_a_payload_that_failed_or_shows_nothing_has_no_session_for_the_chip()
    {
        Assert.Null(MediaView.Shown(null));
        Assert.Null(MediaView.Shown(Obj("{\"ok\":true,\"shown\":null}")));
        Assert.Null(MediaView.Shown(new JsonObject { ["ok"] = false, ["shown"] = Obj(Song) }));
        Assert.NotNull(MediaView.Shown(new JsonObject { ["ok"] = true, ["shown"] = Obj(Song) }));
    }

    [Fact]
    public void BAR_919_937_a_failed_refresh_says_why() =>
        Assert.Equal("could not refresh: the sidecar is down", MediaView.NotRefreshed("the sidecar is down"));

    [Fact]
    public void BAR_920_948_the_card_head_has_the_artist_and_album_or_the_reason_and_the_art_says_why_it_is_missing()
    {
        Assert.Equal(("The Testers · Fixtures", false), MediaView.ArtistLine(Obj(Song)));
        Assert.Equal(("The Testers", false), MediaView.ArtistLine(With(Song, ("album", "null"))));
        Assert.Equal(("no track details: Player did not publish any track details", true),
            MediaView.ArtistLine(With(Song, ("artist", "null"), ("detailsReason", "\"Player did not publish any track details\""))));
        Assert.Equal(("", false), MediaView.ArtistLine(With(Song, ("artist", "null"))));
        Assert.Equal(("no track details", false), MediaView.ArtistLine(With(Song, ("artist", "null"), ("title", "null"))));
        Assert.Equal("Playing", MediaView.Status(Obj(Song)));
        var artless = With(Song, ("artworkReason", "\"the app did not publish artwork\""));
        Assert.Equal("no artwork: the app did not publish artwork", MediaView.ArtTip(artless));
        Assert.EndsWith("\nno artwork: the app did not publish artwork\nClick for the media card", MediaView.ChipTip(artless), StringComparison.Ordinal);
        artless["artwork"] = "data:image/png;base64,AA==";
        Assert.DoesNotContain("no artwork", MediaView.ChipTip(artless), StringComparison.Ordinal);
        Assert.Null(MediaView.ArtTip(artless));
    }

    [Fact]
    public void BAR_921_942_the_position_runs_on_the_local_clock_at_the_rate_and_only_while_playing()
    {
        var s = With(Song, ("timeline", "{\"available\":true,\"positionMs\":65000,\"durationMs\":215000}"));
        Assert.Equal((65000d, 215000d), MediaView.Pos(s, 0));
        Assert.Equal((70000d, 215000d), MediaView.Pos(s, 5000));
        s["rate"] = 1.5;
        Assert.Equal((71000d, 215000d), MediaView.Pos(s, 4000));
        Assert.Equal((215000d, 215000d), MediaView.Pos(s, 999999));
        s["playing"] = false;
        Assert.Equal((65000d, 215000d), MediaView.Pos(s, 5000));
        Assert.Equal("1:05", MediaView.FmtMs(65000));
        Assert.Equal("0:00", MediaView.FmtMs(-5));
        Assert.Equal("1:01:05", MediaView.FmtMs(3665999));
        // no timeline: the app's reason, else the plain one
        Assert.Null(MediaView.Pos(Obj(Song), 0));
        Assert.Equal("no position: Player does not publish one", MediaView.NoPosition(Obj(Song)));
        Assert.Equal("Player does not publish a position", MediaView.NoPosition(With(Song, ("timeline", "{\"available\":false,\"reason\":\"Player does not publish a position\"}"))));
    }

    [Fact]
    public void BAR_925_926_the_foot_says_why_it_is_slow_and_the_note_says_why_the_card_is_cut_off()
    {
        Assert.Equal("", MediaView.Foot(Obj("{\"events\":true}")));
        Assert.Equal("Updates every 10 s instead of live: access was denied", MediaView.Foot(Obj("{\"events\":false,\"eventsReason\":\"access was denied\"}")));
        Assert.Equal("Updates every 10 s instead of live: the change events could not be hooked", MediaView.Foot(Obj("{\"events\":false}")));
        Assert.Equal("Part of this card may be cut off: the screen is too low", MediaView.CutOff("the screen is too low"));
    }

    [Fact]
    public void BAR_929_951_the_picked_row_is_lit_automatic_is_last_and_a_refused_pick_says_why()
    {
        const string b = "{\"aumid\":\"Browser\",\"app\":{\"name\":\"browser\"},\"title\":\"A lecture\",\"status\":\"paused\"}";
        var auto = MediaView.Sources(Payload("{\"by\":\"current\"}", Song, b), Obj(Song));
        Assert.True(auto.Shown && auto.AutoOn);
        Assert.Equal(new[] { "browser · A lecture", "Player · Night Drive" }, auto.Rows.Select(r => r.Text).ToArray());
        Assert.All(auto.Rows, r => Assert.False(r.On));
        Assert.Equal("Go back to the session Windows calls current", auto.AutoTip);
        var you = MediaView.Sources(Payload("{\"by\":\"you\"}", Song, b), Obj(b));
        Assert.False(you.AutoOn);
        Assert.Equal("Browser", you.Rows.Single(r => r.On).Aumid);
        Assert.Equal("Showing the source you picked", you.Why);
        var guard = Payload("{\"by\":\"current\"}", Song, b);
        guard["guard"] = Obj("{\"on\":true}");
        Assert.Equal("Go back to the session Windows calls current (under the protected media apps rule, anything but a protected app first)", MediaView.Sources(guard, Obj(Song)).AutoTip);
        Assert.False(MediaView.Sources(Payload("{\"by\":\"current\"}", Song), Obj(Song)).Shown);   // one app: no list
        Assert.Equal("could not switch to Player: it is gone", MediaView.NotSwitched("player", "Player", "it is gone"));
        Assert.Equal("could not go back to automatic: the host is busy", MediaView.NotSwitched(null, "Automatic", "the host is busy"));
    }

    [Fact]
    public void BAR_930_952_a_click_within_400_ms_of_the_rows_moving_is_not_taken()
    {
        var s = new SourceSettle();
        s.Place(100, 180, 1000);
        Assert.True(s.Takes(1000));      // its first place is not a move
        s.Place(100.2, 180.3, 1100);
        Assert.True(s.Takes(1100));      // the same pixels
        s.Place(140, 220, 2000);
        Assert.False(s.Takes(2399));
        Assert.True(s.Takes(2400));
        s.Rebuilt(3000);                 // an app came or went
        Assert.False(s.Takes(3001));
        Assert.Equal("That click on Player was not taken: the source list had just moved under the pointer. Click again if you meant it.", MediaView.NotTaken("Player"));
        // the order is by name, whatever order Windows lists the sessions in
        const string b = "{\"aumid\":\"Browser\",\"app\":{\"name\":\"browser\"},\"status\":\"paused\"}";
        string[] Order(params string[] x) => MediaView.Sources(Payload("{\"by\":\"current\"}", x), Obj(Song)).Rows.Select(r => r.Aumid).ToArray();
        Assert.Equal(Order(Song, b), Order(b, Song));
    }

    [Fact]
    public void BAR_931_a_picked_app_whose_session_vanished_keeps_its_row()
    {
        var p = Payload("{\"by\":\"waiting\",\"auto\":\"current\",\"reason\":\"Radio's session is missing\",\"waiting\":{\"aumid\":\"Radio\",\"name\":\"Radio\",\"graceMs\":60000}}", Song);
        var v = MediaView.Sources(p, Obj(Song));
        Assert.True(v.Shown);
        var gone = v.Rows.Single(r => r.Gone);
        Assert.True(gone.On);
        Assert.Equal("Radio · session gone, waiting for it", gone.Text);
        Assert.Equal("Radio's media session is missing right now. Your pick is kept for up to 60 s and applies again the moment it is back", gone.Tip);
        Assert.Equal("Radio's session is missing", v.Why);
    }

    // ------------------------------------------------------------------ the back end

    sealed class Kit : IDisposable
    {
        public readonly FakePlatform P = new();
        public readonly TestEvents E = new();
        public readonly ManualScheduler S = new();
        public readonly List<string> Lines = new();
        public readonly TestDir Dir = new("media-rows");
        public readonly MediaService Svc;
        public Kit(Func<JsonElement, string> answer, string? fixture = null)
        {
            P.Handle("media", a => PlatformReply.Success(JsonDocument.Parse(a.GetProperty("op").GetString() == "watch" ? "{\"ok\":true}" : answer(a)).RootElement.Clone()));
            Svc = new MediaService(new MediaOptions { Platform = P, Events = E, Host = S, Test = fixture != null, Log = Lines.Add, DataDir = Dir.Path, Fixture = fixture });
            P.Start();
            S.Advance();
        }
        public int Gets => P.Calls.Count(c => c.Verb == "media" && c.ArgsJson.Contains("\"get\""));
        public void Dispose() { Svc.Stop(); Dir.Dispose(); }
    }
    static string Snap(string? current, params string[] sessions) =>
        "{\"ok\":true,\"present\":true,\"rev\":1,\"events\":true,\"current\":" + (current ?? "null") + ",\"sessions\":[" + string.Join(",", sessions) + "]}";

    [Fact]
    public void BAR_1012_shown_carries_the_whole_session_plus_protectedApp_and_controls() => HostLoop.Run(async (_, _) => {
        const string full = "{\"aumid\":\"player\",\"app\":{\"name\":\"Player\"},\"title\":\"T\",\"subtitle\":\"S\",\"artist\":\"A\",\"album\":\"B\",\"albumArtist\":\"AA\",\"trackNumber\":3," +
            "\"kind\":\"music\",\"status\":\"playing\",\"playing\":true,\"can\":{\"play\":true,\"pause\":true,\"toggle\":true,\"next\":true,\"previous\":true,\"stop\":true,\"seek\":false}," +
            "\"shuffle\":true,\"repeat\":\"list\",\"rate\":1,\"timeline\":{\"available\":true,\"positionMs\":1,\"durationMs\":2},\"artwork\":null,\"artworkReason\":\"none\",\"detailsReason\":null}";
        using var k = new Kit(_ => Snap(full, full));
        var shown = (JsonObject)(await k.Svc.ReadAsync())["shown"]!;
        foreach (var (key, want) in Obj(full)) Assert.True(JsonNode.DeepEquals(want, shown[key]), key + " was lost or changed");
        Assert.False((bool)shown["protectedApp"]!);
        Assert.Equal("{\"ok\":true,\"reason\":null,\"how\":null}", shown["controls"]!.ToJsonString());
    });

    [Fact]
    public void BAR_1014_a_wanted_session_that_cannot_be_read_says_so_and_nothing_playing_keeps_its_reason() => HostLoop.Run(async (_, _) => {
        const string b = "{\"aumid\":\"Browser\",\"app\":{\"name\":\"Browser\"},\"status\":\"paused\",\"playing\":false}";
        string one = "{\"ok\":true,\"session\":null,\"sessionReason\":\"no media session from Browser is open\"}";
        using var k = new Kit(a => a.TryGetProperty("aumid", out _) ? one : Snap(Song, Song, b));
        await k.Svc.Select("Browser");
        Assert.Equal("no media session from Browser is open", (string?)k.Svc.Last!["reason"]);
        one = "{\"ok\":true,\"session\":null}";
        await k.Svc.Push("again");
        Assert.Equal("the session from Browser could not be read", (string?)k.Svc.Last!["reason"]);
        using var none = new Kit(_ => "{\"ok\":true,\"present\":false,\"sessions\":[],\"current\":null,\"reason\":\"nothing is playing: no app has a media session open\"}");
        var p = await none.Svc.ReadAsync();
        Assert.Equal("nothing is playing: no app has a media session open", (string?)p["reason"]);
        Assert.Null(p["shown"]);
    });

    [Fact]
    public void BAR_1019_triggers_during_a_read_make_exactly_one_more_and_listeners_get_every_push() => HostLoop.Run(async (_, _) => {
        using var k = new Kit(_ => Snap(Song, Song));
        int before = k.Gets, heard = 0;
        using var off = k.Svc.OnMedia(heardNow => {
            if (++heard > 1) return;
            // three triggers while the push is still running
            for (int i = 0; i < 3; i++) _ = k.Svc.Push("a trigger during the read");
        });
        await k.Svc.Push("first");
        Assert.Equal(before + 2, k.Gets);
        Assert.Equal(2, heard);
        // a listener that throws is logged and stops nothing
        using var bad = k.Svc.OnMedia(_ => throw new InvalidOperationException("boom"));
        await k.Svc.Push("second");
        Assert.Equal(3, heard);
        Assert.Contains("mantle: a media listener threw: InvalidOperationException 0x80131509", k.Lines);
    });

    [Fact]
    public void A_fixture_can_refuse_every_press_or_close_its_sessions_on_one() => HostLoop.Run(async (_, _) => {
        using var no = new Kit(_ => "{}", "{\"sessions\":[" + Song + "],\"refuse\":\"the app said no\"}");
        var r = await no.Svc.Control("next", "player", null);
        Assert.False((bool)r["ok"]!);
        Assert.Equal("the app said no", (string?)r["reason"]);
        using var end = new Kit(_ => "{}", "{\"sessions\":[" + Song + "],\"endOn\":\"next\"}");
        await end.Svc.Control("next", "player", null);
        Assert.Empty((JsonArray)(await end.Svc.ReadAsync())["sessions"]!);
    });
}
