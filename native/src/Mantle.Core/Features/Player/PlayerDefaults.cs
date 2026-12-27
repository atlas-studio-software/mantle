using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Mantle.Core.Features.Player;

/// <summary>One entry of the user's half of the registry. Name null = the key's default value; None = REG_NONE (Data is empty).</summary>
public sealed record RegistryWrite(string Key, string? Name, string Data, bool None = false)
{
    // source-generated, so it works under Native AOT; relaxed, so an & or an accent is shown as it is
    static readonly JsonTypeInfo<string> Plain = new OptionJson(new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).String;
    static string Q(string s) => JsonSerializer.Serialize(s, Plain);
    public string Line => $"HKCU\\{Key} {(Name is null ? "(Default)" : Q(Name))} = {(None ? "(none)" : Q(Data))}";
}

/// <summary>The user's half of the registry, as far as Mantle Player needs it. An answer is null for done, else why Windows refused.</summary>
public interface IPlayerRegistry
{
    bool HasKey(string key);
    bool HasValue(string key, string? name);
    string? Write(RegistryWrite w);
    string? DeleteValue(string key, string? name);
    string? DeleteKey(string key);
}

/// <summary>What was added, so that Undo takes out that and nothing else.</summary>
public sealed record DefaultsRecord(IReadOnlyList<string> Keys, IReadOnlyList<(string Key, string? Name)> Values, bool Done);

/// <summary>What a step did, or would do. Note is what is said under the button.</summary>
public sealed record DefaultsAnswer(bool Ok, string? Note, bool DryRun = false, bool Already = false, IReadOnlyList<string>? Listed = null)
{
    public IReadOnlyList<string> Lines => Listed ?? [];
}

/// <summary>
/// "Use Mantle Player for video and music" (lib/features/_player-assoc.js): the list of entries that puts Mantle Player in
/// Windows' Open with and Default apps lists, and taking them out again. The user picks the default in Windows' own page; the
/// key Windows keeps that choice in (UserChoice) is never named. The native build ships the preview only: there is no
/// <see cref="IPlayerRegistry"/> in the app, so nothing here can reach the real registry.
/// </summary>
public sealed class PlayerDefaults(string exe)
{
    public const string AppName = "Mantle Player", VideoId = "MantlePlayer.Video", AudioId = "MantlePlayer.Audio", Capabilities = @"Software\Mantle\Player\Capabilities",
        Registered = @"Software\RegisteredApplications", SettingsUri = "ms-settings:defaultapps?registeredAppUser=Mantle%20Player",
        NotSetUp = "the default-apps step is not set up in this copy of Mantle", Nothing = "Mantle Player was not added to Windows' list, so there is nothing to take out",
        Unrecorded = "Mantle Player is in Windows' list from an earlier setup this copy did not record";
    const string Classes = @"Software\Classes\";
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

    /// <summary>Adds it. <paramref name="keep"/> is called after every write, so a crash midway can still be undone.</summary>
    public DefaultsAnswer Use(IPlayerRegistry reg, DefaultsRecord? before, Action<DefaultsRecord?> keep)
    {
        if (before is { Done: true }) return new(true, null, Already: true);
        var keys = new List<string>();
        var values = new List<(string, string?)>();
        DefaultsRecord Now(bool done) => new(keys.ToArray(), values.ToArray(), done);
        foreach (var w in Plan()) {
            foreach (string k in Chain(w.Key)) if (!keys.Contains(k) && !reg.HasKey(k)) keys.Add(k);
            if (!reg.HasValue(w.Key, w.Name)) values.Add((w.Key, w.Name));
            if (reg.Write(w) is { } why) {
                var back = Undo(reg, Now(false), keep);
                return new(false, $"Mantle Player could not be added to Windows' list: Windows refused a registry entry ({why})" + (back.Ok ? "; what was added was taken out again" : "; and taking it out again failed: " + back.Note));
            }
            keep(Now(false));
        }
        keep(Now(true));
        return new(true, null);
    }

    /// <summary>Takes out what the record names, and nothing that was there before.</summary>
    public static DefaultsAnswer Undo(IPlayerRegistry reg, DefaultsRecord? rec, Action<DefaultsRecord?> keep)
    {
        if (rec is null || Empty(rec)) return new(true, Nothing);
        int left = 0;
        foreach (var (key, name) in rec.Values.Reverse())
            if (!rec.Keys.Any(m => Under(key, m)) && reg.DeleteValue(key, name) is not null && reg.HasValue(key, name)) left++;
        foreach (string k in rec.Keys.Where(k => !rec.Keys.Any(m => m != k && Under(k, m))))      // its own top keys; the rest goes with them
            if (reg.DeleteKey(k) is not null && reg.HasKey(k)) left++;
        keep(left > 0 ? rec : null);
        return left == 0 ? new(true, null) : new(false, $"{left} registry {(left == 1 ? "entry" : "entries")} could not be removed; try Undo again");
    }

    public static (bool Registered, string? Note) Status(IPlayerRegistry reg, DefaultsRecord? rec) =>
        !reg.HasValue(Registered, AppName) ? (false, null) : (true, rec is { Done: true } ? null : Unrecorded);

    static bool Under(string key, string top) => key.Equals(top, StringComparison.OrdinalIgnoreCase) || key.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase);

    /// Every key on the way down, below the ones that are always there.
    internal static IEnumerable<string> Chain(string key)
    {
        string[] parts = key.Split('\\');
        return Enumerable.Range(1, parts.Length).Select(i => string.Join('\\', parts.Take(i))).Where(k => !AlwaysThere.Contains(k));
    }
}
