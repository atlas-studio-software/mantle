using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;

namespace Mantle.Core.Tests.Features.TaskManager.Kit;

/// <summary>A shell with made-up answers in place of Windows. Nothing here can reach a real process.</summary>
internal sealed class ShellRig
{
    public sealed record Sent(string Verb, JsonObject Args, bool Admin)
    {
        public bool Is(string verb) => Verb == verb;
        public bool Flag(string name) => Args[name]?.GetValueKind() == JsonValueKind.True;
    }

    public readonly List<Sent> Calls = new();
    public readonly Dictionary<string, Func<JsonObject, ValueTask<PlatformReply>>> Own = new(), Admin = new();
    public readonly Dictionary<string, JsonNode> Saved = new();
    public readonly List<string> Log = new();
    public readonly List<(Outside What, string Arg)> Opened = new();
    public string? SaveWhy, OpenWhy;
    /// Mantle Files, for "Open file location": null = this Mantle has none.
    public Func<string, string?>? Files;
    public int MantlePid, Minimized;
    /// Whether that window (or its dialog) is in front, and each time it was asked.
    public Func<string, bool> Front = _ => false;
    public readonly List<string> Looked = new();
    /// What the last shell left for the next one.
    public LastSeen? Kept;
    public Browsed Picked = new((string?)null);
    public ManualTime Time { get; }
    public TaskShell Shell { get; private set; } = null!;

    public ShellRig(ManualTime time)
    {
        Time = time;
        Answer("taskmgr.snapshot", Snap(1000, Proc(10, "notes.exe")));
        Answer("taskmgr.perf", """{"totals":{"disk":3,"net":1}}""");
    }

    public void Answer(string verb, string json) => Own[verb] = _ => new(Ok(json));
    public void AnswerAdmin(string verb, string json) => Admin[verb] = _ => new(Ok(json));
    public void Fail(string verb, string error, PlatformOutcome how = PlatformOutcome.Failed) => Own[verb] = _ => new(PlatformReply.Fail(how, error));
    public static PlatformReply Ok(string json) { using var d = JsonDocument.Parse(json); return PlatformReply.Success(d.RootElement.Clone()); }

    public static string Proc(int pid, string file, long mb = 10, int ppid = 1, long cpu = 0, int windows = 0, long? io = null, bool suspended = false, string? desc = null, string? title = null, int hung = 0, string more = "") =>
        $$"""{"pid":{{pid}},"ppid":{{ppid}},"created":"{{pid * 7}}","file":"{{file}}","path":"C:\\Apps\\{{file}}","desc":{{JsonSerializer.Serialize(desc)}},"session":1,"pws":{{mb * 1048576}},"cpu":{{cpu}},"windows":{{windows}},"hung":{{hung}},"title":{{JsonSerializer.Serialize(title)}},"io":{{io ?? 0}},"suspended":{{(suspended ? "true" : "false")}}{{more}}}""";
    public static string Snap(double t, params string[] procs) =>
        $$"""{"t":{{t}},"cpus":4,"mem":{"used":4,"total":16},"procs":[{{string.Join(",", procs)}}]}""";

    public ShellRig Start(bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null, params (string Id, Func<TaskPage> Make)[] pages)
    {
        ValueTask<PlatformReply> Send(Dictionary<string, Func<JsonObject, ValueTask<PlatformReply>>> to, string verb, JsonObject args, bool isAdmin)
        {
            Calls.Add(new Sent(verb, args, isAdmin));
            return to.TryGetValue(verb, out var f) ? f(args) : new(PlatformReply.Fail(PlatformOutcome.Failed, $"no such verb {verb}"));
        }
        var host = new TaskShellHost((v, a, _) => Send(Own, v, a, false), new HostClock(Time))
        {
            MantlePid = MantlePid, Minimize = () => Minimized++,
            Admin = admin ? (v, a, _) => Send(Admin, v, a, true) : null, SetUpAdmin = setUp, Test = test,
            Load = k => Saved.TryGetValue(k, out var v) ? v.DeepClone() : null,
            Save = (k, v) => { if (SaveWhy is null) Saved[k] = v.DeepClone(); return new(SaveWhy); },
            TakeLast = () => { var l = Kept; Kept = null; return l; }, KeepLast = l => Kept = l,
            Log = Log.Add, Browse = () => new(Picked),
            Open = (w, a) => { Opened.Add((w, a)); return new(OpenWhy); },
            InFiles = Files is null ? null : p => new(Files(p)),
            InFront = h => { Looked.Add(h); return Front(h); },
        };
        Shell = new TaskShell(host, pages.Select(p => new TaskPageSource(p.Id, p.Make)).ToArray());
        return this;
    }

    public int Count(string verb) => Calls.Count(c => c.Verb == verb);
    /// Runs what is waiting, without the clock.
    public Task Settle() => Pass(0);
    public async Task Pass(int ms) { Time.Advance(TimeSpan.FromMilliseconds(ms)); for (var i = 0; i < 12; i++) await Task.Yield(); }

    public const string KeptFront = "Windows kept another window in front";
    public const string NoAnswer = "the sidecar did not answer \"taskview.activate\" within 3s";
    /// A switch the helper refuses in these <paramref name="words"/>. <paramref name="front"/> gets the ms since the first look and
    /// says whether the window (or its dialog) is in front. The answer, and how long it took.
    public async Task<(OpAnswer Said, double Ms)> Refused(string words, Func<double, bool> front, Func<Task<OpAnswer>> go, PlatformOutcome how = PlatformOutcome.Failed)
    {
        Fail("taskview.activate", words, how);
        Looked.Clear();
        DateTimeOffset from = Time.GetUtcNow(), first = default;
        Front = _ =>
        {
            Xunit.Assert.Equal(0, Minimized);   // the task manager is still there while it looks
            if (Looked.Count == 1) first = Time.GetUtcNow();
            return front((Time.GetUtcNow() - first).TotalMilliseconds);
        };
        var asked = go();
        for (var i = 0; i < 100 && !asked.IsCompleted; i++) await Pass(5);
        Xunit.Assert.True(asked.IsCompleted, "the switch never got its answer");
        return (await asked, (Time.GetUtcNow() - from).TotalMilliseconds);
    }
}

internal sealed record Row(string Id, string Name);

/// <summary>A page with a list, a read of its own, and nothing else.</summary>
internal sealed class ListPage : TaskPage
{
    public ListPage(string title, int order) { Title = title; Order = order; }
    public override string Title { get; }
    public override string Icon => "M0 0h1";
    public override int Order { get; }
    public PagePlace Where = PagePlace.Main;
    public override PagePlace Place => Where;
    public readonly Table<Row> List = new(new TableSpec<Row>("t", new[] { new Column<Row>("name", "Name") { Words = r => r.Name } }, r => r.Id)
    { Match = (r, q) => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) });
    public override ITaskTable Table => List;
    public IReadOnlyList<PageRead> Asks = Array.Empty<PageRead>();
    public override IReadOnlyList<PageRead> Reads => Asks;
    public string? Needs;
    public override string? Main => Needs;
    public Func<IReadOnlyList<Row>> Rows = () => new[] { new Row("1", "Contoso Notes"), new Row("2", "Fabrikam Draw") };
    public IReadOnlyList<PageCommand> Buttons = Array.Empty<PageCommand>();
    public override IReadOnlyList<PageCommand> Commands => Buttons;
    public override IReadOnlyList<MenuItem> RowMenu(TableItem row) => new[] { new MenuItem("End task", "end"), new MenuItem("More", "") { Items = new[] { new MenuItem("In", "in") } } };
    public readonly List<string> Did = new();
    public PageArg? Arg;
    public Func<string, OpAnswer> Do = _ => OpAnswer.Yes;
    public int Samples;

    public override void Shown(PageArg? arg) { Did.Add("shown"); Arg = arg; }
    public override void Hidden() => Did.Add("hidden");
    public override void Take(string read, JsonElement result) => Did.Add("take " + read);
    public override void Failed(string read, string why) => Did.Add($"failed {read}: {why}");
    public override void Sampled() { Samples++; List.Update(new[] { new RowGroup<Row>("all", null, Rows()) }); }
    public override ValueTask<OpAnswer> DoAsync(string id, TableItem? row) { Did.Add($"do {id} {row?.Key}".TrimEnd()); return new(Do(id)); }
    public override ValueTask<OpAnswer>? EndTask() { Did.Add("end"); return new(Do("end")); }
    public override bool Press(KeyPress key) => key is { Key: "C", Ctrl: true };
}

/// <summary>A page without a list or a read (Settings, the game page).</summary>
internal sealed class PlainPage : TaskPage
{
    public PlainPage(string title, int order, PagePlace place) { Title = title; Order = order; Place = place; }
    public override string Title { get; }
    public override string Icon => "M0 0h1";
    public override int Order { get; }
    public override PagePlace Place { get; }
    public override string? Main => "";
}
