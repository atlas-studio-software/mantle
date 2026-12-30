using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.GameMode;

/// <summary>One game on the list: its exact exe name and what Mantle calls it.</summary>
public sealed record GameEntry(string Exe, string Name, bool Builtin = false);

/// <summary>
/// Game mode's list of games. Pure. A game is a program on this list by its EXACT exe name; Java only counts with a
/// Minecraft window. A launcher or an anti-cheat is never a game, on the built-in list or added by hand. Nothing is
/// guessed from full screen or graphics load.
/// </summary>
public static class GameList
{
    const string JavaExe = "javaw.exe";

    public static readonly IReadOnlyList<GameEntry> Builtin = GameModePlan.KnownGames.Select(e => new GameEntry(e, NameOf(e), true))
        .Append(new(JavaExe, "Minecraft (Java)", true)).ToArray();

    /// Parts of a game that are not the game: its launcher, its anti-cheat stub, its crash reporter.
    static readonly Regex Helper = new(@"(launcher|bootstrapper|_EAC|_EAC_EOS|_BE|anti-?cheat|crash(report|handler|pad).*|updater|installer|setup|webhelper)(\.exe)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string NameOf(string exe) => exe switch
    {
        "VALORANT-Win64-Shipping.exe" => "VALORANT",
        "RobloxPlayerBeta.exe" => "Roblox",
        "Minecraft.Windows.exe" => "Minecraft",
        "FortniteClient-Win64-Shipping.exe" => "Fortnite",
        "cs2.exe" => "Counter-Strike 2",
        "r5apex.exe" => "Apex Legends",
        "RocketLeague.exe" => "Rocket League",
        "GTA5.exe" => "GTA V",
        "EscapeFromTarkov.exe" => "Escape from Tarkov",
        "Cyberpunk2077.exe" => "Cyberpunk 2077",
        "FC26.exe" => "FC 26",
        "FC26_Showcase.exe" => "FC 26 Showcase",
        "FC26_Trial.exe" => "FC 26 Trial",
        "RainbowSix.exe" => "Rainbow Six Siege",
        "forzahorizon6.exe" => "Forza Horizon 6",
        "PioneerGame.exe" => "ARC Raiders",
        "FallGuys_client_game.exe" => "Fall Guys",
        _ => GameModePlan.GameLabel(new[] { exe }),
    };

    public static bool Same(string? a, string? b) => GameModePlan.SameFile(a, b);
    public static GameEntry? Find(IEnumerable<GameEntry> list, string? exe) => list.FirstOrDefault(g => Same(g.Exe, exe));

    /// <summary>The games that count now: the built-in ones not hidden, then the added ones.</summary>
    public static List<GameEntry> Of(IEnumerable<GameEntry> added, IReadOnlyCollection<string> hidden)
    {
        var list = Builtin.Where(b => !hidden.Any(h => Same(h, b.Exe))).ToList();
        // a hand-edited settings file goes through the same rule as the page
        foreach (var a in added)
            if (Find(Builtin, a.Exe) is null && Find(list, a.Exe) is null && NotAGame(a.Exe) is null) list.Add(a with { Builtin = false });
        return list;
    }

    /// <summary>The listed game this program is, or null.</summary>
    public static GameEntry? Match(IReadOnlyList<GameEntry> list, string? file, string? title)
    {
        if (string.IsNullOrEmpty(file)) return null;
        if (GameModePlan.IsJava(file)) return (title ?? "").StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase) ? Find(list, JavaExe) : null;
        return Find(list, file);
    }

    /// <summary>What was typed or picked, as an exe name ("C:\Games\Foo\foo" is "foo.exe"), or null when it is none.</summary>
    public static string? CleanExe(string? typed)
    {
        var s = GameModePlan.BaseName((typed ?? "").Trim().Trim('"')).Trim();
        if (s.Length == 0) return null;
        if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s += ".exe";
        return s.Length is > 4 and <= 120 && s.IndexOfAny(new[] { '<', '>', ':', '"', '|', '?', '*' }) < 0 && !s.Any(char.IsControl) ? s : null;
    }

    /// <summary>A name for a game that came without one.</summary>
    public static string PlainName(string exe) => NameOf(exe);

    /// <summary>Why this program can never be on the list, in words that follow its name, or null.</summary>
    public static string? NotAGame(string exe)
    {
        if (Find(Builtin, exe) is not null) return null;
        if (GameModePlan.IsJava(exe)) return "runs many programs; Minecraft in Java is on the list already";
        if (Helper.IsMatch(exe)) return "is a launcher or a helper, not the game itself";
        var why = GameModePlan.NeverWhy(exe);
        return why switch
        {
            null or "a game" => null,
            "a game or its anti-cheat" => "is a launcher or anti-cheat, not the game itself",
            _ => $"is not a game ({why})",
        };
    }
}
