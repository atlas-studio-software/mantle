using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Spotify;
using Xunit;

namespace Mantle.Core.Tests.Spotify;

/// <summary>The pure half of the Spotify service (lib/features/spotify.test.js, spotify-app.test.js): what may be
/// sent, the words, whose Spotify it is, and the page script being Electron's own.</summary>
public sealed class SpotifyRulesTests
{
    const string Id = "0123456789abcdefghijAB";
    const string Exe = @"C:\Apps\Spotify\Spotify.exe";
    const string Hidden = "\"C:\\Apps\\Spotify\\Spotify.exe\" --remote-debugging-port=47292 --minimized --disable-gpu";

    [Fact]
    public void The_page_script_is_electrons_own_function_and_nothing_else()
    {
        var s = SpotifyPage.Source;
        Assert.StartsWith("async function PAGE(op, arg) {\n", s);
        Assert.EndsWith("\n}", s);
        Assert.DoesNotContain("require(", s);
        Assert.DoesNotContain("module.exports", s);
        Assert.DoesNotContain("\r", s);
        Assert.Equal(s, SpotifyPage.Slice("// a\n" + s + "\nfunction other() {\n}\n"));
        Assert.Equal(s, SpotifyPage.Slice(("// a\n" + s + "\nconst x = 1;\n").Replace("\n", "\r\n")));
        Assert.Throws<SaidException>(() => SpotifyPage.Slice("nothing here"));
    }

    [Fact]
    public void An_expression_carries_its_values_as_json_never_as_code()
    {
        const string typed = "\"),alert(1),(\"";
        var x = SpotifyPage.Expression("search", new JsonObject { ["q"] = typed });
        Assert.StartsWith("(async function PAGE(op, arg) {", x);
        var tail = x.Substring(SpotifyPage.Source.Length + 2);
        Assert.StartsWith("(\"search\",{", tail);
        Assert.EndsWith("})", tail);
        var arg = tail.Substring("(\"search\",".Length, tail.Length - "(\"search\",".Length - 1);
        Assert.Equal(typed, (string?)JsonNode.Parse(arg)!["q"]);
        Assert.EndsWith("(\"probe\",{})", SpotifyPage.Expression("probe", null));
    }

    [Fact]
    public void Only_a_song_or_an_episode_may_be_added()
    {
        Assert.True(SpotifyRules.CanAdd("spotify:track:" + Id));
        Assert.True(SpotifyRules.CanAdd("spotify:episode:" + Id));
        foreach (var bad in new[] { null, "", "spotify:album:" + Id, "spotify:track:" + Id + "x", "spotify:track:" + Id + "\n", "https://open.spotify.com/track/" + Id, "spotify:track:" + Id.Substring(1) })
            Assert.False(SpotifyRules.CanAdd(bad));
    }

    [Fact]
    public void Rows_uids_and_contexts_are_checked_by_shape()
    {
        Assert.True(SpotifyRules.IsRowUri("spotify:local:An+Artist:An+Album:A+Song%21:215"));
        Assert.False(SpotifyRules.IsRowUri("spotify:local:a b"));
        Assert.False(SpotifyRules.IsRowUri("spotify:delimiter"));
        Assert.True(SpotifyRules.IsUid("q0:a_b-1"));
        Assert.False(SpotifyRules.IsUid(new string('a', 81)));
        Assert.False(SpotifyRules.IsUid("a'b"));
        foreach (var k in new[] { "track", "episode", "album", "artist", "playlist", "show" }) Assert.True(SpotifyRules.IsContext($"spotify:{k}:{Id}"));
        Assert.False(SpotifyRules.IsContext("spotify:user:" + Id));
    }

    [Fact]
    public void The_log_never_says_what_was_played_or_where_a_file_is()
    {
        Assert.Equal("a song", SpotifyRules.KindWords("spotify:track:" + Id));
        Assert.Equal("Liked Songs", SpotifyRules.KindWords(SpotifyRules.LikedUri));
        Assert.Equal("an item", SpotifyRules.KindWords("spotify:zebra:1"));
        Assert.Equal("an item", SpotifyRules.KindWords(null));
        var s = SpotifyRules.Scrub(@"no spotify:local:Secret+Artist:x at C:\Users\someone\Music\a.mp3 or \\nas\share\b.mp3 end");
        Assert.Equal("no spotify:local:… at <path> or <path> end", s);
        Assert.Equal(240, SpotifyRules.Scrub(new string('x', 900)).Length);
        Assert.EndsWith("…", SpotifyRules.Scrub(new string('x', 900)));
    }

    [Fact]
    public void A_refused_operation_is_said_in_plain_words()
    {
        Assert.Equal("This version of Spotify can’t search from Mantle", SpotifyRules.PlainOf("nosearch", "search"));
        Assert.Equal("Spotify didn’t answer in time, so Mantle couldn’t search. Try again", SpotifyRules.PlainOf("hung", "search"));
        Assert.Equal("Spotify couldn’t search just now. Try again", SpotifyRules.PlainOf("noanswer", "search"));
        Assert.Equal("Spotify couldn’t search just now. Try again", SpotifyRules.PlainOf(null, "search"));
        Assert.Contains("within 1 s", SpotifyRules.Slow(0));
        Assert.Contains("(1.3.0)", SpotifyRules.Internals("1.3.0"));
        Assert.StartsWith("This version of Spotify works differently", SpotifyRules.Internals(""));
    }

    [Fact]
    public void Artwork_only_loads_from_spotifys_own_hosts()
    {
        const string hex = "ab67616d00001e02ff9ca10b55ce82ae553c8228";
        Assert.Equal("https://i.scdn.co/image/" + hex, SpotifyRules.ArtUrl("spotify:image:" + hex));
        Assert.Equal("https://i.scdn.co/image/" + hex, SpotifyRules.ArtUrl($"spotify:mosaic:{hex}:{hex}"));
        Assert.Equal("https://i.scdn.co/image/a", SpotifyRules.ArtUrl("https://i.scdn.co/image/a"));
        Assert.Equal("https://image-cdn.spotifycdn.com/a", SpotifyRules.ArtUrl("https://image-cdn.spotifycdn.com/a"));
        foreach (var bad in new[] { null, "", "http://i.scdn.co/a", "https://scdn.co.example.com/a", "https://evilscdn.co/a", "file:///c:/a.png", "data:image/png;base64,AA" })
            Assert.Null(SpotifyRules.ArtUrl(bad));
    }

    static SpotifyProc P(int pid, int ppid, string? cmd, string? exe = Exe, double? created = 1000) => new(pid, ppid, exe, cmd, created);

    [Fact]
    public void A_command_line_is_split_the_way_windows_quotes_it() =>
        Assert.Equal(new[] { Exe, "--a", "b c", "" }, SpotifyRules.CmdTokens($"\"{Exe}\"  --a \"b c\" \"\""));

    [Fact]
    public void Only_a_root_with_every_hidden_argument_is_mantles_own()
    {
        var mine = P(10, 1, Hidden);
        var list = new List<SpotifyProc> { mine, P(11, 10, "Spotify.exe --type=renderer --minimized --disable-gpu --remote-debugging-port=47292", created: 1100), P(20, 1, "Spotify.exe") };
        var pick = SpotifyRules.Pick(list, Exe.ToUpperInvariant());
        Assert.Equal(mine, pick.Match);
        Assert.Empty(pick.Several);
        var other = Assert.Single(pick.Seen);
        Assert.Equal(20, other.Pid);
        Assert.Equal("it was not started hidden by Mantle (no --remote-debugging-port=47292, --minimized, --disable-gpu)", other.Why);
        // Spotify's own autostart, a Mantle Restart, and near misses are not hidden starts
        foreach (var cmd in new[] { "Spotify.exe --autostart --minimized", "Spotify.exe --remote-debugging-port=47292", "Spotify.exe --remote-debugging-port=472921 --minimized --disable-gpu" })
            Assert.Null(SpotifyRules.Pick(new[] { P(1, 0, cmd) }, Exe).Match);
    }

    [Fact]
    public void Several_or_unreadable_spotifys_are_reported_not_guessed()
    {
        var two = SpotifyRules.Pick(new[] { P(10, 1, Hidden), P(12, 1, Hidden) }, Exe);
        Assert.Null(two.Match);
        Assert.Equal(new[] { 10, 12 }, two.Several.Select(p => p.Pid));
        var seen = SpotifyRules.Pick(new[] { P(1, 0, Hidden, exe: null), P(2, 0, Hidden, exe: @"D:\Spotify.exe"), P(3, 0, null) }, Exe).Seen;
        Assert.Equal(new[] { "Windows would not say which file it runs", "it runs a different Spotify.exe", "its command line could not be read" }, seen.Select(s => s.Why));
    }

    [Fact]
    public void A_tree_is_the_root_and_its_children_and_a_reused_parent_pid_does_not_count()
    {
        var list = new[] { P(10, 1, "a"), P(11, 10, "a --type=gpu", created: 1100), P(12, 11, "a --type=x", created: 1200), P(30, 40, "b", created: 500), P(40, 1, "c", created: 900) };
        Assert.Equal(new[] { 10, 30, 40 }, SpotifyRules.Roots(list).Select(p => p.Pid));      // 40 is younger than 30: not its parent
        Assert.Equal(new[] { 10, 11, 12 }, SpotifyRules.Tree(list, 10));
        Assert.Empty(SpotifyRules.Tree(null, 10));
    }

    [Fact]
    public void Times_and_pids_read_like_words()
    {
        Assert.Equal(0d + 1000, SpotifyRules.FileTimeMs("116444736010000000"));
        foreach (var bad in new[] { null, "", "0", "-5", "12x", "999999999999999999999" }) Assert.Null(SpotifyRules.FileTimeMs(bad));
        Assert.Equal("under a minute", SpotifyRules.Span(59_000));
        Assert.Equal("5 min", SpotifyRules.Span(5 * 60_000 + 10));
        Assert.Equal("2 h 5 min", SpotifyRules.Span(125 * 60_000));
        Assert.Equal("0.4 s", SpotifyRules.Secs(400));
        Assert.Equal("5 s", SpotifyRules.Secs(5000));
        Assert.Equal("pid 4242", SpotifyRules.PidWords(new[] { 4242 }));
        Assert.Equal("pids 1, 2", SpotifyRules.PidWords(new[] { 1, 2 }));
    }

    [Fact]
    public void What_the_page_answers_is_bounded_here_too()
    {
        var o = JsonNode.Parse("""{"name":"abcdef","n":7,"neg":-3,"s":"5","yes":true,"list":[1,2,3,4],"obj":{}}""");
        Assert.Equal("abc…", SpotifyRules.Str(o, "name", 4));
        Assert.Equal("", SpotifyRules.Str(o, "n", 4));
        Assert.Equal("", SpotifyRules.Str(null, "name", 4));
        Assert.Equal(7, SpotifyRules.Num(o, "n"));
        Assert.Equal(0, SpotifyRules.Num(o, "neg"));
        Assert.Equal(0, SpotifyRules.Num(o, "s"));
        Assert.True(SpotifyRules.Bool(o, "yes"));
        Assert.False(SpotifyRules.Bool(o, "n"));
        Assert.Equal(2, SpotifyRules.Items(o, "list", 2).Count());
        Assert.Empty(SpotifyRules.Items(o, "obj", 2));
    }
}
