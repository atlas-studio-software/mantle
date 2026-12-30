// THROWAWAY (lane n-keys): prints who has the keys after a press, never fails. Never merged.
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

public partial class TopBarSurfaceTests
{
    [TestMethod]
    [DataRow("none", "xaml", "click")] [DataRow("none", "setfocus", "click")] [DataRow("none", "away", "click")] [DataRow("none", "ifc", "click")] [DataRow("none", "again", "click")] [DataRow("none", "read", "click")]
    [DataRow("stay", "xaml", "click")] [DataRow("stay", "setfocus", "click")] [DataRow("stay", "away", "click")] [DataRow("stay", "ifc", "click")] [DataRow("stay", "again", "click")] [DataRow("stay", "read", "click")]
    [DataRow("none", "read", "front")] [DataRow("normal", "read", "click")]
    public void Probe_who_has_the_keys(string prime, string opener, string road)
    {
        string file = Path.Combine(Path.GetTempPath(), "keyprobe-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllText(file, "");
        int n = 0;
        using var app = Launch("topbar-probe", env: p => { p.Environment["MANTLE_TEST_KEYPROBE"] = file; if (prime != "normal") p.Environment["MANTLE_TEST_PRIME"] = prime; });
        void P(string s) => Console.WriteLine($"probe {prime}/{opener}/{road}: {s}");
        string Do(string cmd)
        {
            n++; File.WriteAllText(file, $"{n} {cmd}.");
            string mark = $"keyprobe: did {n} {cmd}.";
            Host.Until(() => app.Log.Contains(mark, StringComparison.Ordinal), 4000, 20);
            string l = app.Log.Split('\n').LastOrDefault(x => x.Contains(mark, StringComparison.Ordinal))?.Trim() ?? "NO ANSWER";
            P(l);
            return l;
        }
        bool Tap(string when)
        {
            int c = Count(app.Log, "key trace: PreviewKeyDown");
            uint sent = FrameProbe.Tap(0x27);
            bool heard = Host.Until(() => Count(app.Log, "key trace: PreviewKeyDown") > c, 1500, 20);
            P($"ArrowRight {when}: sent {sent}, {(heard ? "HEARD" : "DEAF")}; in front: '{Win32.Title(Win32.GetForegroundWindow())}' [{Win32.ClassOf(Win32.GetForegroundWindow())}]");
            return heard;
        }
        try
        {
            Host.LogContains(() => app.Log, "topbar: shown (", "not shown", 15000);
            IntPtr bar = Bar(app);
            Host.Until(() => Win32.IsWindowVisible(bar), 8000);
            Thread.Sleep(1000);
            Do("read");
            P($"before: in front '{Win32.Title(Win32.GetForegroundWindow())}' [{Win32.ClassOf(Win32.GetForegroundWindow())}]");
            if (road == "front") P("Foreground: " + ZOrder.Foreground(bar));
            else
            {
                var cell = Find(Host.Uia.FromHandle(bar), "topbar.stat.cpu").BoundingRectangle;
                P($"under the point: '{Win32.Title(FrameProbe.TopAt(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2))}'");
                ZOrder.Click(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
                P("stat pressed: " + Host.Until(() => app.Log.Contains("topbar: stat pressed: cpu", StringComparison.Ordinal), 4000));
            }
            Thread.Sleep(400);
            Do("read");
            bool ok = Tap("after the press");
            foreach (var o in new[] { opener, "read", "xaml", "setfocus", "away", "none", "ifc", "again", "activate", "raise" })
            {
                if (ok) break;
                Do(o);
                ok = Tap("after " + o);
                if (ok) P($"OPENED BY {o}");
            }
        }
        catch (Exception e) { P("stopped: " + e.GetType().Name + " " + e.Message.Split('\n')[0]); }
        foreach (var l in app.Log.Split('\n').Where(l => l.Contains("keyprobe:") || l.Contains("probe:") || l.Contains("primed") || l.Contains("made ready") || l.Contains("window activated") || l.Contains("window CodeActivated") || l.Contains("Deactivated") || l.Contains("topbar: shown (") || l.Contains("first show") || l.Contains("PreviewKeyDown")).Take(120)) Console.WriteLine("  app: " + l.Trim());
        try { File.Delete(file); } catch (IOException) { }
    }
}
