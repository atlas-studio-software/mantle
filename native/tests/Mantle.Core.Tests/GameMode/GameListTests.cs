using System.Linq;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.GameMode;

/// Which programs are games, and the flicker guard: pure, made-up windows.
public class GameListTests
{
    static readonly string[] None = [];

    [Theory]
    [InlineData("VALORANT-Win64-Shipping.exe", "VALORANT")]
    [InlineData("FC26.exe", "FC 26")]
    [InlineData("FC26_Showcase.exe", "FC 26 Showcase")]
    [InlineData("FC26_Trial.exe", "FC 26 Trial")]
    [InlineData("RainbowSix.exe", "Rainbow Six Siege")]
    [InlineData("forzahorizon6.exe", "Forza Horizon 6")]
    [InlineData("PioneerGame.exe", "ARC Raiders")]
    [InlineData("FortniteClient-Win64-Shipping.exe", "Fortnite")]
    [InlineData("RocketLeague.exe", "Rocket League")]
    [InlineData("FallGuys_client_game.exe", "Fall Guys")]
    public void The_built_in_games_are_on_the_list_by_their_exact_exe(string exe, string name)
    {
        var list = GameList.Of([], None);
        Assert.Equal(name, GameList.Match(list, exe.ToUpperInvariant(), "")!.Name);
        Assert.Null(GameList.Match(list, "My" + exe, ""));
    }

    [Fact]
    public void Java_counts_only_with_a_minecraft_window()
    {
        var list = GameList.Of([], None);
        Assert.Equal("Minecraft (Java)", GameList.Match(list, "javaw.exe", "Minecraft 1.21")!.Name);
        Assert.Equal("Minecraft (Java)", GameList.Match(list, "java.exe", "Minecraft* 1.21")!.Name);
        Assert.Null(GameList.Match(list, "javaw.exe", "Some editor"));
        Assert.Null(GameList.Match(list, "javaw.exe", null));
        Assert.Null(GameList.Match(GameList.Of([], ["javaw.exe"]), "java.exe", "Minecraft 1.21"));
    }

    [Theory]
    [InlineData("VALORANT.exe")]
    [InlineData("RiotClientServices.exe")]
    [InlineData("vgc.exe")]
    [InlineData("EasyAntiCheat_EOS.exe")]
    [InlineData("FortniteClient-Win64-Shipping_EAC_EOS.exe")]
    [InlineData("FortniteLauncher.exe")]
    [InlineData("RobloxPlayerLauncher.exe")]
    [InlineData("MinecraftLauncher.exe")]
    [InlineData("steam.exe")]
    [InlineData("steamwebhelper.exe")]
    [InlineData("EpicGamesLauncher.exe")]
    [InlineData("EADesktop.exe")]
    [InlineData("Battle.net.exe")]
    [InlineData("UbisoftConnect.exe")]
    [InlineData("BEService_x64.exe")]
    [InlineData("explorer.exe")]
    [InlineData("Discord.exe")]
    [InlineData("javaw.exe.exe")]
    public void A_launcher_an_anti_cheat_or_an_app_is_never_a_game_even_added_by_hand(string exe)
    {
        if (exe != "javaw.exe.exe") Assert.NotNull(GameList.NotAGame(exe));
        var list = GameList.Of(exe == "javaw.exe.exe" ? [] : [new(exe, "Made up")], None);
        Assert.Null(GameList.Match(list, exe, "Minecraft"));
    }

    [Fact]
    public void An_added_game_counts_and_a_hidden_built_in_one_does_not()
    {
        var list = GameList.Of([new("OrchardQuest.exe", "Orchard Quest", true), new("orchardquest.EXE", "Twice"), new("RocketLeague.exe", "Mine")], ["cs2.exe"]);
        Assert.Equal(new GameEntry("OrchardQuest.exe", "Orchard Quest"), GameList.Match(list, "ORCHARDQUEST.exe", ""));
        Assert.Single(list, g => GameList.Same(g.Exe, "OrchardQuest.exe"));
        Assert.Equal("Rocket League", GameList.Match(list, "RocketLeague.exe", "")!.Name);
        Assert.Null(GameList.Match(list, "cs2.exe", ""));
        Assert.Equal(GameList.Builtin.Count, list.Count);   // one hidden, one added
    }

    [Theory]
    [InlineData("  \"C:\\Games\\Orchard\\OrchardQuest\" ", "OrchardQuest.exe")]
    [InlineData("OrchardQuest.exe", "OrchardQuest.exe")]
    [InlineData("", null)]
    [InlineData("C:\\Games\\", null)]
    [InlineData("Orchard?.exe", null)]
    [InlineData(null, null)]
    public void What_was_typed_becomes_an_exe_name_or_nothing(string? typed, string? exe) => Assert.Equal(exe, GameList.CleanExe(typed));

    // ---- the flicker guard

    static readonly GameEntry A = new("a.exe", "A"), B = new("b.exe", "B");

    [Fact]
    public void A_switch_away_shorter_than_the_guard_changes_nothing()
    {
        var p = new GamePresence();
        Assert.Null(p.Next(A, true, 0));
        Assert.Equal(A, p.Active);
        Assert.Equal(1500, p.Next(null, true, 1000));
        Assert.Equal(1, p.Next(null, true, 2499));
        Assert.Equal(A, p.Active);
        Assert.Null(p.Next(A, true, 2499));       // back in time: the count starts again next time
        Assert.Equal(1500, p.Next(null, true, 9000));
        Assert.Null(p.Next(null, true, 10500));
        Assert.Null(p.Active);
    }

    [Fact]
    public void A_game_that_ended_is_over_at_once_and_a_second_game_waits_for_the_guard()
    {
        var p = new GamePresence();
        p.Next(A, true, 0);
        Assert.Null(p.Next(null, false, 10));
        Assert.Null(p.Active);
        p.Next(A, true, 20);
        Assert.Equal(1500, p.Next(B, true, 30));
        Assert.Equal(A, p.Active);
        Assert.Null(p.Next(B, true, 1530));
        Assert.Equal(B, p.Active);
        p.Clear();
        Assert.Null(p.Active);
        Assert.Null(p.Next(null, false, 1600));
    }
}
