using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// <summary>The Details page in a shell with a made-up PC: two apps, one that hangs, one of another user, a Windows host
/// process and System itself.</summary>
internal static class DetailsRig
{
    public const string Pad = "10|70", Draw = "20|140", MadeUp = "60|420", Other = "30|210", Host = "50|350", Sys = "4|28";
    public const string Full = """
        {"status":"Running","user":"alex","userFull":"PC\\alex","sessionId":1,"cpuTime100ns":10000000,"cycles":123456789,
         "ws":1024000,"wsPeak":2048000,"privateWs":614400,"sharedWs":409600,"commit":716800,"pagedPool":102400,"npPool":10240,"pageFaults":1500,
         "basePriority":"Normal","handles":20,"threads":3,"userObjects":5,"gdiObjects":6,"ioReads":7,"ioWrites":8,"ioOther":9,
         "ioReadBytes":70000,"ioWriteBytes":80000,"ioOtherBytes":90000,"cmdline":"app.exe --start","osContext":"Windows 10","platform":"64 bit",
         "arch":"x64","elevated":false,"uacVirt":"Disabled","dep":"Enabled","enterprise":"Personal","powerThrottling":"Allowed",
         "shadowStack":"Compatible modules only","packageName":"","efficiency":false}
        """;

    /// One row of taskmgr.details; `more` is laid over the full one, and a null in it means "not read".
    public static string Line(int pid, string name, string? desc = null, string more = "{}")
    {
        var o = JsonNode.Parse(Full)!.AsObject();
        o["pid"] = pid; o["created"] = $"{pid * 7}"; o["name"] = name; o["desc"] = desc; o["path"] = $@"C:\Apps\{name}";
        foreach (var (k, v) in JsonNode.Parse(more)!.AsObject()) o[k] = v?.DeepClone();
        return o.ToJsonString();
    }
    public static string Read(double t, params string[] rows) => $$"""{"t":{{t}},"cpus":4,"rows":[{{string.Join(",", rows)}}]}""";

    public static string[] Procs() => new[]
    {
        ShellRig.Proc(4, "System"), ShellRig.Proc(10, "notes.exe", 100, windows: 1, desc: "Contoso Notes", more: ""","threads":12,"handles":345"""), ShellRig.Proc(20, "draw.exe", 655, windows: 1, desc: "Fabrikam Draw", hung: 1),
        ShellRig.Proc(30, "sync.exe", 20), ShellRig.Proc(50, "svchost.exe", 30, desc: "Host Process"), ShellRig.Proc(60, "made-up.exe", 5),
    };
    public static string[] Lines() => new[]
    {
        Line(4, "System", null, """{"path":null,"why":"Windows keeps this one to itself","unread":["path"]}"""),
        Line(10, "notes.exe", "Contoso Notes"),
        Line(20, "draw.exe", "Fabrikam Draw", """{"status":"Not responding","basePriority":"Above normal","uacVirt":"Enabled","efficiency":true}"""),
        Line(30, "sync.exe", null, """{"path":null,"user":null,"userFull":null,"arch":null,"uacVirt":null,"needsAdmin":true,"why":"Windows needs an administrator to read this one","unread":["user","arch"]}"""),
        Line(50, "svchost.exe", "Host Process", """{"uacVirt":"Not allowed","basePriority":"Idle"}"""),
        Line(60, "made-up.exe", null, """{"cmdline":null,"pagedPool":null,"npPool":null,"arch":null}"""),
    };

    public static ShellRig Make(ManualTime time)
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, Procs()));
        r.Answer("taskmgr.details", Read(1000, Lines()));
        return r;
    }

    public static async Task<ShellRig> Open(ShellRig r, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null)
    {
        r.Start(test, admin, setUp, ("details", () => new DetailsPage()), ("services", () => new ListPage("Services", 70)), ("settings", () => new SettingsPage()));
        r.Shell.Open("details");
        r.Shell.View(true, true);
        await r.Settle();
        return r;
    }
    public static Task<ShellRig> Open(ManualTime time) => Open(Make(time));

    /// The next sample.
    public static async Task Next(this ShellRig r) { await r.Shell.RefreshAsync(); await r.Settle(); }
    /// A process that is gone, from both lists.
    public static void Gone(this ShellRig r, params int[] pids)
    {
        string[] Left(string[] all) => all.Where(p => !pids.Any(x => p.Contains($"\"pid\":{x},"))).ToArray();
        r.Answer("taskmgr.snapshot", ShellRig.Snap(2000, Left(Procs())));
        r.Answer("taskmgr.details", Read(2000, Left(Lines())));
    }

    public static Table<DetailsRow> List(this ShellRig r) => (Table<DetailsRow>)r.Shell.Page!.Table!;
    public static TableItem<DetailsRow> Item(this ShellRig r, string key) => r.List()[key] ?? throw new InvalidOperationException($"no row {key}");
    public static string[] Names(this ShellRig r) => r.List().Rows.Select(i => i.Row!.Name).ToArray();
    public static Cell At(this ShellRig r, string key, string column)
    {
        r.List().SetShown(column, true);
        return r.Item(key).Cells[r.List().Heads.ToList().FindIndex(h => h.Id == column)];
    }
    public static string NoteAt(this ShellRig r, string key) => r.Item(key).Note?.Text ?? "";
    /// Starts it, up to its first question or its end.
    public static async Task<Task<OpAnswer>> Begin(this ShellRig r, string id, string key) { var t = r.Shell.PickAsync(id, r.Item(key)).AsTask(); await r.Settle(); return t; }
    /// The same with a yes to the one question it has.
    public static async Task<OpAnswer> Yes(this ShellRig r, string id, string key) { var t = await r.Begin(id, key); await r.Shell.Asks.Now!.PressAsync("ok"); return await t; }
    public static string Menu(this ShellRig r, string key) => ((DetailsPage)r.Shell.Page!).RowMenu(r.Item(key)).Words();
    public static MenuItem Entry(this ShellRig r, string key, string label) => ((DetailsPage)r.Shell.Page!).RowMenu(r.Item(key)).Single(m => m.Label == label);
    /// What was sent for one verb: its arguments, the process first, with "admin " before one that went to the helper.
    public static string[] Went(this ShellRig r, string verb) => r.Calls.Where(c => c.Is(verb)).Select(c => (c.Admin ? "admin " : "") + c.Args.InOrder()).ToArray();
    /// Arguments as text, the process first.
    public static string InOrder(this JsonObject a) =>
        new JsonObject(a.OrderBy(p => p.Key switch { "pid" => 0, "created" => 1, _ => 2 }).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))).ToJsonString();
}
