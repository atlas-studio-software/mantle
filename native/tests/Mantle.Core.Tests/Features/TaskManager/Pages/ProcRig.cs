using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Tests.Features.TaskManager.Kit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// <summary>The Processes page in a shell with a made-up PC: a three-process app, a one-process app, one in the background,
/// Windows Explorer and a Windows process.</summary>
internal static class ProcRig
{
    public const string Mail = "10|70", Draw = "20|140", Sync = "30|210", Explorer = "40|280", Host = "50|350", MailChild = "10|70>p11|77";
    public const string Windows = """
        {"windows":[
          {"hwnd":101,"title":"Inbox","state":"normal","pid":10,"appPid":10},
          {"hwnd":102,"title":"New message","state":"normal","pid":11,"appPid":10},
          {"hwnd":103,"title":"","state":"normal","pid":10,"appPid":10},
          {"hwnd":201,"title":"Sketch","state":"max","pid":20,"appPid":20}]}
        """;

    public static string[] Procs(long cpu = 0, long io = 0, bool drawSuspended = false, int drawHung = 0) => new[]
    {
        ShellRig.Proc(10, "mail.exe", 100, windows: 1, desc: "Contoso Mail", title: "Inbox", cpu: cpu, io: io),
        ShellRig.Proc(11, "mailview.exe", 60, 10, windows: 1, desc: "Contoso Mail Viewer", title: "New message"),
        ShellRig.Proc(12, "mailsync.exe", 40, 10, desc: "Contoso Mail Sync"),
        ShellRig.Proc(20, "draw.exe", 655, windows: 1, desc: "Fabrikam Draw", title: "Sketch", suspended: drawSuspended, hung: drawHung),
        ShellRig.Proc(30, "sync.exe", 20, desc: "Northwind Sync"),
        ShellRig.Proc(40, "explorer.exe", 90, desc: "Windows Explorer"),
        ShellRig.Proc(50, "svchost.exe", 30, desc: "Host Process"),
    };

    /// 16 GB of memory, 66 percent of it used; four processors.
    public static string Snap(double t, long idle, params string[] procs) =>
        $$"""{"t":{{t}},"cpus":4,"idle":{{idle}},"mem":{"used":11338713661,"total":17179869184},"procs":[{{string.Join(",", procs)}}]}""";

    public static ShellRig Make(ManualTime time)
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.snapshot", Snap(1000, 0, Procs()));
        r.Answer("taskmgr.perf", """{"totals":{"disk":3.2,"net":1}}""");
        r.Answer("taskmgr.gpu", """{"totals":{"gpu":12},"byPid":{"10":{"pct":4,"engine":"GPU 0 - 3D"},"11":{"pct":9,"engine":"GPU 0 - Video Decode"}}}""");
        r.Answer("taskmgr.procextra", """
            {"rows":[{"pid":10,"created":"70","efficiency":false,"publisher":"Contoso","cmdline":"mail.exe --start"},
                     {"pid":11,"created":"77","efficiency":true},
                     {"pid":30,"created":"210","efficiency":true,"publisher":" ","cmdline":""}]}
            """);
        r.Answer("layouts.windows", Windows);
        return r;
    }

    public static async Task<ShellRig> Open(ShellRig r, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null)
    {
        r.Start(test, admin, setUp, ("processes", () => new ProcessesPage()), ("details", () => new ListPage("Details", 60)));
        r.Shell.Open("processes");
        r.Shell.View(true, true);
        await r.Settle();
        return r;
    }
    public static Task<ShellRig> Open(ManualTime time) => Open(Make(time));

    public static Table<ProcRow> Table(this ShellRig r) => (Table<ProcRow>)r.Shell.Page!.Table!;
    public static TableItem<ProcRow> Row(this ShellRig r, string key) => r.Table()[key] ?? throw new InvalidOperationException($"no row {key}: {string.Join(" ", r.Keys())}");
    public static string[] Keys(this ShellRig r) => r.Table().Items.Select(i => i.Key).ToArray();
    public static Cell Cell(this ShellRig r, string key, string column)
    {
        var t = r.Table();
        var at = t.Heads.ToList().FindIndex(h => h.Id == column);
        return at < 0 ? throw new InvalidOperationException($"no column {column}") : r.Row(key).Cells[at];
    }
    public static string Said(this ShellRig r, string key) => r.Row(key).Note?.Text ?? "";
    public static Task<OpAnswer> Do(this ShellRig r, string id, string? key = null) => r.Shell.PickAsync(id, key is null ? null : r.Row(key)).AsTask();
    public static void Show(this ShellRig r, params string[] columns) { foreach (var c in columns) r.Table().SetShown(c, true); }
    public static ShellRig.Sent Last(this ShellRig r, string verb) => r.Calls.Last(c => c.Is(verb));
    /// A menu as words: "Label", "[x] Label" when ticked, "(Label)" when off, "-" for a line.
    public static string Words(this IEnumerable<MenuItem> m) => string.Join(" / ", m.Select(i => i.Line ? "-" : i.Off is not null ? $"({i.Label})" : i.Checked == true ? $"[x] {i.Label}" : i.Label));
}
