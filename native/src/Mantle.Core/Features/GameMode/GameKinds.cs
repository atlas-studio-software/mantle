using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using static Mantle.Core.Features.GameMode.GameModeJson;

namespace Mantle.Core.Features.GameMode;

/// <summary>What a kind of setting can use. A write comes back null in a test run, where nothing was sent.</summary>
public interface IGameRoad
{
    Task<JsonObject> AskAsync(string verb);
    Task<JsonObject?> WriteAsync(string verb, JsonObject args);
    /// Mantle's own pop-ups wait. In memory only: it dies with Mantle.
    bool HoldPopups { get; set; }
}

/// <summary>What a setting is now. <paramref name="Slot"/>: which of several values this is (power has one plugged in, one on battery).</summary>
public sealed record GameRead(bool Ok, string Slot = "", string Value = "", string? Reason = null);

/// <summary>What a write did. Skipped: the value was no longer the one asked for, so nothing was written.</summary>
public sealed record GameWrite(bool Ok, bool Skipped = false, string? Before = null, string? Reason = null, bool Sent = true);

/// <summary>One kind of setting a game's profile can hold: how it is read, written, and named.</summary>
public sealed record GameKind(string Key, string Label, string Help, IReadOnlyList<(string Value, string Label)> Choices,
    Func<IGameRoad, Task<GameRead>> Read, Func<IGameRoad, string, string, string, Task<GameWrite>> Write)
{
    /// Chosen for each game, else once for all of them.
    public bool PerGame { get; init; }
    /// The value in words; also for values that are no choice ("Best power efficiency" was there before).
    public Func<string, string> Say { get; init; } = v => v;
    /// The place a slot names, in words ("on battery"), or "".
    public Func<string, string> Where { get; init; } = _ => "";
    public bool Takes(string? value) => Choices.Any(c => c.Value == value);
}

/// <summary>THE TABLE: every kind of setting game mode can change while a game is in front. A new one is one more row here,
/// with its own read and its own write; saving, putting back, the retry and the words come with it.</summary>
public static class GameKinds
{
    /// "Change nothing": nothing is read, written or saved.
    public const string None = "";
    /// The profile that is not one game's but every game's.
    public const string EveryGame = "*";

    static string Mode(string v) => v switch { "performance" => "Best performance", "balanced" => "Balanced", "efficiency" => "Best power efficiency", _ => "a power mode of its own" };

    public static readonly GameKind Power = new("power", "Power mode", "Windows' power mode while this game is in front",
        [("performance", "Best performance"), ("balanced", "Balanced")], ReadPower, WritePower)
    { PerGame = true, Say = Mode, Where = s => s == "battery" ? "on battery" : "plugged in" };

    public static readonly GameKind Hold = new("hold", "Mantle's own pop-ups", "They wait until the game is no longer in front",
        [("on", "Held")],
        r => Task.FromResult(new GameRead(true, "mantle", r.HoldPopups ? "on" : "off")),
        (r, _, value, onlyIf) =>
        {
            var before = r.HoldPopups ? "on" : "off";
            if (before != onlyIf) return Task.FromResult(new GameWrite(true, true, before));
            r.HoldPopups = value == "on";
            return Task.FromResult(new GameWrite(true, false, before));
        })
    { Say = v => v == "on" ? "held" : "shown as usual" };

    public static readonly IReadOnlyList<GameKind> All = [Power, Hold];
    public static GameKind? Find(string? key) => All.FirstOrDefault(k => k.Key == key);

    static async Task<GameRead> ReadPower(IGameRoad road)
    {
        var st = await road.AskAsync("powermode.get").ConfigureAwait(true);
        if (False(st["ok"]) || !True(st["available"])) return new(false, Reason: Said(st, "Windows did not say what the power mode is"));
        if (Str(st["source"]) is not ("ac" or "battery") || Str(st["source"]) is not { } src) return new(false, Reason: "Windows did not say whether the PC is plugged in");
        if (True(st["saver"])) return new(false, src, Reason: "Energy saver is on, and Windows keeps Best power efficiency until it is off");
        if (!True(st["settable"])) return new(false, src, Reason: Said(st, "Windows does not take a power mode now"));
        return Str(st["configured"]?[src]) switch
        {
            null or "" => new(false, src, Reason: "Windows did not say what the power mode is"),
            // never set over a value that could not be put back
            "performance" or "balanced" or "efficiency" => new(true, src, Str(st["configured"]?[src])!),
            _ => new(false, src, Reason: "the power mode now is one Mantle could not put back, so it is left alone"),
        };
    }

    static async Task<GameWrite> WritePower(IGameRoad road, string slot, string value, string onlyIf)
    {
        var r = await road.WriteAsync("gamemode.power", new JsonObject { ["source"] = slot, ["mode"] = value, ["onlyIf"] = onlyIf }).ConfigureAwait(true);
        if (r is null) return new(true, Sent: false);
        if (False(r["ok"])) return new(false, Reason: Said(r, "Windows refused it"));
        return new(true, True(r["skipped"]), Str(r["before"]));
    }

    static string Said(JsonObject r, string other) => Str(r["reason"]) is { Length: > 0 } s ? Plain(s) : other;
}
