using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mantle.UiTests.BarFrame;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Unfold;

/// <summary>The unfold's window against Mantle's own ones: it lies over the bar, and over every other window of Mantle, at every show.
/// Nothing here locks the PC: the signals come from the script file, as in UnfoldWindowTests.</summary>
[TestClass]
public class UnfoldHandTests
{
    const string Title = "Mantle unfold";
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);

    static bool Above(IntPtr a, IntPtr b)
    {
        for (IntPtr h = GetWindow(b, 3); h != IntPtr.Zero; h = GetWindow(h, 3)) if (h == a) return true;
        return false;
    }

    /// UNF-073
    [TestMethod]
    public void It_lies_over_the_bar_and_every_other_window_of_Mantle_at_every_show()
    {
        Win32.DpiAware();
        string script = Path.Combine(Path.GetTempPath(), "mantle-unfold-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        using var app = BarApp.Launch("uitest-unfold-over", "light", env: new Dictionary<string, string> { ["MANTLE_TEST_UNFOLD"] = script, ["MANTLE_TEST_SURFACES"] = "1" });
        int n = 0;
        JsonObject Send(string op, string? ev = null)
        {
            int id = ++n;
            ScriptFile.Put(script, new JsonObject { ["n"] = id, ["op"] = op, ["event"] = ev, ["from"] = "ui test" }.ToJsonString(), forgetAnswer: false);
            JsonObject? got = null;
            Assert.IsTrue(Host.Until(() => (got = ScriptFile.Answer(script)) != null && (int?)got["n"] == id && (bool?)got["ok"] == true, 30000, 30), $"the app did not take {op} {ev}: {got?.ToJsonString()}");
            return got!["result"] as JsonObject ?? new JsonObject();
        }
        List<IntPtr> Mine() => Win32.WindowsOf(app.Proc.Id, Title);
        try
        {
            Assert.IsTrue(Host.Until(() => Send("state")["windows"]!.GetValue<int>() > 0, 30000, 200), "no overlay window was made ahead");
            var bar = Win32.WindowsOf(app.Proc.Id, BarApp.WindowTitle)[0];
            var front = Win32.GetForegroundWindow();
            for (int show = 1; show <= 2; show++)
            {
                // the bar on top of all topmost windows, as after any show of its own
                SetWindowPos(bar, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                Send("fire", "lock");
                Assert.IsTrue(Host.Until(() => Mine().Count > 0, 5000, 20), "the lock did not put it up");
                Thread.Sleep(300);
                var over = Mine()[0];
                // a window parked off every screen (the switcher's, made shortly after the start) may turn topmost after the overlay went up; it covers nothing
                var all = FrameProbe.All(app.Proc.Id).Where(w => w.Title != Title && FrameProbe.Showing(w.Hwnd)).Select(w => (w.Title, w.Hwnd, Parked: MonitorFromWindow(w.Hwnd, 0) == IntPtr.Zero)).ToList();
                var others = all.Where(w => !w.Parked).ToList();
                Console.WriteLine($"OVER {show}: " + string.Join(", ", all.Select(w => $"\"{w.Title}\" {(w.Parked ? "parked" : Above(over, w.Hwnd) ? "under it" : "OVER IT")}")));
                Assert.IsTrue(others.Any(w => w.Hwnd == bar), "the bar is not among the windows looked at");
                foreach (var w in others) Assert.IsTrue(Above(over, w.Hwnd), $"show {show}: \"{w.Title}\" lies over the black");
                Send("fire", "unlock");
                int looks = 0;
                Host.Until(() => { var m = Mine(); if (m.Count == 0) return true; looks++; Assert.IsTrue(Above(m[0], bar) || Mine().Count == 0, $"show {show}: the bar lies over the opening"); return false; }, 8000, 15);
                Assert.AreEqual(0, Mine().Count, "it stayed on the screen after the unlock");
                Console.WriteLine($"OVER {show}: looked {looks} times while it opened");
                Assert.AreEqual(front, Win32.GetForegroundWindow(), "the focus moved");
                Thread.Sleep(3200);     // an unlock within 3 s of the last one shows nothing, on purpose
            }
        }
        finally { foreach (var f in new[] { "", ".out", ".tmp" }) try { File.Delete(script + f); } catch (IOException) { } }
    }
}
