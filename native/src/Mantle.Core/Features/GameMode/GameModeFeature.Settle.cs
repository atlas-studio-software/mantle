using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.GameMode;

/// <summary>
/// Applying a game's profile and putting it back. One loop, one step at a time: it compares what the game in front asks for
/// with what is set now, and only then calls anything. The value from before is in the restore file BEFORE a write. A write
/// goes through only while the value is still the one just read, and only what is still ours is put back.
/// </summary>
public sealed partial class GameModeFeature
{
    /// A read or a write that failed: when it is tried again, and how often before it waits for the next start.
    public const int RetryMs = 30000, RetryMax = 20;

    /// What one kind came to for the game in front: "set", "already", "left" (the user's own), "failed" or "dry".
    sealed record Shown(GameKind Kind, string Status, string Text);
    sealed record LastWords(long At, string Text, bool Ok);

    GameRestoreFile _file = null!;
    Road _road = null!;
    /// What is changed now, as the restore file holds it.
    List<GameChanged> _items = new();
    readonly Dictionary<string, Shown> _changes = new(StringComparer.Ordinal);
    /// The values settled for this game: another one read later is the user's own.
    readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    /// The game in front and what it asks for, as one word; null = nothing in front.
    string? _sig;
    bool _due, _again, _looping, _stopping, _checked, _holding;
    int _tries;
    readonly Mantle.Core.Logging.SaidOnce _stepFault = new(), _readFault = new();   // both are tried again every 30 s
    string? _fileWhy, _backWhy;
    LastWords? _last;
    IDisposable? _retry;
    Task _settle = Task.CompletedTask;

    GameEntry? Want() => Looks ? _presence.Active : null;
    string Wanted(GameEntry g, GameKind k) => Value(k.PerGame ? g.Exe : GameKinds.EveryGame, k.Key);

    /// Safe to call at any time and as often as you like: with nothing to do it reads and writes nothing.
    Task SettleAsync()
    {
        if (_stopped) return Task.CompletedTask;
        _again = true;
        if (!_looping) _settle = LoopAsync();
        return _settle;
    }

    async Task LoopAsync()
    {
        _looping = true;
        while (_again && !_stopped)
        {
            _again = false;
            try { await StepAsync().ConfigureAwait(true); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (_stepFault.News(PlatformWords.Kind(e))) _ctx.Log($"applying or putting back stopped ({PlatformWords.Kind(e)})");
                _backWhy = "Something went wrong while changing a setting: " + PlatformWords.Why(e);
                Later();
            }
            Push();
        }
        _looping = false;
    }

    async Task StepAsync()
    {
        var game = Want();
        var sig = game is null ? null : string.Join("|", GameKinds.All.Select(k => Wanted(game, k)).Prepend(game.Exe));
        if (sig != _sig) { _sig = sig; _due = true; _tries = 0; _settled.Clear(); _changes.Clear(); }
        if (!_due) return;
        _due = false;
        _retry?.Dispose(); _retry = null;

        var asks = game is null ? new() : GameKinds.All.Select(k => (Kind: k, Value: Wanted(game, k))).Where(x => x.Value != GameKinds.None).ToList();
        if (!_checked && !ReadLeft())
        {
            foreach (var (k, _) in asks) Fail(k, "the values from an earlier game are not put back yet");
            Later();
            return;
        }

        bool ok = true;
        var back = new List<string>();
        _backWhy = null;
        foreach (var item in _items.Where(i => !asks.Any(a => a.Kind.Key == i.Kind)).ToList()) ok &= await PutBackAsync(item, back).ConfigureAwait(true);
        if (back.Count > 0) { _last = new(Now, string.Join(" ", back), _backWhy is null); _ctx.Log(string.Join(" ", back)); }

        foreach (var (k, v) in asks)
        {
            var before = _changes.GetValueOrDefault(k.Key);
            ok &= await ApplyAsync(k, v).ConfigureAwait(true);
            if (_changes.GetValueOrDefault(k.Key) is { } now && now != before)
            {
                _last = new(Now, now.Text, now.Status != "failed");
                _ctx.Log($"{(game!.Builtin ? game.Name : "an added game")} is in front. {now.Text}");
            }
        }
        _stepFault.Worked();
        if (ok) _tries = 0; else Later();
    }

    long Now => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();

    void Later()
    {
        if (_stopping || _tries >= RetryMax) return;
        _tries++;
        _retry?.Dispose();
        _retry = _clock.Later(TimeSpan.FromMilliseconds(RetryMs), () => { _due = true; _ = SettleAsync(); });
    }

    void Fail(GameKind k, string why) => _changes[k.Key] = new(k, "failed", $"{k.Label} was not changed: {why.TrimEnd('.')}.");

    /// <summary>What a crash left. False: the file is there and cannot be opened, so nothing may be written over it.</summary>
    bool ReadLeft()
    {
        if (_dry) { _checked = true; return true; }   // a test run saves nothing and puts nothing back
        var r = _file.Read();
        _fileWhy = r.Unreadable is null ? r.Note is null ? null : Cap(r.Note) + "."
            : r.KeptAs is null ? $"The values from before your last game are not put back yet: {r.Unreadable}. Mantle tries again."
            : $"The values from before your last game could not be read ({r.Unreadable}), so check the power mode in Windows' settings. The file was kept as {System.IO.Path.GetFileName(r.KeptAs)}.";
        if (r.Unreadable is null) _readFault.Worked();
        else if (_readFault.News(r.KeptAs is null ? "open" : "kept")) _ctx.Log($"the restore file could not be read: {(r.KeptAs is null ? "it cannot be opened" : "kept aside")}");
        if (r.Unreadable is not null && r.KeptAs is null) return false;
        _checked = true;
        _items = r.Items.ToList();
        if (_items.Count > 0) _ctx.Log($"{_items.Count} value(s) left from a run that did not end properly");
        return true;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    string? Save() => _dry ? null : _file.Save(_items);

    /// True when it is settled; false: try again later.
    async Task<bool> ApplyAsync(GameKind k, string value)
    {
        GameRead now;
        try { now = await k.Read(_road).ConfigureAwait(true); }
        catch (HelperException e) { Fail(k, e.Message); return false; }
        if (!now.Ok) { Fail(k, now.Reason ?? "Windows did not say what it is now"); return false; }

        var id = new GameChanged(k.Key, now.Slot, "", "").Id;
        var held = _items.FirstOrDefault(i => i.Id == id);
        if (now.Value == value)
        {
            _settled.Add(id);
            if (held is not null) Is(k, held); else _changes[k.Key] = new(k, "already", $"{k.Label}: {k.Say(value)}, as it already was.");
            return true;
        }
        if (_settled.Contains(id))   // it was right and is not any more: the user changed it while playing
        {
            _items.RemoveAll(i => i.Id == id);
            if (Save() is { } w0) _ctx.Log($"the restore file was not updated: {w0}");
            _changes[k.Key] = new(k, "left", $"{k.Label}: {k.Say(now.Value)}, as you set it.");
            return true;
        }
        if (held is not null && held.Set == now.Value && held.Was == value)   // what was there before is what this game wants
        {
            if (!await PutBackAsync(held, new()).ConfigureAwait(true)) { Fail(k, _backWhy ?? "it could not be put back"); return false; }
            _settled.Add(id);
            _changes[k.Key] = new(k, "already", $"{k.Label}: {k.Say(value)}, as it already was.");
            return true;
        }

        var item = new GameChanged(k.Key, now.Slot, held is not null && held.Set == now.Value ? held.Was : now.Value, value);
        var before = _items;
        _items = before.Where(i => i.Id != id).Append(item).ToList();
        if (Save() is { } why) { _items = before; Fail(k, $"the value from before could not be saved first ({why.TrimEnd('.')})"); return false; }

        GameWrite w;
        try { w = await k.Write(_road, item.Slot, value, now.Value).ConfigureAwait(true); }
        catch (HelperException e) { Fail(k, e.Message); return false; }   // it may have arrived: the saved value stays until the next read says
        if (w.Ok && !w.Skipped && w.Sent) { _settled.Add(id); Is(k, item); return true; }
        _items = before;
        if (Save() is { } w1) _ctx.Log($"the restore file was not updated: {w1}");
        if (!w.Sent) { _settled.Add(id); _changes[k.Key] = new(k, "dry", $"{k.Label} would be {k.Say(value)} (test run, nothing sent)."); return true; }
        Fail(k, w.Ok ? "it was being changed at the same moment" : w.Reason ?? "Windows refused it");
        return false;
    }

    void Is(GameKind k, GameChanged item) => _changes[k.Key] = new(k, "set", $"{k.Label}: {k.Say(item.Set)} (was {k.Say(item.Was)}).");

    /// True when nothing of ours is left of it.
    async Task<bool> PutBackAsync(GameChanged item, List<string> said)
    {
        var k = GameKinds.Find(item.Kind)!;
        GameWrite w;
        try { w = await k.Write(_road, item.Slot, item.Was, item.Set).ConfigureAwait(true); }
        catch (HelperException e) { w = new(false, Reason: e.Message); }
        var where = k.Where(item.Slot);
        var name = where.Length > 0 && _items.Count(i => i.Kind == item.Kind) > 1 ? $"{k.Label} ({where})" : k.Label;
        if (!w.Ok)
        {
            _backWhy = $"{name} is not back to {k.Say(item.Was)} yet: {(w.Reason ?? "Windows refused it").TrimEnd('.')}. {(_tries >= RetryMax ? "Mantle puts it back at its next start." : "Mantle tries again.")}";
            if (_tries == 0) _ctx.Log(_backWhy);
            return false;
        }
        _items.Remove(item);
        if (Save() is { } why) _ctx.Log($"the restore file was not updated: {why}");
        said.Add(!w.Skipped || w.Before == item.Was ? $"{name}: {k.Say(item.Was)} again." : $"{name}: left at {k.Say(w.Before ?? "")}, as you set it.");
        return true;
    }

    /// What went wrong and matters now, or null.
    string? Trouble()
    {
        var all = new[] { _backWhy, _fileWhy }.Where(s => s is not null).ToArray();
        return all.Length == 0 ? null : string.Join(" ", all);
    }
}
