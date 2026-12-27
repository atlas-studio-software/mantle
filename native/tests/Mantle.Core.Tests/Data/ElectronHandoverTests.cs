using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Xunit;

namespace Mantle.Core.Tests.Data;

/// <summary>
/// What Electron Mantle left in the profile, met by native (docs/parity/ship.md DATA-*): a file that was cut off,
/// an empty one, one written by a newer version, and the files native never reads. All made-up files in a scratch folder.
/// </summary>
public class ElectronHandoverTests
{
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static Stores Open(TestDir d, ListLog? log = null) => new(d.Path, new SafeFile(WriteGate.Scratch(d.Path)), log ?? new ListLog());
    static IEnumerable<DataFileSpec> Written => DataFileSpecs.All.Where(s => !s.NeverWritten);

    static IEnumerable<string> Sources(string sub)
        => Directory.EnumerateFiles(Path.Combine(NativeDir(), "src", sub), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"));

    [Fact]
    public void Every_file_that_is_empty_or_cut_off_is_kept_beside_and_the_next_save_works()
    {
        var bad = new List<string>();
        foreach (var spec in Written)
            foreach (var (what, text) in new[] { ("empty", ""), ("cut off", "{\n  \"a\": {\"b\": [1, 2") , ("zeros", new string('\0', 64)) }) {
                using var d = new TestDir("cut");
                d.Write(spec.Name, text);
                using var stores = Open(d);
                var s = stores.Open(spec.Name);
                string aside = d.File(spec.Name) + ".unreadable";
                if (s.State != ReadState.Corrupt) bad.Add($"{spec.Name} {what}: read as {s.State}");
                if (string.IsNullOrEmpty(s.Reason)) bad.Add($"{spec.Name} {what}: no reason is given");
                if (!s.SetAsync("k", JsonValue.Create(1)).Result.Ok) bad.Add($"{spec.Name} {what}: the next save failed");
                if (!File.Exists(aside) || File.ReadAllText(aside) != text) bad.Add($"{spec.Name} {what}: the damaged file was not kept as it was");
                using var again = Open(d);
                if (!again.Open(spec.Name).TryGet("k", out _)) bad.Add($"{spec.Name} {what}: what was saved after it does not read back");
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Fact]
    public void A_file_written_by_a_newer_version_keeps_its_version_and_everything_native_does_not_know()
    {
        const string newer = "{\"version\":99,\"v\":99,\"schema\":99,\"fromLater\":{\"deep\":[1,{\"x\":null}],\"on\":true},\"list\":[\"a\",\"b\"]}";
        foreach (var spec in Written) {
            using var d = new TestDir("newer");
            d.Write(spec.Name, newer);
            using var stores = Open(d);
            var s = stores.Open(spec.Name);
            Assert.True(s.State == ReadState.Ok, spec.Name + ": " + s.Reason);
            Assert.True(s.SetAsync("k", JsonValue.Create("native")).Result.Ok, spec.Name);
            var o = JsonNode.Parse(File.ReadAllText(d.File(spec.Name)))!.AsObject();
            Assert.Equal("\"native\"", o["k"]!.ToJsonString());
            o.Remove("k");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(newer), o), spec.Name + ": something from the newer version was lost");
            Assert.False(File.Exists(d.File(spec.Name) + ".unreadable"), spec.Name + ": a newer file was set aside as damaged");
        }
    }

    [Fact]
    public void The_updates_file_keeps_Electrons_cache_and_later_choice_when_native_changes_a_switch()
    {
        using var d = new TestDir("updates");
        d.Write(@"features\updates.json", "{\n  \"cache\": {\n    \"etag\": \"W/\\\"abc\\\"\",\n    \"release\": {\n      \"tag\": \"v9.9.9\"\n    }\n  },\n  \"laterTag\": \"v9.9.9\",\n  \"laterUntil\": 1700000000000\n}");
        using var stores = Open(d);
        var s = stores.Open(@"features\updates.json");
        Assert.True(s.SetAsync("notify", JsonValue.Create(false)).Result.Ok);
        using var j = JsonDocument.Parse(File.ReadAllText(d.File(@"features\updates.json")));
        Assert.Equal("W/\"abc\"", j.RootElement.GetProperty("cache").GetProperty("etag").GetString());
        Assert.Equal("v9.9.9", j.RootElement.GetProperty("cache").GetProperty("release").GetProperty("tag").GetString());
        Assert.Equal("v9.9.9", j.RootElement.GetProperty("laterTag").GetString());
        Assert.Equal(1700000000000, j.RootElement.GetProperty("laterUntil").GetInt64());
    }

    /// The clone updater's state files: a stale "pending" of Electron's must never start anything in native. No source
    /// file names one, and no store may open one, so nothing can read it.
    [Fact]
    public void Electrons_updater_files_are_never_opened_by_native()
    {
        string[] names = { "update-pending.json", "update-done.json", "update-failed.json", "update-failed-release.json", "update-watch.js" };
        foreach (var n in names.Where(n => n.EndsWith(".json", StringComparison.Ordinal))) Assert.Null(DataFileSpecs.For(n));
        var hits = new[] { "Mantle.Core", "Mantle.App" }.SelectMany(Sources)
            .Where(f => { string t = File.ReadAllText(f); return names.Any(n => t.Contains(n, StringComparison.OrdinalIgnoreCase)); })
            .Select(Path.GetFileName).ToList();
        Assert.True(hits.Count == 0, "names an Electron updater file: " + string.Join(", ", hits));
    }

    /// Nothing in native removes, or writes into, the stores that belong to Chromium. `Local State` is read (it holds the
    /// key the Google sign-in was saved with), `Local Storage` is only looked for.
    [Fact]
    public void The_Chromium_folders_are_never_written_or_removed()
    {
        string[] chromium = { "\"Local State\"", "\"Local Storage\"", "\"IndexedDB\"", "\"Preferences\"" };
        string[] changes = { "File.Write", "File.Delete", "File.Move", "Directory.Delete", "SafeFile", "File.Create" };
        var bad = new List<string>();
        foreach (var f in new[] { "Mantle.Core", "Mantle.App" }.SelectMany(Sources))
            foreach (var line in File.ReadLines(f))
                if (chromium.Any(line.Contains) && changes.Any(line.Contains)) bad.Add(Path.GetFileName(f) + ": " + line.Trim());
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
