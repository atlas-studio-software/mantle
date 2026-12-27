using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

[PageOf("gaming")]
public static class GameBarPage
{
    const string P = "gaming.game-bar";

    public static PageDef Page => new("game-bar", "Xbox Game Bar")
    {
        Order = 0, Icon = "pad", Help = "Controller button, the Game Bar app", Reads = [Game.Source],
        Groups =
        [
            new("Xbox Game Bar",
                Game.Toggle(P + ".controller", "controller", "Open Xbox Game Bar using this button on a controller",
                    "The Xbox button on a controller opens Game Bar over your game", "xbox button controller gamepad nexus game bar") with { Uris = ["ms-settings:gaming-gamebar"] },
                new StatusRow(P + ".app", "Xbox Game Bar app")
                {
                    From = "game", ReadLead = Game.Lead, Help = "Windows' own overlay for captures, audio and performance widgets (Win+G)", Keywords = "win+g overlay widgets installed",
                    Show = r => r["game"].Yes("gameBar")
                        ? new Look { Value = "Installed", Tone = Tone.Ok }
                        : new Look
                        {
                            Value = "Not installed", Tone = Tone.Warn,
                            Reason = "The Xbox Game Bar app is not on this PC, so Win+G and the controller button do nothing until it is installed from the Microsoft Store",
                        },
                }),
        ],
    };
}

[PageOf("gaming")]
public static class CapturesPage
{
    const string P = "gaming.captures";
    const string Fps = "background recording keeps the graphics chip encoding the last seconds of every game, which costs frames on this PC's integrated graphics";
    const string FolderWhy = "Read only here: Windows keeps captures in the Captures folder inside your Videos folder, and it moves only when the Videos folder moves";
    static readonly (string, string)? Background = ("background", "Record what happened"), Audio = ("audio", "Capture audio when recording a game");

    public static PageDef Page => new("captures", "Captures")
    {
        Order = 1, Icon = "rec", Help = "Background recording, audio and video quality", Reads = [Game.Source],
        Groups =
        [
            new((string?)null,
                new NoteRow(P + ".policy", "") { Tone = Tone.Warn, Show = r => r["game"].Some("policy") is { } why ? new Look { Text = "Every capture setting is read only here: " + why } : Look.Hide },
                new NoteRow(P + ".off", "") { Tone = Tone.Warn, Show = r => r["game"].Some("capturesOff") is { } why ? new Look { Text = why } : Look.Hide }),
            new((string?)null,
                new StatusRow(P + ".folder", "Captures location")
                {
                    From = "game", ReadLead = Game.Lead, Keywords = "folder clips videos where saved captures", Uris = ["ms-settings:gaming-gamedvr"],
                    Show = r =>
                    {
                        var f = r["game"].At("folder");
                        string? path = f.Some("path"), why = f.Some("why");
                        return new Look
                        {
                            Help = path ?? "Unknown", Value = f.Yes("exists") ? Say.Plural((int)(f.Num("files") ?? 0), "file") : "Not made yet",
                            Reason = path is null ? why ?? "Windows did not say where it is" : null,
                            Info = FolderWhy + (path is not null && !f.Yes("exists") && why is not null ? $" ({why})" : ""),
                        };
                    },
                },
                new ButtonRow(P + ".clips", "Clips")
                {
                    Text = "Open Clips", Help = "Mantle's gallery of your recordings and screenshots: play, trim, copy, share", Keywords = "clips gallery recordings screenshots trim share",
                    Write = new(async (p, _) => p.Road.Test
                        ? new Answer(true, "Test run, nothing opened: Mantle would open Clips") { DryRun = true }
                        : Steps.Take(await p.Road.CommandAsync("clips.open", new JsonObject()).ConfigureAwait(true))),
                }),
            new("Recording",
                Game.Toggle(P + ".background", "background", "Record what happened", "Keeps the last seconds of a game so you can save them after they happen (Win+Alt+G)",
                    "background recording game dvr clip last seconds fps performance", more: (game, look) =>
                    {
                        var cost = game.Some("fpsCost") ?? Fps;
                        return look.Value is { On: true }
                            ? look with { Info = null, Reason = $"On: {cost}. Turn it off unless you want to save clips after they happen" }
                            : look with { Info = "Off, which is best for your frame rate: " + cost };
                    }),
                Game.Toggle(P + ".battery", "battery", "Record while on battery power", "Background recording also runs when the laptop is unplugged", "background recording battery", Background),
                Game.Toggle(P + ".wireless", "wireless", "Record while wirelessly projecting my screen", "Background recording also runs while this screen is cast to another display",
                    "background recording cast miracast", Background),
                Game.Choice(P + ".buffer", "buffer", "Record the last", "How much background recording keeps", "background recording length seconds minutes", ChoiceStyle.Dropdown, Background),
                Game.Choice(P + ".max-length", "maxLength", "Max recording length", "A recording you start stops by itself after this long", "recording length hours minutes", ChoiceStyle.Dropdown)),
            new("Recorded audio",
                Game.Toggle(P + ".audio", "audio", "Capture audio when recording a game", "The game's sound goes into the recording", "sound audio recording"),
                Game.Toggle(P + ".mic", "mic", "Turn on my microphone by default when I record", "Your voice goes into the recording too", "microphone mic voice recording", Audio),
                Game.Choice(P + ".audio-quality", "audioQuality", "Audio quality", "Higher quality makes bigger files", "kbps bitrate audio recording", ChoiceStyle.Segmented, Audio)),
            new("Recorded video",
                Game.Choice(P + ".frame-rate", "frameRate", "Video frame rate", "60 fps looks smoother and costs more while recording", "fps 30 60 frame rate recording", ChoiceStyle.Segmented),
                Game.Choice(P + ".quality", "quality", "Video quality", "High makes bigger files and costs more while recording", "standard high quality bitrate recording", ChoiceStyle.Segmented),
                Game.Toggle(P + ".cursor", "cursor", "Capture mouse cursor when recording a game", "The pointer shows in the recording", "mouse pointer cursor recording")),
        ],
    };
}

[PageOf("gaming")]
public static class GameModePage
{
    const string P = "gaming.game-mode", Missing = "Mantle did not list its game mode feature";

    static Reading Feature(Readings r) => r["mantle"].List("features").FirstOrDefault(f => f.Text("name") == "gamemode") ?? Reading.Waiting;
    static bool Off(Readings r) => Feature(r) is { Ok: true } f && f.Has("enabled") && !f.Yes("enabled");

    static ToggleRow Option(string id, string key, string label, string words) => new(id, label)
    {
        From = "mantle", ReadLead = "Mantle's features", Keywords = words, Write = Write.FeatureOption("gamemode", key),
        Show = r =>
        {
            var f = Feature(r);
            if (!f.Ok) return Look.Off(Missing);
            if (f.List("options").FirstOrDefault(o => o.Text("key") == key) is not { } o) return Look.Off($"Mantle game mode has no \"{key}\" option in this build");
            return new Look
            {
                Label = o.Some("label"), Help = o.Some("help"), Value = o.Yes("value"), Reason = o.Some("note"),
                Info = Off(r) ? "Kept for when Mantle game mode is switched on again" : null,
            };
        },
    };

    public static PageDef Page => new("game-mode", "Game Mode")
    {
        Order = 2, Icon = "game", Help = "Windows' Game Mode and Mantle's",
        Reads =
        [
            Game.Source,
            Read.Command("state", "gamemode.state") with { On = ["gamemode.state"] },
            Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] },
        ],
        Groups =
        [
            new("Windows Game Mode",
                Game.Toggle(P + ".windows", "gameMode", "Game Mode",
                    "Windows' own: the game gets first call on the processor and graphics, and Windows Update holds driver installs and restart notices while you play",
                    "windows game mode performance optimize") with { Uris = ["ms-settings:gaming-gamemode"] }),
            new("Mantle game mode",
                new StatusRow(P + ".mantle-status", "Mantle game mode now")
                {
                    Help = "Mantle's own, on top of Windows': best power mode, your other apps slowed, Spotify closed if it is not playing, and Mantle rests with the bar out of the way while a known game runs",
                    Keywords = "mantle game mode status resting", Show = Now,
                },
                new ToggleRow(P + ".mantle", "Mantle game mode")
                {
                    From = "mantle", ReadLead = "Mantle's features", Help = "Mantle's game mode feature, the same switch as in the Mantle section", Keywords = "mantle game mode feature performance",
                    Write = Write.Feature("gamemode") with { Reads = ["state"] },
                    Show = r =>
                    {
                        var f = Feature(r);
                        if (!f.Ok) return Look.Off(Missing);
                        bool failed = f.Has("ok") && !f.Yes("ok");
                        return new Look
                        {
                            Value = f.Yes("enabled"), Disabled = failed && !f.Yes("enabled"),
                            Reason = failed ? "Mantle game mode did not load: " + (f.Some("reason") ?? Perso.NoReason) : null,
                        };
                    },
                },
                Option(P + ".mantle-auto", "auto", "Turn on by itself for games", "mantle game mode automatic auto"),
                Option(P + ".mantle-saver", "liftSaver", "Lift Energy saver while gaming on battery", "mantle game mode energy saver battery"),
                Option(P + ".mantle-boost", "boost", "Boost: free memory and power for the game", "mantle game mode boost memory ram free trim efficiency background apps")),
            new("What Mantle game mode is doing",
                new ListRow(P + ".mantle-actions", "What Mantle game mode is doing")
                {
                    Keywords = "mantle game mode actions power background apps",
                    Show = r => new Look
                    {
                        Items = r["state"].Yes("on") ? [.. r["state"].List("actions").Select(Doing)] : [],
                        Empty = r["state"].IsWaiting ? "Reading…" : !r["state"].Ok ? StateWhy(r) ?? "Not reported"
                            : r["state"].Yes("on") ? "Nothing to show yet" : "Nothing right now: Mantle game mode is off",
                    },
                }),
            new((string?)null,
                new ButtonRow(P + ".mantle-more", "All of Mantle's options")
                {
                    Text = "Open", Help = "Mantle's other features and switches", Keywords = "mantle options features", Go = new Place("mantle", null, SettingsSearch.FeatureRow("gamemode")),
                }),
        ],
    };

    static string? StateWhy(Readings r) => string.IsNullOrEmpty(r["state"].Reason) ? null : "Mantle game mode could not be read: " + r["state"].Reason;

    static Look Now(Readings r)
    {
        var g = r["state"];
        bool off = Off(r);
        if (g.IsWaiting) return Look.Of("Reading…");
        if (off || (g.Ok && g.Has("enabled") && !g.Yes("enabled"))) return Look.Of("Switched off");
        if (!g.Ok) return new Look { Value = "—", Reason = StateWhy(r) ?? "Mantle game mode did not report its state" };
        var what = g.Yes("on") ? AppsText.Dots("On", g.Some("game.title") ?? g.Some("game.file"), g.Text("how") == "manual" ? "by hand" : null)
            : g.Yes("rest.on") ? "Resting for a game"
            : "Off · " + (g.Yes("auto") ? "waiting for a game" : "turns on only by hand");
        return new Look
        {
            Value = what, Tone = g.Yes("on") ? Tone.Ok : null,
            Reason = g.Has("watching") && !g.Yes("watching") && g.Some("reason") is { } why ? "Games are not being watched: " + why : null,
        };
    }

    static ListItem Doing(Reading a, int i)
    {
        string? key = a.Some("key"), text = a.Some("text"), status = a.Some("status");
        bool bad = status is "failed" or "blocked";
        return new(GroupDef.Key(key ?? i.ToString()), a.Some("label") ?? key ?? "")
        {
            Help = bad ? null : text, Reason = bad ? text ?? Perso.NoReason : null,
            Value = status switch { "ok" => "Done", "dry" => "Test run", "blocked" => "Not possible", "failed" => "Failed", "skipped" => "Skipped", _ => status },
        };
    }
}
