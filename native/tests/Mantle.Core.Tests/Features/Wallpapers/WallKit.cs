using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>A made-up wallpaper library in a scratch folder: a clock that only the test moves, timers that only the test fires.</summary>
sealed class WallKit : IDisposable
{
    public static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };
    public readonly TestDir Dir = new("wall");
    public readonly List<string> Log = new();
    public readonly List<(TimeSpan Wait, Action Run)> Timers = new();
    public DateTimeOffset Clock = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
    public readonly SafeFile Safe;
    public readonly WallpaperFiles Files;
    public readonly WallpaperLibrary Lib;

    public WallKit(WriteGate? gate = null)
    {
        Safe = new SafeFile(gate ?? WriteGate.Scratch(Dir.Path));
        Files = new WallpaperFiles(Safe, _ => { });
        Lib = new WallpaperLibrary(LibDir, Files, () => Clock, WallpaperPresets.IsId);
    }

    public string LibDir => Dir.File("library");
    public string Lively => Dir.File("lively");
    public void Later(TimeSpan wait, Action run) => Timers.Add((wait, run));
    public void Fire(TimeSpan wait) { foreach (var t in Timers.Where(t => t.Wait == wait).ToArray()) { Timers.Remove(t); t.Run(); } }

    public string Put(string rel, byte[]? bytes = null)
    {
        string p = Dir.File(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes ?? Jpeg);
        return p;
    }

    /// An item with its files, straight into library.json.
    public void Seed(params (string Id, string Type, string Entry)[] items)
    {
        var a = new JsonArray();
        foreach (var (id, type, entry) in items) {
            Put($@"library\{id}\{entry}");
            a.Add((JsonNode)new JsonObject { ["id"] = id, ["title"] = "Title " + id, ["type"] = type, ["entry"] = entry, ["thumb"] = type is "picture" or "gif" ? entry : null, ["addedAt"] = "2026-03-01T00:00:00.000Z" });
        }
        SeedJson(new JsonObject { ["version"] = 1, ["selected"] = items.Length > 0 ? items[0].Id : null, ["items"] = a, ["removed"] = new JsonArray(), ["lively"] = new JsonObject { ["importedAt"] = "2026-01-01T00:00:00.000Z" } });
    }

    public void SeedJson(JsonNode n) => Dir.Write(@"library\library.json", n.ToJsonString());
    public JsonObject OnDisk() => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(LibDir, "library.json")))!;

    public string Zip(string rel, params (string Name, string Text)[] files) => ZipWith(rel, z => {
        foreach (var (name, text) in files) { using var s = z.CreateEntry(name).Open(); s.Write(Encoding.UTF8.GetBytes(text)); }
    });

    public string ZipWith(string rel, Action<ZipArchive> fill)
    {
        string p = Dir.File(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        using var z = ZipFile.Open(p, ZipArchiveMode.Create);
        fill(z);
        return p;
    }

    /// A folder link (junction), which needs no rights.
    public static void Junction(string at, string target)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{at}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    public string LivelyItem(string folder, string json, params string[] files)
    {
        foreach (var f in files) Put($@"lively\Library\wallpapers\{folder}\{f}");
        Dir.Write($@"lively\Library\wallpapers\{folder}\LivelyInfo.json", json);
        return Dir.File($@"lively\Library\wallpapers\{folder}");
    }

    public static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "assets", "backgrounds", "catalog.json"))) return d.FullName;
        throw new InvalidOperationException("the repo root was not found");
    }

    /// Every file under a folder, to prove nothing was written.
    public static string[] Tree(string dir) => Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToArray() : Array.Empty<string>();

    public void Dispose()
    {
        foreach (var d in Directory.Exists(Dir.Path) ? Directory.GetDirectories(Dir.Path, "*", SearchOption.AllDirectories) : Array.Empty<string>())
            if (Directory.Exists(d) && new DirectoryInfo(d).LinkTarget != null) Directory.Delete(d);
        Dir.Dispose();
    }
}
