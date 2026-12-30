using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings;

/// <summary>A made-up PC from a JSON file, for tests of the REAL settings pages: what each read answers, and what each change
/// answers and turns into. <c>{"answers":{"usb.get":{..}},"changes":{"usb.set":{"answer":{..},"then":{"usb.get":{..}}}}}</c>;
/// "then" is merged into the answers (RFC 7396: an object goes in key by key, anything else takes the old one's place).
/// A change asked for more than once may have a list: the first ask takes the first, and the last one stays.
/// A verb, a change or an administrator action it has no answer for fails with that as its reason and goes nowhere else, so
/// nothing of the PC below is read or changed. Only a Mantle command it does not know goes on to the road under it.
/// Used by the window's own tests (<see cref="SettingsTestPages.Road"/>) and by Core tests over the same files.</summary>
public sealed class SettingsTestMachine : ISettingsRoad
{
    /// The file, in a test run with the made-up pages.
    public const string Env = "MANTLE_SETTINGS_TEST_MACHINE";
    /// Beside the file: a line <c>name {args}</c> for each change that was asked for.
    public const string Asked = ".asked";

    readonly JsonObject _answers, _changes;
    readonly ISettingsRoad? _under;
    readonly Action<string>? _asked;
    readonly Action<string, int>? _waits;
    readonly string? _broken;

    public SettingsTestMachine(string json, ISettingsRoad? under = null, Action<string>? asked = null, Action<string, int>? waits = null)
    {
        _under = under; _asked = asked; _waits = waits;
        _answers = new(); _changes = new();
        try
        {
            var all = JsonNode.Parse(json)!.AsObject();
            _answers = all["answers"]!.DeepClone().AsObject();
            _changes = (all["changes"]?.DeepClone() ?? new JsonObject()).AsObject();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException) { _broken = "the made-up machine can not be read: " + Mantle.Core.Platform.PlatformWords.Kind(e); }
    }

    /// The road itself, or the made-up PC over it when <see cref="Env"/> names a file.
    internal static ISettingsRoad Over(ISettingsRoad road)
    {
        if (Environment.GetEnvironmentVariable(Env) is not { Length: > 0 } file) return road;
        string json;
        try { json = File.ReadAllText(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { json = "no file"; }
        return new SettingsTestMachine(json, road, line => File.AppendAllText(file + Asked, line + "\n"));
    }

    /// A test run asks for no "dry" answers here: nothing below is reached, so the real way through each page is the one to test.
    public bool Test => false;

    static Reading Read(JsonNode? body)
    {
        var o = body is JsonObject b ? (JsonObject)b.DeepClone() : new JsonObject();
        if (!o.ContainsKey("ok")) o["ok"] = true;
        using var d = JsonDocument.Parse(o.ToJsonString());
        return Reading.Of(d.RootElement);
    }
    Reading No(string name) => Reading.Fail(_broken ?? "the made-up machine has no answer for " + name);

    /// What a change does: the one written for exactly these arguments ("usb.set {..}"), else the one for the name.
    JsonNode? Change(string name, JsonObject? args) => _changes[name + " " + (args?.ToJsonString() ?? "{}")] ?? _changes[name];

    Reading? Known(string name, JsonObject? args)
    {
        var next = Change(name, args);
        if (next is JsonArray { Count: > 0 } turns) { next = turns[0]; if (turns.Count > 1) turns.RemoveAt(0); }
        if (next is JsonObject change)
        {
            _asked?.Invoke(name + " " + (args?.ToJsonString() ?? "{}"));
            if (change["then"] is JsonObject then) Merge(_answers, then);
            return Read(change["answer"]);
        }
        return _answers.TryGetPropertyValue(name, out var a) ? Read(a) : null;
    }

    static void Merge(JsonObject into, JsonObject patch)
    {
        foreach (var (k, v) in patch)
        {
            if (v is null) into.Remove(k);
            else if (v is JsonObject p && into[k] is JsonObject o) Merge(o, p);
            else into[k] = v.DeepClone();
        }
    }

    public Task<Reading> VerbAsync(string verb, JsonObject? args, int timeoutMs) { _waits?.Invoke(verb, timeoutMs); return Task.FromResult(Known(verb, args) ?? No(verb)); }
    public Task<Reading> ChangeAsync(string verb, JsonObject args, int timeoutMs)
    {
        if (timeoutMs > 0) _waits?.Invoke(verb, timeoutMs);
        if (Change(verb, args) == null) _asked?.Invoke(verb + " " + args.ToJsonString());    // asked for, and refused
        return Task.FromResult(Known(verb, args) ?? No(verb));
    }
    public Task<Reading> ElevateAsync(string action, JsonObject args, string section) => ChangeAsync(action, args, 0);
    public Task<Reading> CommandAsync(string command, JsonObject? args)
        => Known(command, args) is { } r ? Task.FromResult(r) : _under == null || _broken != null ? Task.FromResult(No(command)) : _under.CommandAsync(command, args);

    public Reading Prefs(string section) => _under?.Prefs(section) ?? Read(null);
    public Task<Answer> SetPrefAsync(string section, string key, Val value) => _under?.SetPrefAsync(section, key, value) ?? Task.FromResult(Answer.No("the made-up machine keeps no choices"));
    /// What the PC below reports (its battery, its network) is not this machine's: only Mantle's own news goes through.
    public IDisposable On(string ev, Action<Reading> push) => _under != null && ev == "settings.changed" ? _under.On(ev, push) : new Nothing();
    public IDisposable HoldQs() => new Nothing();
    sealed class Nothing : IDisposable { public void Dispose() { } }
}
