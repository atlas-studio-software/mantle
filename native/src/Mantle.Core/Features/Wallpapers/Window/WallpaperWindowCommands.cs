// WallpaperWindowCommands.cs - the commands of the Wallpapers window (lane n-wall-window): lib/wallpaper.js openLibrary,
// COMMANDS['wallpaper.window'] and the part of listing() that Settings reads.
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Lifecycle;

namespace Mantle.Core.Features.Wallpapers.Window;

/// <summary>What the desktop's menu, the tray, the launcher, Settings and a second start ask the Wallpapers window for. The window
/// is the surface <see cref="Surface"/>, made the first time it is asked for. The place it was left at is one small file of its own,
/// beside the library and not in it.</summary>
public sealed class WallpaperWindowCommands
{
    public const string Owner = "wallpaperWindow", Surface = "wallpapers", PlaceFile = "wallpapers-window.json";
    public const string NotOpen = "the Wallpapers window is not open", BadPlace = "a place is x, y, w and h, all numbers";
    static readonly string[] Sides = ["x", "y", "w", "h"];

    readonly ISurfaceControl _surfaces;
    readonly Func<LibraryShelf?> _shelf;
    readonly Func<string> _why;
    readonly SafeFile _files;
    readonly string _file;
    readonly Func<WindowsFollow?>? _follow;

    /// <summary>The open window's own buttons: "close", "minimize" or "maximize". Null while it is not open. It posts to the
    /// window's thread and returns at once.</summary>
    public Action<string>? Buttons { get => Volatile.Read(ref _buttons); set => Volatile.Write(ref _buttons, value); }
    Action<string>? _buttons;

    /// <summary>Opens a web page in his own browser and answers null, or says why it did not open. Null = nothing here can open one.</summary>
    public Func<string, string?>? Browser { get; init; }

    /// <param name="shelf">The library, or null while there is none</param>
    /// <param name="why">Why there is none</param>
    /// <param name="follow">How Windows' own picture follows this one; null while nothing has followed yet</param>
    public WallpaperWindowCommands(ISurfaceControl surfaces, Func<LibraryShelf?> shelf, Func<string> why, SafeFile files, string dataRoot, Func<WindowsFollow?>? follow = null)
    {
        _surfaces = surfaces; _shelf = shelf; _why = why; _files = files; _follow = follow;
        _file = Path.Combine(dataRoot, PlaceFile);
    }

    /// {via}: opens it, or brings the one that is open to the front.
    [Command("wallpaper.open")]
    public async ValueTask<CommandResult> Open(CommandCall call)
    {
        var a = await _surfaces.RunAsync("show", Surface, Word(call.Args, "via") ?? call.Caller).ConfigureAwait(true);
        return a.Ok ? CommandResult.Success() : CommandResult.Fail(a.Said);
    }

    [Command("wallpaper.window")]
    public ValueTask<CommandResult> Window(CommandCall call)
    {
        string? act = Word(call.Args, "action");
        if (Buttons is not { } press) return new(CommandResult.Fail(NotOpen));
        if (act is not ("close" or "minimize" or "maximize")) return new(CommandResult.Fail($"the Wallpapers window has no \"{act}\" control"));
        press(act);
        return new(CommandResult.Success());
    }

    /// {x,y,w,h} after a move or a resize; nothing = the saved place, or none when there is none that can be used.
    [Command("wallpaper.place")]
    public ValueTask<CommandResult> Place(CommandCall call) => new(Task.Run(() => PlaceNow(call.Args.ValueKind == JsonValueKind.Undefined ? default : call.Args)));

    CommandResult PlaceNow(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.EnumerateObject().MoveNext()) return CommandResult.Success(Saved());
        if (Read(a) is not { } r) return CommandResult.Fail(BadPlace);
        string? no = _files.WriteAtomic(_file, Encoding.UTF8.GetBytes(Json(r).ToJsonString()), _file + "." + Environment.ProcessId + ".tmp");
        return no == null ? CommandResult.Success() : CommandResult.Fail("the place was not saved: " + no);
    }

    JsonElement Saved()
    {
        try {
            if (!File.Exists(_file)) return default;
            using var d = JsonDocument.Parse(File.ReadAllBytes(_file));
            return Read(d.RootElement) is { } r ? El(Json(r)) : default;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }

    static double[]? Read(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object) return null;
        var r = new double[4];
        for (int i = 0; i < 4; i++)
            if (a.TryGetProperty(Sides[i], out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out r[i]) && Math.Abs(r[i]) < 100_000) r[i] = Math.Round(r[i]);
            else return null;
        return r;
    }

    static JsonObject Json(double[] r) => new() { [Sides[0]] = r[0], [Sides[1]] = r[1], [Sides[2]] = r[2], [Sides[3]] = r[3] };

    /// What Settings' Background page reads: his own wallpapers, the pick of either kind, and whether it is held still.
    [Command("wallpaper.list")]
    public ValueTask<CommandResult> List(CommandCall call) => new(Task.Run(ListNow));

    CommandResult ListNow()
    {
        if (_shelf() is not { } shelf) return CommandResult.Fail(_why());
        var l = shelf.Read();
        if (!l.Loaded) return CommandResult.Fail("the wallpaper library has not loaded yet");
        var items = new JsonArray();
        foreach (var c in l.Own) items.Add((JsonNode)Card(c));
        return CommandResult.Success(El(new JsonObject {
            ["ok"] = true, ["items"] = items, ["current"] = l.Current is { } now ? Card(now) : null,
            ["presets"] = Photos(l),
            ["playback"] = new JsonObject { ["paused"] = l.State.Paused, ["reason"] = l.State.Reason },
            ["windows"] = _follow?.Invoke() is { } f ? new JsonObject { ["wallpaper"] = Match(f.Wallpaper), ["lock"] = Match(f.LockScreen) } : null,
        }));
    }

    /// The built-in photos, for the gallery on Settings' Background page.
    static JsonObject Photos(WallpaperListing l)
    {
        var items = new JsonArray();
        foreach (var c in l.BuiltIn)
        {
            var o = Card(c);
            o["category"] = c.Category; o["creditUrl"] = c.CreditUrl; o["thumb"] = c.Thumb;
            items.Add((JsonNode)o);
        }
        return new() { ["ok"] = l.BuiltInOk, ["reason"] = l.BuiltInReason, ["note"] = l.BuiltInNote, ["items"] = items };
    }

    /// {id}: one of his or a built-in photo goes on the desktop, and is kept.
    [Command("wallpaper.set")]
    public ValueTask<CommandResult> Set(CommandCall call)
    {
        string? id = Word(call.Args, "id");
        return new(Task.Run(() => string.IsNullOrEmpty(id) ? CommandResult.Fail("that needs a \"id\"") : On(s => s.Set(id))));
    }

    /// {category}: another built-in photo, from that chip or (nothing, or "All") from them all.
    [Command("wallpaper.shuffle")]
    public ValueTask<CommandResult> Shuffle(CommandCall call)
    {
        string? from = Word(call.Args, "category");
        return new(Task.Run(() => On(s => s.Shuffle(string.IsNullOrEmpty(from) || from == WallpaperPresets.All ? null : from))));
    }

    /// {id}: the photo's own page, from Mantle's list and never from the caller. A test run says what would open.
    [Command("wallpaper.creditOpen")]
    public ValueTask<CommandResult> CreditOpen(CommandCall call)
    {
        string? id = Word(call.Args, "id");
        return new(Task.Run(() =>
        {
            if (_shelf() is not { } shelf) return CommandResult.Fail(_why());
            var (url, reason) = shelf.CreditPage(id ?? "");
            if (url == null)
                return shelf.Read().Test && reason.StartsWith("Test run", StringComparison.Ordinal)
                    ? CommandResult.Success(El(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["reason"] = reason })) : CommandResult.Fail(reason);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return CommandResult.Fail("its address is not a web page");
            string? no = Browser is { } open ? open(u.AbsoluteUri) : "nothing here can open a web page";
            return no == null ? CommandResult.Success() : CommandResult.Fail(no);
        }));
    }

    CommandResult On(Func<LibraryShelf, WallpaperAnswer> act)
    {
        if (_shelf() is not { } shelf) return CommandResult.Fail(_why());
        var a = act(shelf);
        return a.Ok ? CommandResult.Success(El(new JsonObject { ["ok"] = true, ["id"] = a.Id, ["title"] = a.Title, ["note"] = a.Reason == "" ? null : "It is on, but the choice was not saved: " + WallpaperPaths.Scrub(a.Reason) })) : CommandResult.Fail(a.Reason);
    }

    /// How Windows' wallpaper or its lock screen stands, in the words of WindowsMatch.cs; null = nothing was tried yet.
    static JsonObject? Match(MatchState s) => s.Text == "" ? null : new() { ["ok"] = s.Ok, ["text"] = s.Text, ["reason"] = WallpaperPaths.Scrub(s.Reason) };

    static JsonObject Card(WallpaperCard c) => new() {
        ["id"] = c.Id, ["title"] = c.Title, ["type"] = c.Type, ["typeLabel"] = c.TypeLabel, ["preset"] = c.Preset, ["selected"] = c.Selected,
        ["credit"] = c.Credit, ["health"] = new JsonObject { ["ok"] = c.Health.Ok, ["reason"] = c.Health.Reason },
    };

    static string? Word(JsonElement a, string name) => a.ValueKind == JsonValueKind.String ? a.GetString()
        : a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static JsonElement El(JsonNode n) { using var d = JsonDocument.Parse(n.ToJsonString()); return d.RootElement.Clone(); }
}
