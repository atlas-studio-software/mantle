using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.RamReclaim;

namespace Mantle.Core.Tests.Features.RamReclaim;

/// <summary>A registry in memory. No test here reads or writes Windows' own.</summary>
public sealed class FakeRam : IRamRegistry
{
    public readonly Dictionary<string, uint?> Vals = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Writes = new();
    public int Reads;
    public Action? OnWrite;
    public string? ReadFails, WriteFails;

    public static string K(string hive, string key, string name) => $"{hive}\\{key}|{name}";
    public static string K(string id) { var p = RamPieces.ById(id)!; return K(p.Hive, p.Key, p.Name); }
    public uint? this[string id] { get => Vals.GetValueOrDefault(K(id)); set => Vals[K(id)] = value; }
    public bool Has(string id) => Vals.ContainsKey(K(id));

    public RamValue Read(string hive, string key, string name)
    {
        Reads++;
        return ReadFails != null ? RamValue.Fail(ReadFails) : Vals.TryGetValue(K(hive, key, name), out var v) ? new(true, v) : RamValue.None;
    }
    public string? Write(string hive, string key, string name, string type, uint data)
    {
        OnWrite?.Invoke();
        if (WriteFails != null) return WriteFails;
        Writes.Add(K(hive, key, name)); Vals[K(hive, key, name)] = data; return null;
    }
    public string? Remove(string hive, string key, string name)
    {
        OnWrite?.Invoke();
        if (WriteFails != null) return WriteFails;
        Writes.Add(K(hive, key, name)); Vals.Remove(K(hive, key, name)); return null;
    }
}

/// <summary>A folder with the journal in it, and engines over the same registry.</summary>
public sealed class RamBench : IDisposable
{
    public const string W = "widgets-prelaunch", S = "search-highlights", L = "lockscreen-widgets", File = @"features\ramreclaim-journal.json";
    public readonly TestDir Dir = new("ram");
    public readonly FakeRam Reg = new();
    public readonly List<string> Log = new();
    public readonly RamJournal Journal;
    public RamBench() { Journal = new(Dir.Path, new SafeFile(WriteGate.Scratch(Dir.Path))); }

    public RamReclaimEngine Engine(bool dry = false, IRamRegistry? reg = null, IRamJournal? journal = null, Func<string?>? mayChange = null) =>
        new(new RamGuard(reg ?? Reg, mayChange), journal ?? Journal, dry, Log.Add, () => new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero));
    public JsonObject Entries => Journal.Load();
    public JsonObject? Entry(string id) => Entries[id] as JsonObject;
    public static HashSet<string> Set(params string[] ids) => ids.ToHashSet();
    public static HashSet<string> Both => Set(W, S);
    public static uint? DataOf(JsonObject? e) => RamJournal.Num(e!, "data");
    public void Dispose() => Dir.Dispose();

    /// What Electron Mantle writes: JSON.stringify(j, null, 1).
    public static string Electron(string extra = "") => """
{
 "v": 1,
 "entries": {
  "widgets-prelaunch": {
   "hive": "HKCU",
   "key": "Software\\Microsoft\\Windows\\CurrentVersion\\Dsh",
   "name": "IsPrelaunchEnabled",
   "type": "REG_DWORD",
   "existed": true,
   "data": 1,
   "target": 0,
   "at": "2026-11-07T12:00:00.000Z"@
  },
  "search-highlights": {
   "hive": "HKCU",
   "key": "Software\\Microsoft\\Windows\\CurrentVersion\\SearchSettings",
   "name": "IsDynamicSearchBoxEnabled",
   "type": "REG_DWORD",
   "existed": false,
   "data": null,
   "target": 0,
   "at": "2026-11-07T12:00:00.000Z"@
  }
 }
}
""".ReplaceLineEndings("\n").Replace("@", extra);
}
