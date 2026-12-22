using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.Features.Clips;

// lane rec-1221: names, groups, words, routes, plans and places (Electron: clips.test.js, clips-follow.test.js).
public class ClipsCoreTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    static long At(int y, int mo, int d, int h = 0, int mi = 0, int s = 0) => new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.Zero).ToUnixTimeMilliseconds();
    static readonly long Now = At(2026, 6, 15, 12);

    [Fact]
    public void Game_bars_clip_and_screenshot_names_give_a_title_and_a_time()
    {
        Assert.Equal(("Sample Game", (long?)At(2026, 1, 31, 16, 52, 26)), ClipsCore.ParseName("Sample Game 2026-01-31 16-52-26.mp4", Utc));
        Assert.Equal(("Sample App", (long?)At(2026, 5, 20, 16, 5, 8)), ClipsCore.ParseName("Sample   App 5_20_2026 4_05_08 PM.png", Utc));
        Assert.Equal((long?)At(2026, 5, 20, 0, 5, 8), ClipsCore.ParseName("A 5_20_2026 12_05_08 AM.png", Utc).At);
        Assert.Equal((long?)At(2026, 5, 20, 12, 5, 8), ClipsCore.ParseName("A 5_20_2026 12_05_08 PM.png", Utc).At);
        Assert.Equal(("holiday", (long?)null), ClipsCore.ParseName("holiday.mp4", Utc));
        Assert.Equal("Untitled", ClipsCore.ParseName(" 2026-01-31 16-52-26.mp4", Utc).Title);
        Assert.Null(ClipsCore.ParseName("A 0000-01-31 16-52-26.mp4", Utc).At);   // no such year: no time, and no throw
    }

    [Fact]
    public void Only_videos_and_pictures_are_listed()
    {
        Assert.Equal("video", ClipsCore.KindOf("a.MP4"));
        Assert.Equal("image", ClipsCore.KindOf("a.b.JPEG"));
        foreach (string x in new[] { ".mp4", ".webm", ".mkv", ".mov" }) Assert.Equal("video", ClipsCore.KindOf("a" + x));
        foreach (string x in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" }) Assert.Equal("image", ClipsCore.KindOf("a" + x));
        Assert.Null(ClipsCore.KindOf("desktop.ini"));
        Assert.Null(ClipsCore.KindOf("mp4"));
        Assert.Null(ClipsCore.KindOf(null));
    }

    static ClipsFile[] Folder() => new[] {
        new ClipsFile("desktop.ini", 10, At(2026, 6, 15), At(2026, 6, 15)),
        new ClipsFile("One 2026-05-20 10-00-00.mp4", 77186332, At(2026, 6, 14), At(2026, 6, 14)),
        new ClipsFile("Two 2026-06-14 10-00-00.mp4", 5, At(2026, 6, 14), At(2026, 6, 14)),
        new ClipsFile("Three 6_15_2026 9_00_00 AM.png", 400000, At(2026, 6, 15), At(2026, 6, 15)),
        new ClipsFile("four.mp4", 5, At(2026, 6, 15, 11), At(2026, 6, 15, 10)),
    };

    [Fact]
    public void The_gallery_is_newest_first_in_day_groups_with_whole_counts()
    {
        var meta = new Dictionary<string, ClipsMeta> { ["four.mp4"] = new(8000, 1280, 720) };
        ClipsGallery g = ClipsCore.Gallery(Folder(), meta, Now, null, "FOUR.mp4", Utc);
        Assert.Equal(new[] { "four", "Three", "Two", "One" }, g.Items.Select(i => i.Title));
        Assert.Equal("Today|Yesterday|May 20", string.Join("|", g.Groups.Select(x => x.Label)));
        Assert.Equal((4, 3, 1), (g.All, g.Video, g.Image));
        Assert.Equal("74 MB", g.Items[3].SizeWords);
        Assert.Equal("391 KB", g.Items[1].SizeWords);
        Assert.Equal(At(2026, 6, 15, 10), g.Items[0].At);          // no time in the name: the earlier of birth and write
        Assert.True(g.Items[0].Growing);
        Assert.Equal((8000L, 1280), (g.Items[0].DurationMs!.Value, g.Items[0].Width!.Value));
        ClipsGallery pics = ClipsCore.Gallery(Folder(), null, Now, "image", null, Utc);
        Assert.Single(pics.Items);
        Assert.Equal((4, 3, 1), (pics.All, pics.Video, pics.Image));
        Assert.Empty(ClipsCore.Gallery(Array.Empty<ClipsFile>(), null, Now, null, null, Utc).Groups);
        ClipsFile Same(string n) => new(n, 5, At(2026, 6, 15), At(2026, 6, 15));
        Assert.Equal(new[] { "a", "b" }, ClipsCore.Gallery(new[] { Same("b.mp4"), Same("a.mp4") }, null, Now, null, null, Utc).Items.Select(i => i.Title));   // one time: by name
    }

    [Fact]
    public void Another_years_day_says_its_year() => Assert.Equal("Dec 31, 2025", ClipsCore.DayLabel(At(2025, 12, 31, 5), Now, Utc));

    [Theory]
    [InlineData(12L, "12 B")]
    [InlineData(1048576L * 5, "5.0 MB")]
    [InlineData(1073741824L * 3 / 2, "1.50 GB")]
    [InlineData(-1L, "")]
    public void Sizes_read_in_words(long n, string want) => Assert.Equal(want, ClipsCore.SizeWords(n));

    [Theory]
    [InlineData(7400, "0:07")]
    [InlineData(3723000, "1:02:03")]
    [InlineData(-5, "0:00")]
    [InlineData(double.NaN, "0:00")]
    public void Times_read_as_a_clock(double ms, string want) => Assert.Equal(want, ClipsCore.Clock(ms));

    [Fact]
    public void A_thumbnails_key_changes_with_the_file_and_never_holds_its_name()
    {
        string a = ClipsCore.ThumbKey("Sample.mp4", 10, 1000);
        Assert.Equal(a, ClipsCore.ThumbKey("SAMPLE.MP4", 10, 1000));
        Assert.NotEqual(a, ClipsCore.ThumbKey("Sample.mp4", 10, 1001));
        Assert.NotEqual(a, ClipsCore.ThumbKey("Sample.mp4", 11, 1000));
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]+\\.png$", a);
    }

    [Fact]
    public void A_trims_name_holds_its_range_takes_a_free_number_and_never_stacks()
    {
        var there = new HashSet<string>();
        Assert.Equal("Clip (0m05s-1m20s).mp4", ClipsCore.TrimName("Clip.mp4", 5000, 80900, there.Contains));
        there.Add("Clip (0m05s-1m20s).mp4");
        Assert.Equal("Clip (0m05s-1m20s) 2.mp4", ClipsCore.TrimName("Clip.mp4", 5000, 80900, there.Contains));
        Assert.Equal("Clip (0m01s-0m02s).mp4", ClipsCore.TrimName("Clip (0m05s-1m20s) 2.mp4", 1000, 2000, there.Contains));
        Assert.Equal("Clip (0m01s-0m02s) 77.mp4", ClipsCore.TrimName("Clip.mp4", 1000, 2000, _ => true, 77));
        // a Mantle that died mid-trim left its half-written file: the same trim still has a name to go to
        there.Clear();
        there.Add("Clip (0m05s-1m20s).mp4.part");
        Assert.Equal("Clip (0m05s-1m20s) 2.mp4", ClipsCore.TrimName("Clip.mp4", 5000, 80900, there.Contains));
    }

    [Fact]
    public void Win_G_goes_to_the_panel_unless_it_cannot_show()
    {
        Assert.Equal("panel", ClipsCore.Route(true, true, 5, null).To);
        ClipsRoute game = ClipsCore.Route(true, true, 5, "cs2");
        Assert.Equal("panel", game.To);
        Assert.Contains("over it", game.Why);
        Assert.Equal(new ClipsRoute("gamebar", ClipsCore.ExclusiveWhy), ClipsCore.Route(true, true, 3, "cs2"));
        Assert.Contains("setting is off", ClipsCore.Route(true, false, 5, null).Why);
        Assert.Contains("off or not healthy", ClipsCore.Route(false, true, 5, null).Why);
    }

    static ClipsTarget Win(string? exe, string? title = "Notes", bool desktop = false, bool mantle = false, string? game = null, int quns = 5) =>
        new("0x1234", exe, title, desktop, mantle, game, quns);

    [Fact]
    public void Keys_are_allowed_only_for_an_ordinary_window()
    {
        ClipsPlan p = ClipsCore.RecordPlan(Win("notepad.exe"), false, 5, false);
        Assert.Equal((true, "keys"), (p.Can, p.How));
        Assert.Equal("stops Windows' recording", ClipsCore.RecordPlan(Win("notepad.exe"), false, 5, true).Why);
        Assert.Equal("no app is in front to record", ClipsCore.RecordPlan(null, false, 5, false).Why);
        Assert.Equal("none", ClipsCore.RecordPlan(Win("a.exe") with { Hwnd = "0" }, false, 5, false).How);
        Assert.Equal("Windows cannot record the desktop or File Explorer", ClipsCore.RecordPlan(Win("explorer.exe", desktop: true), false, 5, false).Why);
        Assert.Equal("Mantle's own window is in front: click the app to record first", ClipsCore.RecordPlan(Win("mantle.exe", mantle: true), false, 5, false).Why);
    }

    [Fact]
    public void No_game_ever_gets_a_key_by_any_sign()
    {
        void Hint(ClipsPlan p) { Assert.False(p.Can); Assert.Equal("hint", p.How); Assert.Equal(ClipsCore.GameWhy, p.Why); Assert.NotNull(p.Game); }
        foreach (string exe in new[] { "VALORANT-Win64-Shipping.exe", "cs2.exe", @"C:\Games\GTA5.exe", "RiotClientServices.exe", "Minecraft.Windows.exe", "RobloxPlayerBeta.exe", "League of Legends.exe",
            "VALORANT.exe", "FortniteClient-Win64-Shipping.exe", "csgo.exe", "r5apex.exe", "RocketLeague.exe", "Overwatch.exe", "EscapeFromTarkov.exe", "Cyberpunk2077.exe",
            "MinecraftLauncher.exe", "valorant-other.exe", "LeagueClientUx.exe", "RobloxStudioBeta.exe" })
            Hint(ClipsCore.RecordPlan(Win(exe), false, 5, false));
        foreach (string exe in GameModePlan.KnownGames.Concat(GameModePlan.RunExes)) Hint(ClipsCore.RecordPlan(Win(exe), false, 5, false));
        Hint(ClipsCore.RecordPlan(Win("javaw.exe", "Minecraft 1.21"), false, 5, false));
        Hint(ClipsCore.RecordPlan(Win("java.exe", "Minecraft 1.21"), false, 5, false));
        Assert.True(ClipsCore.RecordPlan(Win("javaw.exe", "Editor"), false, 5, false).Can);
        Hint(ClipsCore.RecordPlan(Win("unknown.exe", game: "unknown.exe"), false, 5, false));   // the sidecar's word
        Hint(ClipsCore.RecordPlan(Win("notepad.exe"), true, 5, false));                         // resting
        Hint(ClipsCore.RecordPlan(Win("notepad.exe"), false, 3, false));                        // exclusive full screen
        Hint(ClipsCore.RecordPlan(Win("notepad.exe", quns: 3), false, 5, false));
        Hint(ClipsCore.RecordPlan(Win("cs2.exe"), false, 5, true));                             // stopping is a key too
    }

    [Theory]
    [InlineData("opera.exe", "Page - Opera", "Opera")]
    [InlineData("notes.exe", "file.txt - Notepad", "Notepad")]
    [InlineData("sample.exe", "One window", "Sample")]
    [InlineData(null, null, "this app")]
    [InlineData("msedge.exe", null, "Edge")]
    [InlineData("chrome.exe", null, "Chrome")]
    [InlineData("firefox.exe", null, "Firefox")]
    [InlineData("quartz.exe", null, "Quartz")]
    [InlineData("helm.exe", null, "Helm")]
    [InlineData("Code.exe", null, "VS Code")]
    [InlineData("Discord.exe", null, "Discord")]
    [InlineData("javaw.exe", null, "Minecraft")]
    public void The_app_has_a_short_name(string? exe, string? title, string want) => Assert.Equal(want, ClipsCore.AppLabel(Win(exe, title)));

    [Fact]
    public void The_panel_stands_on_the_bar_and_drops_to_the_hidden_pill()
    {
        var work = new ClipsRect(0, 0, 1536, 864);
        var pill = new ClipsRect(208, 802, 1120, 62);
        ClipsSpot s = ClipsCore.PanelSpot(work, pill, new ClipsPill(pill), 340, 260);
        Assert.Equal(new ClipsRect(1536 - 340 - 6, 864 - 260 - 6, 340, 260), s.Low);
        Assert.Equal(56, s.Reach);
        Assert.Equal(6, s.Rest);                                                 // 858 - (802 + 0.81 * 62) = 5.78
        Assert.Equal(316, s.Full);
        Assert.Equal((0, 0), (ClipsCore.PanelSpot(work, null, null, 340, 260).Reach, ClipsCore.PanelSpot(work, null, null, 340, 260).Rest));
        Assert.Equal(0, ClipsCore.PanelSpot(work, new ClipsRect(0, 0, 1536, 48), null, 340, 260).Reach);      // a bar at the top
        Assert.Equal(0, ClipsCore.PanelSpot(work, new ClipsRect(10, 802, 300, 62), null, 340, 260).Reach);    // not under it
        Assert.Equal(0, ClipsCore.PanelSpot(new ClipsRect(0, 0, 1536, 816), new ClipsRect(208, 816, 1120, 48), null, 340, 260).Reach);   // a bar outside the work area
        ClipsSpot tall = ClipsCore.PanelSpot(work, pill, new ClipsPill(pill), 340, 5000);
        Assert.Equal(864, tall.Height);
        Assert.Equal(0, tall.Reach);                                              // never lifted past the top
        var window = new ClipsRect(s.Low.X, s.Low.Y - s.Reach, 340, s.Full);
        ClipsRect card = ClipsCore.PanelCard(window, 260, s.Reach);
        Assert.Equal(802 - ClipsCore.Margin, card.Bottom);
        Assert.Equal(340 - 36, card.Width);
    }

    [Fact]
    public void The_gallery_window_is_centred_and_fits()
    {
        Assert.Equal(new ClipsRect(178, 52, 1180, 760), ClipsCore.GallerySpot(new ClipsRect(0, 0, 1536, 864)));
        Assert.Equal(new ClipsRect(40, 40, 920, 520), ClipsCore.GallerySpot(new ClipsRect(0, 0, 1000, 600)));
    }
}
