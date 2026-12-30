using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Files;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Files;

/// <summary>A disk that exists only in the test: which paths are folders or files, and which folders are being watched.</summary>
public sealed class FakeDisk : IFilesDisk
{
    public readonly Dictionary<string, FilesPaths.Kind> Things = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Asked = new();
    public readonly List<W> Watches = new();
    public string? WatchFails;
    /// Holds the answer for this path until the test lets it go (a drive that does not answer).
    public (string Path, TaskCompletionSource Gate)? Slow;

    public sealed class W : IDisposable
    {
        public required string Path; public required Action Changed, Failed; public bool Closed;
        public void Dispose() => Closed = true;
    }
    public FakeDisk Dir(params string[] p) { foreach (string x in p) Things[x] = FilesPaths.Kind.Dir; return this; }
    public FakeDisk File(params string[] p) { foreach (string x in p) Things[x] = FilesPaths.Kind.File; return this; }
    public FilesPaths.Kind Kind(string path)
    {
        lock (Asked) Asked.Add(path);
        if (Slow is { } s && s.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) s.Gate.Task.Wait(TimeSpan.FromSeconds(10));
        return Things.GetValueOrDefault(path, FilesPaths.Kind.Gone);
    }
    public FilesRoom.Answer Fits = FilesRoom.Answer.Fits;
    public int RoomAsked;
    public FilesRoom.Answer Room(IReadOnlyList<(string Src, string To)> items, bool move, System.Threading.CancellationToken stop) { RoomAsked++; return Fits; }
    public FilesBin.Verdict Bin = new(FilesBin.Why.Fits);
    /// What the Bin was asked about; a gate holds the answer (a folder that takes long to look through).
    public readonly List<string[]> BinAsked = new();
    public TaskCompletionSource? BinGate;
    FilesBin.Verdict IFilesDisk.Bin(IReadOnlyList<string> items, System.Threading.CancellationToken stop)
    {
        lock (BinAsked) BinAsked.Add(items.ToArray());
        BinGate?.Task.Wait(TimeSpan.FromSeconds(10));
        return Bin;
    }
    public bool Local(string path) => !path.StartsWith(@"\\", StringComparison.Ordinal);
    public IDisposable Watch(string path, Action changed, Action failed)
    {
        if (WatchFails != null) throw new IOException(WatchFails);
        var w = new W { Path = path, Changed = changed, Failed = failed };
        Watches.Add(w);
        return w;
    }
    public string[] Open => Watches.Where(w => !w.Closed).Select(w => w.Path).ToArray();
}

/// <summary>[Feature("files")] on the feature host's test rig: a fake helper, a fake disk, a clock moved by hand.</summary>
public sealed class FilesRig
{
    public Rig R = null!;
    public FakeDisk Disk = new();
    public MemoryStore Store = null!;
    public readonly List<string> Opened = new();
    /// What would have reached the clipboard and which app would have started where; nothing really does.
    public readonly List<string> Copied = new();
    public readonly List<(string Exe, string Args, string Dir)> Started = new();
    public string? CopyFails, StartFails;
    public string? OpenFails;
    public int Explorers;
    /// The menu helper is played too: no real one is ever started here.
    public readonly FakeMenus Menus = new();
    public bool Admin;
    public Func<bool>? ClipHolds;
    public FilesFeature F => FilesFeature.Current!;
    public ManualTime Time => R.Time;

    public const string Home = @"C:\Home";
    public const string Roots = """{"drives":[{"path":"C:\\","label":"Windows","type":"Fixed"},{"path":"D:\\","label":"","type":"Fixed"},{"path":"Z:\\","label":"Share","type":"Network"}],"known":[{"key":"downloads","path":"C:\\Home\\Downloads"}],"network":[]}""";

    public static void Play(Func<FilesRig, Task> body, bool test = false, bool window = true, Action<FilesRig>? before = null, string? data = null, FilesPaths.Sandbox? sandbox = null,
        IFilesDisk? disk = null) => HostLoop.Run(async (_, time) =>
    {
        FilesFeature.ResetModule();
        var k = new FilesRig { R = new Rig(time, test: test) };
        k.Disk.Dir(@"C:\", Home, Home + @"\Desktop", Home + @"\Downloads", @"C:\Work", @"D:\", @"D:\Pics");
        k.R.HookTakesAll();
        k.R.Platform.Answer("files.roots", Roots).Answer("files.recent", """{"items":[]}""").Answer("files.list", "{}").Answer("files.cancel", """{"cancelled":true}""");
        k.Store = k.R.Stores.Get(@"features\files.json");
        before?.Invoke(k);
        k.R.Platform.Start();
        var h = new FilesFeature.Host(Window: window, Clock: new HostClock(time), DataRoot: data, Home: Home, Disk: disk ?? k.Disk, SysDrive: "C:", Sandbox: sandbox,
            OpenFile: p => { k.Opened.Add(p); return Task.FromResult(k.OpenFails); }, Explorer: () => { k.Explorers++; return null; },
            CopyText: t => { k.Copied.Add(t); return k.CopyFails; }, StartApp: (exe, args, dir) => { k.Started.Add((exe, string.Join(' ', args), dir)); return k.StartFails; },
            Menus: k.Menus.Start, Admin: () => k.Admin, ClipHolds: k.ClipHolds);
        var a = typeof(FilesFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new FilesFeature(h)) });
        await k.R.Host.Installed;
        await k.R.Host.ApplyLiveAsync();
        Assert.Same(k.Store, k.R.Stores.All.Values.Single(s => s.Name.Contains("files", StringComparison.OrdinalIgnoreCase)));     // the store the tests seed is the feature's own
        try { await body(k); } finally { FilesFeature.ResetModule(); }
    });

    public async Task<CommandResult> Call(string verb, JsonObject? args = null) => await R.Bus.CallAsync("files." + verb, args);
    public async Task<CommandResult> From(string win, string verb, JsonObject? args = null) { args ??= new(); args["win"] = win; return await Call(verb, args); }
    /// A window, opened and booted; its key.
    public async Task<string> Window(string? path = null, bool boot = true)
    {
        var r = await Call("open", path == null ? null : new JsonObject { ["path"] = path });
        Assert.True(r.Ok, r.Error);
        string win = r.Result.GetProperty("win").GetString()!;
        Assert.True((await From(win, "shown", new JsonObject { ["ok"] = true })).Ok);
        if (boot) Assert.True((await From(win, "boot")).Ok);
        return win;
    }
    public JsonElement[] Events(string name) => R.Events.Published.Where(e => e.Name == name).Select(e => (JsonElement)e.Payload!).ToArray();
    public JsonElement Last(string name) => Events(name)[^1];
    public int Sent(string verb) => R.Platform.Calls.Count(c => c.Verb == verb);
    public JsonElement LastSent(string verb) => FeatureOptions.Parse(R.Platform.Calls.Last(c => c.Verb == verb).ArgsJson);
    /// Real threads are at work (a disk check): give them up to 3 s.
    public static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 600 && !done(); i++) await Task.Delay(5);
        Assert.True(done(), what);
    }
    public static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;
}
