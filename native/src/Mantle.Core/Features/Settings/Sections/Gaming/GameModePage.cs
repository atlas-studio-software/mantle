using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Settings, Gaming, Game Mode: Windows' own switch, and Mantle's: one switch with what is happening now, the games
/// it knows with what each one changes, and adding one. Every choice starts as "Change nothing".</summary>
[PageOf("gaming")]
public static class GameModePage
{
    const string P = "gaming.game-mode", Nothing = "none", Pick = P + ".open", Typed = P + ".exe";

    public static PageDef Page => new("game-mode", "Game Mode")
    {
        Order = 2, Icon = "game", Help = "Windows' Game Mode, and what Mantle changes for each game",
        Reads =
        [
            Game.Source,
            Read.Command("state", "gamemode.state") with { On = ["gamemode.state"] },
            Read.Command("programs", "gamemode.programs") with { On = ["gamemode.state"] },
        ],
        Groups =
        [
            new("Windows Game Mode",
                Game.Toggle(P + ".windows", "gameMode", "Game Mode",
                    "Windows' own: the game gets first call on the processor and graphics, and Windows Update holds driver installs and restart notices while you play",
                    "windows game mode performance optimize") with { Uris = ["ms-settings:gaming-gamemode"] }),
            new("Mantle's game mode",
                new ToggleRow(P + ".mantle", "Game mode")
                {
                    From = "state", ReadLead = "Game mode", Keywords = "mantle game mode status playing", Write = Switch, Show = Now,
                },
                new StatusRow(P + ".last", "Last game")
                {
                    From = "state", ReadLead = "Game mode", Keywords = "mantle game mode last put back",
                    Show = r => r["state"].Some("last.text") is { } last ? new Look { Help = last, Tone = r["state"].No("last.ok") ? Tone.Warn : null } : Look.Hide,
                },
                new ToggleRow(P + ".hold", GameKinds.Hold.Label + " wait")
                {
                    From = "state", ReadLead = "Game mode", Help = "Hold Mantle's notifications until the game is no longer in front. Off: they show over a game in a window",
                    Keywords = "mantle game mode notifications quiet hold pop-ups do not disturb",
                    Write = Write.Command("gamemode.hold", v => new JsonObject { ["on"] = v.On }, r => r.Yes("hold")),
                    Show = r => new Look { Value = r["state"].Yes("hold"), Info = Asleep(r["state"]) },
                }),
            new("Games",
                new ListRow(P + ".games", "Games")
                {
                    From = "state", ReadLead = "The list of games", Keywords = "mantle game mode games list power mode best performance balanced remove",
                    Help = "What a game changes happens only while it is in front, and goes back when you switch away or close it",
                    Empty = "No games. Add one below", Act = (item, _) => Remove(item.Key),
                    Show = r => new Look { Items = [.. r["state"].List("games").Select(Row)] },
                },
                new ButtonRow(P + ".restore", "Built-in games you removed")
                {
                    From = "state", ReadLead = "The list of games", Text = "Put back", Keywords = "mantle game mode restore built-in games",
                    Write = Write.Command("gamemode.restore", _ => new JsonObject()),
                    Show = r => (int)(r["state"].Num("hiddenGames") ?? 0) is > 0 and var n ? new Look { Help = $"{Say.Plural(n, "game")} from Mantle's own list, with the choices you made for {(n == 1 ? "it" : "them")}" } : Look.Hide,
                }),
            new("Add a game",
                new ChoiceRow(Pick, "A program that is open now")
                {
                    Style = ChoiceStyle.Dropdown, Start = Nothing, Options = [new(Nothing, "Choose a program")], Write = Write.Keep(), Keywords = "mantle game mode add game program running",
                    Show = r => new Look
                    {
                        Options = [new(Nothing, r["programs"].IsWaiting ? "Reading…" : r["programs"].Ok && r["programs"].List("programs").Count == 0 ? "Nothing to add is open" : "Choose a program"),
                            .. r["programs"].List("programs").Where(p => p.Some("exe") is not null).Select(p => new Option(p.Text("exe")!, Program(p)))],
                        Reason = r["programs"] is { Ok: false, IsWaiting: false } bad ? "The open programs could not be read: " + bad.Reason : null,
                    },
                },
                new TextRow(Typed, "Or its program name")
                {
                    Placeholder = "game.exe", Help = "The name Task Manager shows for the game, with .exe", Write = Write.Keep(), Keywords = "mantle game mode add game exe name",
                },
                new ButtonRow(P + ".add", "Add it to the list")
                {
                    Text = "Add", Keywords = "mantle game mode add game", Write = Add, Show = r => new Look { Disabled = Chosen(r) is null },
                }),
        ],
    };

    static string Program(Reading p) => p.Some("title") is { } title && title != p.Text("name") ? $"{(title.Length > 50 ? title[..50] + "…" : title)} ({p.Text("exe")})" : p.Text("exe")!;

    /// The typed name wins over the one picked: it is the later, more careful act.
    static string? Chosen(Readings r) => r.ValueOf(Typed).Text?.Trim() is { Length: > 0 } typed ? typed
        : r.ValueOf(Pick).Text is { Length: > 0 } picked && picked != Nothing ? picked : null;

    static Write Add => new(async (p, _) =>
    {
        if (Chosen(p.Readings) is not { } exe) return Answer.No("Choose a program or type its name first");
        var name = p.Readings["programs"].List("programs").FirstOrDefault(x => x.Text("exe") == exe)?.Some("name");
        var a = new JsonObject { ["exe"] = exe };
        if (name is not null) a["name"] = name;
        return Steps.Take(await p.Road.CommandAsync("gamemode.add", a).ConfigureAwait(true));
    }) { Clears = [Pick, Typed], Reads = ["state", "programs"] };

    static Write Remove(string key) => new(async (p, _) =>
        p.Readings["state"].List("games").FirstOrDefault(g => KeyOf(g) == key)?.Some("exe") is { } exe
            ? Steps.Take(await p.Road.CommandAsync("gamemode.remove", new JsonObject { ["exe"] = exe }).ConfigureAwait(true))
            : Answer.No("That game is not on the list any more") with { Gone = true }) { Reads = ["programs"] };

    /// Mantle's list of features has a switch for the whole feature; turning game mode on here turns that on as well.
    static Write Switch => new(async (p, v) =>
    {
        if (v.On && p.Readings["state"].No("enabled"))
        {
            var on = await p.Road.CommandAsync("settings.enable", new JsonObject { ["feature"] = "gamemode", ["on"] = true }).ConfigureAwait(true);
            if (!on.Ok) return Steps.Take(on);
        }
        return Steps.Take(await p.Road.CommandAsync("gamemode.set", new JsonObject { ["on"] = v.On }).ConfigureAwait(true), r => r.Yes("on"));
    });

    static string? Asleep(Reading s) => s.No("enabled") || s.No("on") ? "Kept for when game mode is on again" : null;

    /// The switch and, under it, the one line of what is happening.
    static Look Now(Readings r)
    {
        var s = r["state"];
        bool off = s.No("enabled"), blind = s.Yes("on") && s.No("watching") && s.Some("watchWhy") is { } w && w != "starting";
        var trouble = s.Some("warn");
        var failed = s.List("changes").Any(c => c.Text("status") == "failed");
        return new Look
        {
            Value = !off && s.Yes("on"),
            Help = off ? "Switched off in Mantle's list of features. Turning it on here turns it on there too" : blind || failed ? "" : s.Text("line"),
            Reason = off ? null : trouble is not null ? GameModeView.Cap(trouble) : blind || failed ? s.Text("line") : null,
            Info = s.Yes("dry") ? "Test run: nothing on this PC is changed" : null,
        };
    }

    /// Row ids reach the log, so a game the user added goes by a hash there and never by its own name.
    static string KeyOf(Reading g) => (g.Text("exe") ?? "").ToLowerInvariant() is var exe && g.Yes("builtin") ? GroupDef.Key(exe) : HashKey.Of(exe);

    static ListItem Row(Reading g)
    {
        string exe = g.Text("exe") ?? "", key = KeyOf(g);
        var made = GameKinds.All.Where(k => k.PerGame).Select(k => (Kind: k, Value: g.Some(k.Key))).Where(x => x.Value is not null).ToArray();
        return new(key, g.Some("name") ?? exe)
        {
            Help = g.Yes("open") ? exe + " · open now" : exe,
            Value = made.Length == 0 ? "Change nothing" : string.Join(", ", made.Select(x => $"{x.Kind.Label}: {x.Kind.Say(x.Value!)}")),
            Actions = [new("choose", "Change") { Opens = true }, new("remove", "Remove")],
            Rows = now => GameKinds.All.Where(k => k.PerGame).Select(k => new ChoiceRow($"{P}.game.{key}.{k.Key}", k.Label + " while playing")
            {
                Style = ChoiceStyle.Dropdown, Help = k.Help, Options = [new(Nothing, "Change nothing"), .. k.Choices.Select(c => new Option(c.Value, c.Label))],
                Write = Write.Command("gamemode.profile", v => new JsonObject { ["exe"] = exe, ["kind"] = k.Key, ["value"] = v.Text is { } t && t != Nothing ? t : "" }) with { Reads = ["state"] },
                Show = r => new Look { Value = r["state"].List("games").FirstOrDefault(x => x.Text("exe") == exe)?.Some(k.Key) ?? Nothing, Info = Asleep(r["state"]) },
            }),
        };
    }
}
