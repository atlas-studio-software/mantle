using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>What the last action on a piece came to: applied, already, off or error, with a reason in words.</summary>
public sealed record RamNote(string State, string? Reason);

/// <summary>A switch piece as it is now (the page's row), read fresh.</summary>
public sealed record RamRow(string Id, string Kind, bool Wanted, bool MantleChanged, string? Since, bool KeptForSignOut, string? State, string? Reason);

public sealed record RamUndone(bool Ok, IReadOnlyDictionary<string, RamNote> Out, string? Reason);

/// <summary>
/// The record / apply / undo engine (lib/features/_ramreclaim-core.js createReclaim). Rules:
/// the undo record is written BEFORE the registry; a piece with a record is never recorded again (the value there is
/// Mantle's, not Windows' original); a value Windows already had off is not recorded and not undone; an undo writes only while
/// the value is still Mantle's; every write is read back; a record outside the fixed table is never acted on.
/// Every action is synchronous under one lock, so two can never interleave.
/// </summary>
public sealed class RamReclaimEngine
{
    readonly IRamRegistry _reg;
    readonly IRamJournal _journal;
    readonly bool _dry;
    readonly Action<string> _log;
    readonly Func<DateTimeOffset> _now;
    readonly Dictionary<string, RamNote> _notes = new(StringComparer.Ordinal);
    readonly object _one = new();

    const string Unknown = "an undo record Mantle does not recognise was left alone";
    const string NotKept = "Windows did not keep the change";

    /// <param name="dry">a test run: its records carry dryRun, so a live Mantle and the undo script never write Windows for them</param>
    public RamReclaimEngine(IRamRegistry reg, IRamJournal journal, bool dry, Action<string>? log = null, Func<DateTimeOffset>? now = null)
    { _reg = reg; _journal = journal; _dry = dry; _log = log ?? (_ => { }); _now = now ?? (() => DateTimeOffset.UtcNow); }

    public RamNote? NoteOf(string id) { lock (_one) return _notes.GetValueOrDefault(id); }

    RamNote Note(string id, string state, string? reason = null) => _notes[id] = new(state, reason);
    string Stamp() => _now().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    RamValue Read(RamPiece p) => _reg.Read(p.Hive, p.Key, p.Name);
    string? Write(RamPiece p) => _reg.Write(p.Hive, p.Key, p.Name, p.Type, p.Target);
    void TrySave(JsonObject j) { try { _journal.Save(j); } catch (Exception) { /* only a note, or a stale entry whose undo is a no-op */ } }

    /// Turn one piece off (set Windows' value to the piece's target), recording first.
    RamNote Ensure(RamPiece p)
    {
        JsonObject j;
        try { j = _journal.Load(); }
        catch (Exception e) { return Note(p.Id, "error", $"Mantle could not read its undo record, so it changed nothing ({RamWords.Of(e)})"); }
        var entry = j[p.Id] as JsonObject;
        if (entry != null && RamJournal.True(entry, "dryRun") && !_dry) { j.Remove(p.Id); entry = null; }   // a test run's record: nothing was changed
        // a record under this id for some other value: writing would leave Windows' original unrecorded
        if (entry != null && !RamPieces.Is(p, entry)) { _log($"{p.Id}: {Unknown}"); return Note(p.Id, "error", $"{Unknown}, so Mantle changed nothing"); }
        var cur = Read(p);
        if (!cur.Ok) return Note(p.Id, "error", cur.Error);
        if (entry != null)
        {
            if (cur.Holds(p.Target))
            {
                if (entry["keptForSignOut"] != null && Mine(entry)) { entry.Remove("keptForSignOut"); TrySave(j); }
                return Note(p.Id, "applied");
            }
            if (Write(p) is { } no) return Note(p.Id, "error", no);
            if (!Read(p).Holds(p.Target)) return Note(p.Id, "error", NotKept);
            _log($"{p.Id}: Windows had put it back; turned off again");
            return Note(p.Id, "applied", "Windows had turned this back on; Mantle turned it off again");
        }
        if (cur.Holds(p.Target)) return Note(p.Id, "already");   // nothing to change, nothing recorded
        // not a number: the record could not give it back, so it is not touched
        if (cur.Exists && cur.Data == null) return Note(p.Id, "error", "Windows keeps this in a form Mantle could not put back, so it changed nothing");
        var fresh = new JsonObject
        {
            ["hive"] = p.Hive, ["key"] = p.Key, ["name"] = p.Name, ["type"] = p.Type,
            ["existed"] = cur.Exists, ["data"] = cur.Exists ? JsonValue.Create(cur.Data!.Value) : null, ["target"] = p.Target, ["at"] = Stamp(),
        };
        if (_dry) fresh["dryRun"] = true;
        j[p.Id] = fresh;
        try { _journal.Save(j); }
        catch (Exception e) { return Note(p.Id, "error", $"Mantle could not write its undo record, so it changed nothing ({RamWords.Of(e)})"); }
        var refused = Write(p);
        var back = Read(p);
        if (refused == null && back.Holds(p.Target)) { _log($"{p.Id}: turned off (was {(cur.Exists ? cur.Data : "not set")})"); return Note(p.Id, "applied"); }
        // it did not take: if Windows still has the original, the record goes too; otherwise it stays for the undo
        if (back.Ok && (cur.Exists ? back.Holds(cur.Data) : !back.Exists)) { j.Remove(p.Id); TrySave(j); }
        return Note(p.Id, "error", refused ?? NotKept);
    }

    /// A test run changes only its own records, never one a live Mantle made.
    bool Mine(JsonObject e) => !_dry || RamJournal.True(e, "dryRun");

    /// Put one record back.
    RamNote UndoEntry(string id, JsonObject j)
    {
        if (j[id] is not JsonObject e || !RamPieces.Allowed(e)) { _log($"{id}: {Unknown}"); return Note(id, "error", Unknown); }
        if (RamJournal.True(e, "dryRun") && !_dry) return Drop(id, j, null);   // a test run's record: nothing to put back
        if (!Mine(e)) return Note(id, "off", "This is a test run, so the real undo record was left alone");
        string hive = RamJournal.Str(e, "hive")!, key = RamJournal.Str(e, "key")!, name = RamJournal.Str(e, "name")!;
        bool existed = RamJournal.True(e, "existed");
        uint? data = RamJournal.Num(e, "data");
        var cur = _reg.Read(hive, key, name);
        if (!cur.Ok) return Note(id, "error", "could not be put back: " + cur.Error);
        bool Original(RamValue v) => v.Ok && (existed ? v.Holds(data) : !v.Exists);
        if (cur.Holds(RamJournal.Num(e, "target")))
        {
            if (existed && data == null) return Note(id, "error", "could not be put back: the undo record does not say what it was");
            var no = existed ? _reg.Write(hive, key, name, RamPieces.Dword, data!.Value) : _reg.Remove(hive, key, name);
            if (no != null) return Note(id, "error", "could not be put back: " + no);
            if (!Original(_reg.Read(hive, key, name))) return Note(id, "error", "could not be put back: " + NotKept);
            _log($"{id}: put back");
            return Drop(id, j, null);
        }
        if (Original(cur)) return Drop(id, j, null);
        _log($"{id}: changed outside Mantle; left as it is");
        return Drop(id, j, "Changed outside Mantle since, so Mantle left it as it is");
    }

    /// Windows is as it should be; the record goes last, so a crash before this only makes the next undo a no-op.
    RamNote Drop(string id, JsonObject j, string? reason)
    {
        var kept = j[id]!.DeepClone();
        j.Remove(id);
        try { _journal.Save(j); }
        catch (Exception e) { j[id] = kept; return Note(id, "error", $"it is put back, but Mantle could not clear its undo record ({RamWords.Of(e)})"); }
        return Note(id, "off", reason);
    }

    RamNote Undo(string id)
    {
        JsonObject j;
        try { j = _journal.Load(); }
        catch (Exception e) { return Note(id, "error", $"Mantle could not read its undo record ({RamWords.Of(e)})"); }
        if (j[id] == null) return _notes.GetValueOrDefault(id) is { State: "already" } n ? n : Note(id, "off");
        return UndoEntry(id, j);
    }

    /// <summary>Make Windows match <paramref name="wanted"/> (switch ids; empty = put everything back).</summary>
    public IReadOnlyDictionary<string, RamNote> Sync(IReadOnlySet<string> wanted)
    {
        lock (_one)
        {
            var res = new Dictionary<string, RamNote>(StringComparer.Ordinal);
            foreach (var p in RamPieces.Switches) res[p.Id] = wanted.Contains(p.Id) ? Ensure(p) : Undo(p.Id);
            // records for pieces no longer in the table: put back too (the allowlist permitting)
            JsonObject j;
            try { j = _journal.Load(); } catch (Exception) { return res; }
            foreach (var id in j.Select(kv => kv.Key).ToArray())
            {
                if (RamPieces.ById(id) != null) continue;
                if (RamPieces.Allowed(j[id] as JsonObject)) res[id] = UndoEntry(id, j);
                else _log($"{id}: {Unknown}");
            }
            return res;
        }
    }

    public RamNote Set(string id, bool on)
    {
        lock (_one)
        {
            if (RamPieces.ById(id) is not { IsSwitch: true } p) return Note(id, "error", "Mantle cannot switch that piece");
            return on ? Ensure(p) : Undo(id);
        }
    }

    /// <summary>Every road out. <paramref name="keepSignOut"/> (Windows is ending the session): the sign-in pieces stay off,
    /// marked, because the next sign-in is the only moment they save memory; every other road still puts them back.</summary>
    public RamUndone UndoAll(bool keepSignOut)
    {
        lock (_one)
        {
            var res = new Dictionary<string, RamNote>(StringComparer.Ordinal);
            JsonObject j;
            try { j = _journal.Load(); }
            catch (Exception e) { _log("the undo record could not be read: " + RamWords.Of(e)); return new(false, res, "Mantle could not read its undo record (" + RamWords.Of(e) + ")"); }
            foreach (var id in j.Select(kv => kv.Key).ToArray())
            {
                if (j[id] is not JsonObject e || !RamPieces.Allowed(e)) { _log($"{id}: {Unknown}"); continue; }
                if (keepSignOut && RamPieces.ById(id) is { KeepAcrossSignOut: true } && RamJournal.True(e, "dryRun") == _dry)
                {
                    e["keptForSignOut"] = Stamp();
                    TrySave(j);
                    res[id] = Note(id, "applied", "Kept off through the sign-out so Windows skips it at sign-in");
                    continue;
                }
                res[id] = UndoEntry(id, j);
            }
            var bad = res.Values.FirstOrDefault(n => n.State == "error");
            return new(bad == null, res, bad?.Reason);
        }
    }

    /// <summary>What the page shows, read fresh; no writes.</summary>
    public (IReadOnlyList<RamRow> Rows, string? JournalError) Status(IReadOnlySet<string> wanted, bool enabled)
    {
        lock (_one)
        {
            JsonObject j = new();
            string? jErr = null;
            try { j = _journal.Load(); } catch (Exception e) { jErr = RamWords.Of(e); }
            return (RamPieces.All.Select(p => p.IsSwitch ? Row(p, j[p.Id] as JsonObject, wanted.Contains(p.Id), enabled)
                : new RamRow(p.Id, p.Kind, false, false, null, false, null, null)).ToArray(), jErr);
        }
    }

    RamRow Row(RamPiece p, JsonObject? entry, bool wanted, bool enabled)
    {
        var cur = Read(p);
        var n = _notes.GetValueOrDefault(p.Id);
        bool off = cur.Holds(p.Target);
        var (state, reason) =
            !cur.Ok ? ("error", cur.Error)
            : n is { State: "error" } && wanted && !off ? ("error", n.Reason)
            : entry != null && !off ? ("drift", "Windows turned this back on. Mantle turns it off again at its next start, or switch it off and on here")
            : off ? (entry != null ? "applied" : "already", n is { State: "applied" } ? n.Reason : null)
            : wanted && !enabled ? ("paused", null)
            : ("off", n is { State: "off" } ? n.Reason : null);
        return new(p.Id, p.Kind, wanted, entry != null, entry == null ? null : RamJournal.Str(entry, "at"), entry?["keptForSignOut"] != null, state, reason);
    }
}
