using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Player;

/// <summary>One entry of the user's half of the registry. Name null = the key's default value; None = REG_NONE (Data is empty).</summary>
public sealed record RegistryWrite(string Key, string? Name, string Data, bool None = false)
{
    // source-generated, so it works under Native AOT; relaxed, so an & or an accent is shown as it is
    static readonly JsonTypeInfo<string> Plain = new OptionJson(new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).String;
    static string Q(string s) => JsonSerializer.Serialize(s, Plain);
    public string Line => $"HKCU\\{Key} {(Name is null ? "(Default)" : Q(Name))} = {(None ? "(none)" : Q(Data))}";
}

/// <summary>The user's half of the registry, as far as Mantle Player needs it. A change answers null for done, else why Windows
/// refused. A question that Windows refuses throws (<see cref="PlayerDefaults.Refused"/> knows which): "could not look" is
/// never taken for "not there". Every real one asks <see cref="PlayerDefaults.MayWrite"/> and
/// <see cref="PlayerDefaults.MayRemoveKey"/> before it changes anything.</summary>
public interface IPlayerRegistry
{
    bool HasKey(string key);
    bool HasValue(string key, string? name);
    /// The value's text; null when it is not there or is not text.
    string? Read(string key, string? name);
    /// No value and no key in it (a key that is not there is empty).
    bool IsEmpty(string key);
    string? Write(RegistryWrite w);
    string? DeleteValue(string key, string? name);
    /// The key and all that is in it.
    string? DeleteKey(string key);
}

/// <summary>What was added, so that Undo takes out that and nothing else. Kept in Electron Mantle's shape
/// (<c>{ keys, values: [{ key, name }], done }</c>), so either Mantle can undo what the other one added.</summary>
public sealed record DefaultsRecord(IReadOnlyList<string> Keys, IReadOnlyList<(string Key, string? Name)> Values, bool Done)
{
    public JsonObject ToJson() => new()
    {
        ["keys"] = new JsonArray(Keys.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray()),
        ["values"] = new JsonArray(Values.Select(v => (JsonNode?)new JsonObject { ["key"] = v.Key, ["name"] = v.Name }).ToArray()),
        ["done"] = Done,
    };

    /// <summary>Null when there is none, or when it is not in a form Mantle knows.</summary>
    public static DefaultsRecord? Of(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var keys = List(e, "keys").Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!).ToArray();
        var values = List(e, "values").Where(v => v.ValueKind == JsonValueKind.Object && Text(v, "key") is not null).Select(v => (Text(v, "key")!, Text(v, "name"))).ToArray();
        return keys.Length + values.Length == 0 ? null : new(keys, values, e.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True);
        static IEnumerable<JsonElement> List(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
        static string? Text(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}

/// <summary>What Windows has now. <paramref name="Current"/>: every entry is there and starts this copy of Mantle.
/// <paramref name="CanUndo"/>: there is something to take out, a set up that did not finish too.</summary>
public sealed record DefaultsState(bool Registered, bool Current, bool CanUndo, string? Note);

/// <summary>What a step did, or would do. Note is what is said under the button.</summary>
public sealed record DefaultsAnswer(bool Ok, string? Note, bool DryRun = false, bool Already = false, IReadOnlyList<string>? Listed = null)
{
    public IReadOnlyList<string> Lines => Listed ?? [];
}

/// <summary>
/// "Use Mantle Player for video and music" (lib/features/_player-assoc.js): the list of entries that puts Mantle Player in
/// Windows' Open with and Default apps lists, and taking them out again. The user picks the default in Windows' own page; the
/// key Windows keeps that choice in (UserChoice) is never named. Every value it writes has Mantle Player's own name, so an
/// entry an earlier Mantle made is known as its own: Set up points it at this copy, Undo takes it out. The real registry is in
/// the app (Surfaces/Player/PlayerRegistry.cs), made in a live run only; everything here works on what it is given.
/// </summary>
public sealed class PlayerDefaults(string exe)
{
    public const string AppName = "Mantle Player", VideoId = "MantlePlayer.Video", AudioId = "MantlePlayer.Audio", Capabilities = @"Software\Mantle\Player\Capabilities",
        Registered = @"Software\RegisteredApplications", SettingsUri = "ms-settings:defaultapps?registeredAppUser=Mantle%20Player",
        NotSetUp = "the default-apps step is not set up in this copy of Mantle", Nothing = "Mantle Player was not added to Windows' list, so there is nothing to take out",
        Unrecorded = "Mantle Player is in Windows' list from an earlier setup this copy did not record",
        OtherCopy = "The entries in Windows' list start another copy of Mantle, or some are missing. Set up points them at this one",
        Unfinished = "The last setup did not finish. Set up again, or take out what it added",
        NotOurs = "Mantle does not change that registry entry";
    const string Classes = @"Software\Classes\", Mantle = @"Software\Mantle", Player = @"Software\Mantle\Player", OpenWith = @"\OpenWithProgids";
    /// The keys that are Mantle Player's own, whoever made them. All that is in them goes with Undo.
    static readonly string[] Own = [Classes + VideoId, Classes + AudioId, Player];
    static readonly string[] AlwaysThere = ["Software", @"Software\Classes"];

    /// The types it plays on every PC; one that needs a decoder Windows may not have (.avi, .wmv) is not claimed.
    public static readonly IReadOnlyList<string> Video = [".mp4", ".m4v", ".mov", ".mkv", ".webm"], Audio = [".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".oga", ".opus", ".weba"];
    public static IReadOnlyList<string> Types { get; } = [.. Video, .. Audio];

    public string Command => $"\"{exe}\" --open=player \"--play=%1\"";

    /// <summary>The writes, in order.</summary>
    public IReadOnlyList<RegistryWrite> Plan()
    {
        string ico = $"\"{exe}\",0";
        var w = new List<RegistryWrite>();
        foreach (var (id, word) in new[] { (VideoId, "Video"), (AudioId, "Music") }) {
            string at = Classes + id;
            w.Add(new(at, null, word + " (Mantle Player)"));
            w.Add(new(at, "FriendlyTypeName", word));
            w.Add(new(at + @"\DefaultIcon", null, ico));
            w.Add(new(at + @"\Application", "ApplicationName", AppName));
            w.Add(new(at + @"\Application", "ApplicationIcon", ico));
            w.Add(new(at + @"\shell\open", "FriendlyAppName", AppName));
            w.Add(new(at + @"\shell\open\command", null, Command));
        }
        w.Add(new(Capabilities, "ApplicationName", AppName));
        w.Add(new(Capabilities, "ApplicationDescription", "Plays your video and music, part of Mantle"));
        w.Add(new(Capabilities, "ApplicationIcon", ico));
        foreach (string e in Types) w.Add(new(Capabilities + @"\FileAssociations", e, IdOf(e)));
        foreach (string e in Types) w.Add(new(Classes + e + @"\OpenWithProgids", IdOf(e), "", None: true));
        w.Add(new(Registered, AppName, Capabilities));
        return w;
        static string IdOf(string e) => Video.Contains(e) ? VideoId : AudioId;
    }

    public DefaultsAnswer WouldUse()
    {
        var w = Plan();
        return new(true, $"Test run: nothing was written. It would add {w.Count} registry entries under HKCU (Mantle Player as an app for {Types.Count} file types), then open Windows' Default apps for you to pick it",
            DryRun: true, Listed: w.Select(x => x.Line).ToArray());
    }

    public DefaultsAnswer WouldUndo(DefaultsRecord? rec = null) => rec is null || Empty(rec) ? new(true, Nothing, DryRun: true)
        : new(true, $"Test run: nothing was removed. It would remove {rec.Values.Count} values and {rec.Keys.Count} keys", DryRun: true);

    static bool Empty(DefaultsRecord r) => r.Keys.Count == 0 && r.Values.Count == 0;

    /// <summary>A question to the registry that Windows refused (the reads throw; the changes answer in words).</summary>
    public static bool Refused(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    static bool OwnKey(string key) => Own.Any(o => Under(key, o));
    static bool TypeKey(string key) => Types.Any(e => key.Equals(Classes + e + OpenWith, StringComparison.OrdinalIgnoreCase));
    static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The only values it may set or delete: those in its own keys, and its own names in the lists it shares with other apps.</summary>
    public static bool MayWrite(string key, string? name) => OwnKey(key) || (Is(key, Registered) && Is(name, AppName)) || (TypeKey(key) && (Is(name, VideoId) || Is(name, AudioId)));

    /// <summary>The only keys it may delete: its own with all that is in them, and an empty one of those it may have had to make.</summary>
    public static bool MayRemoveKey(string key, bool empty) => OwnKey(key) || (empty && (TypeKey(key) || Is(key, Registered) || Is(key, Mantle) || Types.Any(e => Is(key, Classes + e))));

    static bool Has(IPlayerRegistry reg, RegistryWrite w) => reg.HasValue(w.Key, w.Name) && (w.None || reg.Read(w.Key, w.Name) == w.Data);

    /// <summary>
    /// Adds what is missing and points what is there at this copy. <paramref name="keep"/> saves the record, null when done, else
    /// why not. It is called before the first write with everything that is about to be added, so a stop at any moment can still
    /// be undone, and nothing is written when it could not be saved.
    /// </summary>
    public async ValueTask<DefaultsAnswer> UseAsync(IPlayerRegistry reg, DefaultsRecord? before, Func<DefaultsRecord?, ValueTask<string?>> keep)
    {
        var plan = Plan();
        // every question first: one that Windows refuses throws here, before anything is changed
        var todo = plan.Where(w => !Has(reg, w)).Select(w => (Write: w, Was: reg.HasValue(w.Key, w.Name), Old: reg.Read(w.Key, w.Name))).ToArray();
        if (todo.Length == 0 && before is { Done: true }) return new(true, null, Already: true);
        string[] made = todo.SelectMany(t => Chain(t.Write.Key)).Distinct(StringComparer.OrdinalIgnoreCase).Where(k => !reg.HasKey(k)).ToArray();
        // a value in here that an earlier Mantle made is Mantle's own by its name; a key other apps use too is only Mantle's to take out if a Mantle made it
        DefaultsRecord Now(bool done) => new((before?.Keys ?? []).Concat(Own).Concat(made).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), plan.Select(w => (w.Key, w.Name)).ToArray(), done);
        if (await keep(Now(false)).ConfigureAwait(true) is { } unsaved) return new(false, $"what Undo needs could not be saved ({unsaved}), so nothing was added");
        for (int i = 0; i < todo.Length; i++) {
            if (reg.Write(todo[i].Write) is not { } why) continue;
            int left = 0;
            foreach (var (w, was, old) in todo.Take(i + 1).Reverse())
                if (was) { if (old is not null && reg.Read(w.Key, w.Name) != old && reg.Write(w with { Data = old }) is not null) left++; }
                else if (!made.Any(m => Under(w.Key, m) && OwnKey(m)) && reg.DeleteValue(w.Key, w.Name) is not null && reg.HasValue(w.Key, w.Name)) left++;
            left += TakeOut(reg, made);
            // the record goes back to what it was; if even that is not saved, the longer one stays, and Undo copes with entries that are not there
            if (left == 0) await keep(before).ConfigureAwait(true);
            return new(false, $"Mantle Player could not be added to Windows' list: Windows refused a registry entry ({why})" + (left == 0 ? "; what was added was taken out again" : "; and taking it out again failed: " + Left(left)));
        }
        await keep(Now(true)).ConfigureAwait(true);      // if this is not saved, the one from before the writes still names every entry
        return new(true, null);
    }

    /// <summary>Takes out what is Mantle Player's, and the keys the record says a Mantle made for it, as long as no other app has put something in them.</summary>
    public async ValueTask<DefaultsAnswer> UndoAsync(IPlayerRegistry reg, DefaultsRecord? rec, Func<DefaultsRecord?, ValueTask<string?>> keep)
    {
        if (!CanUndo(reg, rec)) return new(true, Nothing);
        int left = 0;
        foreach (var (key, name) in Plan().Select(w => (w.Key, w.Name)).Concat(rec?.Values ?? []).Distinct())
            if (!OwnKey(key) && MayWrite(key, name) && reg.HasValue(key, name) && reg.DeleteValue(key, name) is not null && reg.HasValue(key, name)) left++;
        left += TakeOut(reg, Own.Concat(rec?.Keys ?? []));
        if (left > 0) return new(false, Left(left) + " could not be removed; try Undo again");
        return new(true, await keep(null).ConfigureAwait(true) is { } why ? $"Taken out. Mantle's own note of it could not be cleared ({why})" : null);
    }

    /// Mantle's own keys whole, then the shared ones it made, from the inside out and only when empty. How many stayed.
    static int TakeOut(IPlayerRegistry reg, IEnumerable<string> keys)
    {
        int left = 0;
        var all = keys.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string k in all.Where(k => OwnKey(k) && !all.Any(m => OwnKey(m) && !Is(m, k) && Under(k, m))))       // the rest goes with its top key
            if (reg.HasKey(k) && reg.DeleteKey(k) is not null && reg.HasKey(k)) left++;
        foreach (string k in all.Where(k => !OwnKey(k) && MayRemoveKey(k, empty: true)).OrderByDescending(k => k.Count(c => c == '\\')))
            if (reg.HasKey(k) && reg.IsEmpty(k) && reg.DeleteKey(k) is not null && reg.HasKey(k)) left++;
        return left;
    }

    static string Left(int n) => $"{n} registry {(n == 1 ? "entry" : "entries")}";

    bool CanUndo(IPlayerRegistry reg, DefaultsRecord? rec) => (rec is not null && !Empty(rec)) || Own.Any(reg.HasKey) || Plan().Any(w => !OwnKey(w.Key) && reg.HasValue(w.Key, w.Name));

    public DefaultsState Status(IPlayerRegistry reg, DefaultsRecord? rec)
    {
        bool listed = reg.HasValue(Registered, AppName), current = listed && Plan().All(w => Has(reg, w)), undo = CanUndo(reg, rec);
        return new(listed, current, undo, listed ? (!current ? OtherCopy : rec is null ? Unrecorded : null) : undo ? Unfinished : null);
    }

    static bool Under(string key, string top) => key.Equals(top, StringComparison.OrdinalIgnoreCase) || key.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase);

    /// Every key on the way down, below the ones that are always there.
    internal static IEnumerable<string> Chain(string key)
    {
        string[] parts = key.Split('\\');
        return Enumerable.Range(1, parts.Length).Select(i => string.Join('\\', parts.Take(i))).Where(k => !AlwaysThere.Contains(k));
    }
}
