using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.GameMode;

/// <summary>The window in front, as the helper's gamemode.scan reports it (fg + its verdict).</summary>
public sealed record GameFg(int Pid, string? Exe = null, string? Title = null, bool Self = false, bool Fullscreen = false,
    bool GameStore = false, int? Quns = null);

/// <summary>One row of the helper's process list (gamemode.scan {procs, detail}).</summary>
public sealed record GameProc(int Pid, string? File, int Ppid = 0, int? Session = null, string? Path = null,
    string? Created = null, string? Prio = null, bool Pending = false, bool Elevated = false, string? Why = null,
    double? CpuMs = null, long Ws = 0);

/// <summary>detectGame's answer. <see cref="How"/>: known, store or exclusive.</summary>
public sealed record GameDetect(bool Game, string Why, string? File = null, int Pid = 0, string Title = "", string Exe = "",
    string? How = null);

/// <summary>
/// Which programs are games, for everything in Mantle that asks (Corners, screen recording, Clips, the bar, the task
/// manager, Spotify). Pure: no clock, no helper, no Windows. Game mode itself is stricter: it goes by exact name only
/// (<see cref="GameList"/>), never by "fills the screen".
/// </summary>
public static class GameModePlan
{
    public static readonly string[] KnownGames = { "VALORANT-Win64-Shipping.exe", "RobloxPlayerBeta.exe", "Minecraft.Windows.exe",
        "FortniteClient-Win64-Shipping.exe", "cs2.exe", "r5apex.exe", "RocketLeague.exe", "GTA5.exe", "Overwatch.exe",
        "League of Legends.exe", "EscapeFromTarkov.exe", "Cyberpunk2077.exe", "FC26.exe", "FC26_Showcase.exe", "FC26_Trial.exe",
        "RainbowSix.exe", "forzahorizon6.exe", "PioneerGame.exe", "FallGuys_client_game.exe" };
    static readonly string[] Java = { "javaw.exe", "java.exe" };
    static readonly Regex Launchers = new(@"^(RiotClient|LeagueClient|MinecraftLauncher|Minecraft Launcher|RobloxPlayerLauncher|RobloxStudio|EpicGamesLauncher|steam|Battle\.net)", RegexOptions.IgnoreCase);
    /// <summary>The running-game names: the known games plus Riot's stub.</summary>
    public static readonly string[] RunExes = KnownGames.Concat(new[] { "VALORANT.exe" }).ToArray();

    static readonly (Regex Re, string Why)[] Never =
    {
        (new(@"^(VALORANT|Riot|vgc|vgtray|vgk|vanguard|League|EasyAntiCheat|EAAntiCheat|BEService|BattlEye|FACEIT)", RegexOptions.IgnoreCase), "a game or its anti-cheat"),
        (new(@"^(javaw|java|Minecraft|Roblox|cs2|csgo|r5apex|Fortnite|RocketLeague|GTA5|Overwatch|EscapeFromTarkov|Cyberpunk2077)", RegexOptions.IgnoreCase), "a game"),
        (new(@"^(GameBar|XboxPcApp|XboxApp|GamingServices|steam|EpicGames|EADesktop|EALauncher|EABackgroundService|EALocalHostSvc|Origin|UbisoftConnect|Ubisoft Game Launcher|upc|UplayWebCore|GalaxyClient|Battle\.net|Agent\.exe)", RegexOptions.IgnoreCase), "game platform"),
        (new(@"^(Discord|TeamSpeak|ts3client|Mumble|Teams|ms-teams|Zoom|Skype|WhatsApp)", RegexOptions.IgnoreCase), "voice and calls"),
        (new(@"^(Spotify|vlc|wmplayer|Music\.UI|Microsoft\.Media\.Player|audiodg)", RegexOptions.IgnoreCase), "music and video"),
        (new(@"^(obs|Streamlabs|Medal)", RegexOptions.IgnoreCase), "recording"),
        (new(@"^(lghub|Razer|SteelSeries|iCUE|Corsair|NVIDIA|nvcontainer)", RegexOptions.IgnoreCase), "mouse, keyboard and graphics software"),
        (new(@"^(TabTip|GameInput|TextInputHost|ctfmon)", RegexOptions.IgnoreCase), "typing and controller input"),
        (new(@"^(Defender|MsMpEng|MpDefender|SecurityHealth|NisSrv)", RegexOptions.IgnoreCase), "security"),
        (new(@"^Mantle(\.|$)", RegexOptions.IgnoreCase), "part of Mantle"),
        (new(@"^(RtkAud|Realtek|Nahimic|Dolby|Waves|MaxxAudio|voicemeeter|EarTrumpet|SoundSwitch|Krisp)", RegexOptions.IgnoreCase), "sound"),
        (new(@"^(PowerToys|AutoHotkey|Logi|Wacom|WTablet|DS4Windows|x360ce|ViGEm|Synaptics|SynTP|ETDCtrl)", RegexOptions.IgnoreCase), "keyboard, mouse and controller software"),
        (new(@"^(tailscale|openvpn|wireguard|NordVPN|ProtonVPN|ExpressVPN|Surfshark|mullvad|Cloudflare|warp-svc|ZeroTier|Killer)", RegexOptions.IgnoreCase), "network software"),
        (new(@"^explorer", RegexOptions.IgnoreCase), "Windows' own shell"),
    };

    /// <summary>The "a game" names (Electron _gamemode-plan.js NEVER[1].re), for the task manager's isGame (round 3c).</summary>
    public static Regex GameNames => Never[1].Re;

    public static string BaseName(string? p) { var s = p ?? ""; int i = s.LastIndexOfAny(new[] { '\\', '/' }); return i < 0 ? s : s[(i + 1)..]; }
    public static bool SameFile(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
    public static bool IsJava(string? f) => Java.Any(j => SameFile(j, f));

    /// <summary>Is the window in front a game? <paramref name="procs"/> names it by pid when its path could not be read.</summary>
    public static GameDetect DetectGame(GameFg? fg, IReadOnlyList<GameProc>? procs)
    {
        if (fg == null || fg.Pid == 0 || fg.Self) return new(false, fg?.Self == true ? "Mantle is in front" : "no app is in front");
        var file = BaseName(fg.Exe);
        if (file.Length == 0 && procs != null) { var p = procs.FirstOrDefault(q => q != null && q.Pid == fg.Pid); if (!string.IsNullOrEmpty(p?.File)) file = p.File!; }
        var title = fg.Title ?? "";
        GameDetect B(bool game, string why, string? how = null) => new(game, why, file.Length == 0 ? null : file, fg.Pid, title, fg.Exe ?? "", how);
        if (file.Length == 0) return B(false, "the app in front could not be named");
        if (Launchers.IsMatch(file)) return B(false, $"{file} is a launcher, not the game");
        if (KnownGames.Any(g => SameFile(g, file))) return B(true, $"{file} is a known game", "known");
        if (IsJava(file) && title.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase)) return B(true, $"{file} has a Minecraft window", "known");
        if (fg.GameStore && fg.Fullscreen) return B(true, $"{file} is on Windows' own game list (Game Bar) and fills its monitor", "store");
        if (fg.Quns == 3) return B(true, $"{file} runs exclusive full-screen Direct3D", "exclusive");
        return B(false, fg.Fullscreen ? $"{file} fills the screen but is not a game" : $"{file} is not a game");
    }

    /// <summary>The known games RUNNING in the user's own session, in front or not. <paramref name="seen"/> (kept by
    /// the caller) remembers a javaw pid once it was in front with a Minecraft window; it is dropped once gone.</summary>
    public static List<GameProc> RunningGames(GameFg? fg, IReadOnlyList<GameProc>? procs, int? ownSession,
        IDictionary<int, string>? seen = null, IEnumerable<string>? extra = null)
    {
        seen ??= new Dictionary<int, string>();
        var list = procs ?? Array.Empty<GameProc>();
        var d = DetectGame(fg, list);
        if (d.Game && IsJava(d.File)) seen[d.Pid] = d.File!;
        var names = RunExes.Concat(extra ?? Array.Empty<string>()).ToList();
        var outp = new List<GameProc>(); var alive = new HashSet<int>();
        foreach (var p in list)
        {
            if (p == null) continue;
            alive.Add(p.Pid);
            if (ownSession != null && p.Session != null && p.Session != ownSession) continue;
            if (names.Any(g => SameFile(g, p.File)) || (seen.TryGetValue(p.Pid, out var f) && SameFile(f, p.File))) outp.Add(new GameProc(p.Pid, p.File));
        }
        if (list.Count > 0) foreach (var pid in seen.Keys.ToList()) if (!alive.Contains(pid)) seen.Remove(pid);
        return outp;
    }

    /// <summary>"VALORANT" for VALORANT.exe / VALORANT-Win64-Shipping.exe; names joined, each once.</summary>
    public static string GameLabel(IEnumerable<string?>? files)
    {
        var outp = new List<string>();
        foreach (var f in files ?? Array.Empty<string?>())
        {
            var n = Regex.Replace(Regex.Replace(BaseName(f), @"\.exe$", "", RegexOptions.IgnoreCase), @"-Win64-Shipping$", "", RegexOptions.IgnoreCase);
            if (n.Length > 0 && !outp.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))) outp.Add(n);
        }
        return string.Join(", ", outp);
    }

    /// <summary>Why a program is not a game (its own maker's launcher, anti-cheat, Windows, an everyday app), or null.</summary>
    public static string? NeverWhy(string? file)
    {
        foreach (var (re, why) in Never) if (re.IsMatch(file ?? "")) return why;
        return null;
    }
}
