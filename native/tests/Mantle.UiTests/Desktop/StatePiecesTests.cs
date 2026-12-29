using System.Diagnostics;
using System.Text;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Desktop;

/// <summary>
/// r19 item 5 (lane state-pieces-app): the three ShellState pieces only the App can see, as the desktop's "Needs
/// attention" strip says them. Before the App reported them (Core StatePieces.Report), "Notification area", "Taskbar
/// watch" and "Window glass" sat on the strip all session as "not started yet", three FALSE rows.
/// <list type="bullet">
/// <item>Notification area: the App hands the hub to the area (State = _hub); with a MANTLE_TEST_TRAY list it reads fine,
/// so no row.</item>
/// <item>Taskbar watch: a test run's bar is in "up" mode: it sits over the runner's taskbar strip and never arms the watch
/// (only a hover reveal does), so it can really end up under the taskbar and the row says exactly that. A hover bar
/// (MANTLE_TEST_HOVER=1) hidden at rest is healthy, and the strip shows healthy pieces by leaving their row out.</item>
/// <item>Window glass: a test run shares no desktop wallpaper, so the bar's islands lie on the flat fallback. The row may
/// stay, but with that real reason, never "not started yet".</item>
/// </list>
/// The rows are read from the strip itself (desktop.strip.row.N, "Title — reason"), the strip's own MANTLE_TEST_DESKTOP
/// rows left out so it shows Core's real ones. Hover show/hide repeats are not driven here (a test run keeps the bar up).
/// </summary>
[TestClass]
public class StatePiecesTests
{
    const string Title = "Mantle desktop";
    const string NotStarted = "not started yet";

    /// DesktopSurfaceTests.Fixture without its "strip" (that would replace Core's rows with made-up ones).
    const string Desk = "{\"now\":\"2026-11-06T16:15:32\",\"stats\":{\"cpu\":7,\"memUsed\":20830591385,\"memTotal\":34359738368,\"battery\":{\"percent\":81,\"charging\":true},\"batteryReason\":\"ok\"}," +
        "\"mc\":\"connect ECONNREFUSED 127.0.0.1:7373\",\"menuAt\":[300,200]}";
    const string TrayList = "[{\"id\":\"n:1\",\"title\":\"Sync\",\"icon\":null,\"promoted\":true,\"clickable\":true,\"reason\":null}]";

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "";
        public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }
        public void Dispose() { Host.Kill(Proc); }
    }

    /// BarWindow.Frame.cs WatchUp, word for word: a test run's default frame ("up", PickMode) never arms the watch.
    const string UpWatch = "the bar can end up under the Windows taskbar in this mode: it sits over the taskbar's strip and is not raised again when the taskbar comes to the front";

    static App Launch(string profile, bool hover = false)
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ud);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={profile}", $"--user-data={ud}", "--theme=dark" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_DESKTOP"] = Desk;
        psi.Environment["MANTLE_TEST_TRAY"] = TrayList;
        if (hover) psi.Environment["MANTLE_TEST_HOVER"] = "1";   // the live frame: hidden at rest, revealed at the bottom edge
        var app = new App { Proc = Host.Track(Process.Start(psi)!), Ud = ud };
        var h = Host.Until(() => app.Proc.HasExited ? (object)"exited" : Win32.WindowsOf(app.Proc.Id, Title) is { Count: > 0 } w ? w[0] : null, 30000);
        if (h is not IntPtr) Assert.Fail(h is string ? $"the app exited (code {app.Proc.ExitCode}) before its desktop layer appeared" : "no desktop layer window in 30 s");
        Host.Started(() => app.Log);
        return app;
    }

    /// Every strip row's "Title — reason", in order.
    static List<string> Rows(App app)
    {
        var win = Host.Uia.FromHandle(Win32.WindowsOf(app.Proc.Id, Title).First());
        var list = new List<string>();
        for (int n = 0; n < 40; n++) {
            AutomationElement? e;
            try { e = win.FindFirstDescendant(cf => cf.ByAutomationId("desktop.strip.row." + n)); } catch (Exception) { e = null; }
            if (e == null) break;
            list.Add(e.Name ?? "");
        }
        return list;
    }

    static string? Row(List<string> rows, string title) => rows.FirstOrDefault(r => r.StartsWith(title + " — ", StringComparison.Ordinal));

    static string Tail(string log) { var l = log.Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }

    [TestMethod]
    public void In_up_mode_the_strip_says_the_bar_can_end_up_under_the_taskbar_and_has_no_tray_row()
    {
        using var app = Launch("state-pieces-tray-watch");
        // the strip settles: the frame says its watch answer at start and the tray list is read at start
        List<string> rows = new();
        bool settled = Host.Until(() => { rows = Rows(app); return Row(rows, "Notification area") == null && Row(rows, "Taskbar watch") == "Taskbar watch — " + UpWatch; }, 15000, 500);
        string said = "rows: [" + string.Join(" | ", rows) + "]\n" + Tail(app.Log);
        Assert.IsNull(Row(rows, "Notification area"), "the tray read fine (MANTLE_TEST_TRAY) but the strip still says: " + said);
        Assert.AreEqual("Taskbar watch — " + UpWatch, Row(rows, "Taskbar watch"), "the up-mode watch row: " + said);
        // a test run leaves the Windows taskbar and the Win key alone on purpose (EM t_b0d88f): no row for either
        Assert.IsNull(Row(rows, "Windows taskbar"), "a test run never touches the Windows taskbar, but the strip says: " + said);
        Assert.IsNull(Row(rows, "Win key"), "a test run never takes the Win key, but the strip says: " + said);
        Assert.IsTrue(settled, said);
    }

    /// The live frame (MANTLE_TEST_HOVER=1): hidden at rest, no watch armed yet, and that is healthy: no row at start.
    [TestMethod]
    public void In_hover_mode_the_strip_has_no_taskbar_watch_row_at_start()
    {
        using var app = Launch("state-pieces-hover", hover: true);
        List<string> rows = new();
        bool settled = Host.Until(() => { rows = Rows(app); return rows.Count > 0 && Row(rows, "Taskbar watch") == null && Row(rows, "Notification area") == null; }, 15000, 500);
        string said = "rows: [" + string.Join(" | ", rows) + "]\n" + Tail(app.Log);
        Assert.IsNull(Row(rows, "Taskbar watch"), "a hover bar hidden at rest cannot be covered (it watches the taskbar each time it shows), but the strip says: " + said);
        Assert.IsTrue(settled, "the strip showed no rows at all (a test run always has some): " + said);
    }

    [TestMethod]
    public void Window_glass_is_said_with_its_real_reason_never_not_started_yet()
    {
        using var app = Launch("state-pieces-glass");
        List<string> rows = new();
        // a test run shares no wallpaper: the bar's islands go to the flat fallback at their first show; the row then
        // carries that reason (or goes, if the islands did paint)
        Host.Until(() => {
            rows = Rows(app);
            if (rows.Count == 0) return false;
            string? g = Row(rows, "Window glass");
            return g == null || !g.EndsWith(" — " + NotStarted, StringComparison.Ordinal);
        }, 15000, 500);
        string? glass = Row(rows, "Window glass");
        string said = "rows: [" + string.Join(" | ", rows) + "]\n" + Tail(app.Log);
        Assert.IsTrue(rows.Count > 0, "the strip showed no rows at all (a test run always has some): " + said);
        if (glass != null) Assert.IsFalse(glass.EndsWith(" — " + NotStarted, StringComparison.Ordinal), "Window glass is still \"not started yet\": " + said);
    }
}
