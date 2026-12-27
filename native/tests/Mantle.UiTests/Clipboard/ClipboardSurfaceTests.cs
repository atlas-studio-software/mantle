using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clipboard;

/// <summary>
/// The clipboard window, slice 1 (EM t_a8ffe0): the list, open and close, and the empty state, from the prototype
/// (apps-r3/mantle-bar/panels/clipboard.js + clipboard.css) on the production path. Win+V is Electron's chord
/// (lib/features/clipboard.js:32, :416) and native Core's (ClipboardFeature.cs:33, :146); a --test run fires it with a
/// second start's --test-chord=Win+V. The history comes from Core's test source: MANTLE_TEST_CLIP names a JSON array of
/// clip items (ClipSource.cs, read only in a --test run), so the panel is driven by the same clipboard.show / hide events
/// as in production and holds no test-only code.
/// <para>Contract: a top-level window titled "Mantle clipboard"; ids clip.head (Name "Clipboard"), clip.q (the filter
/// field), clip.row.&lt;n&gt; (Name = the item's first preview line, in the order the history gives, newest first),
/// clip.empty.t and clip.empty.x (the empty state's two lines, clipboard.js:113/116).</para>
/// </summary>
[TestClass]
public class ClipboardSurfaceTests
{
    const string Title = "Mantle clipboard";

    static string Fixture(string json)
    {
        string f = Path.Combine(Path.GetTempPath(), "mantle-clip-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        File.WriteAllText(f, json);
        return f;
    }

    static string Item(string id, string text, long ts) =>
        "{\"id\":\"" + id + "\",\"kind\":\"text\",\"ts\":" + ts + ",\"pinned\":false,\"bytes\":" + text.Length * 2 +
        ",\"rich\":false,\"chars\":" + text.Length + ",\"lines\":1,\"text\":\"" + text + "\"}";

    static BarApp Launch(string profile, string fixture) =>
        BarApp.Launch(profile, "dark", env: new Dictionary<string, string> { ["MANTLE_TEST_CLIP"] = fixture });

    /// A second start of the same profile (the host's test hooks), waited for.
    internal static void Second(BarApp app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    /// The clipboard window when it is up: visible and on the bar's monitor (a parked window is off it).
    internal static IntPtr Shown(BarApp app)
    {
        var mon = Win32.MonitorRect(app.Hwnd);
        foreach (var h in Win32.WindowsOf(app.Proc.Id, Title))
        {
            var r = Host.Uia.FromHandle(h).BoundingRectangle;
            if (r.Width > 0 && r.Right > mon.Left && r.Left < mon.Right && r.Bottom > mon.Top && r.Top < mon.Bottom) return h;
        }
        return IntPtr.Zero;
    }

    internal static AutomationElement Open(BarApp app)
    {
        Second(app, "--test-chord=Win+V");
        var h = Host.Until(() => Shown(app) is var x && x != IntPtr.Zero ? (object)x : null, 5000);
        Assert.IsNotNull(h, "no clipboard window in 5 s after Win+V");
        return Host.Uia.FromHandle((IntPtr)h!);
    }

    static AutomationElement El(AutomationElement w, string id) =>
        Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 3000) ?? throw new AssertFailedException($"no {id} in the clipboard window");

    [TestMethod]
    public void Win_V_opens_the_clipboard_panel_with_the_history_newest_first_and_Win_V_again_or_Esc_closes_it()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string fx = Fixture("[" + Item("c3", "Alpha newest", now - 60_000) + "," + Item("c2", "Bravo middle", now - 3_600_000) + "," +
                            Item("c1", "Charlie oldest", now - 86_400_000) + "]");
        using var app = Launch("uitest-clip-list", fx);

        var w = Open(app);
        Assert.AreEqual("Clipboard", El(w, "clip.head").Name, "the panel's heading");
        var names = Enumerable.Range(0, 3).Select(i => El(w, "clip.row." + i).Name).ToList();
        CollectionAssert.AreEqual(new[] { "Alpha newest", "Bravo middle", "Charlie oldest" }, names, "the rows, newest first: " + string.Join(" | ", names));
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId("clip.row.3")), "a 4th row for a 3-item history");
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId("clip.empty.t")), "the empty state shows over a full list");

        // Win+V again: a toggle (lib/surface-gate.js), so it closes
        Second(app, "--test-chord=Win+V");
        Assert.IsTrue(Host.Until(() => Shown(app) == IntPtr.Zero, 3000), "a second Win+V did not close the clipboard panel");

        // open again, then Esc closes it (clipboard.close)
        w = Open(app);
        var q = El(w, "clip.q");
        var r = q.BoundingRectangle;
        Mouse.Click(new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2));   // the runner may refuse SetForegroundWindow
        Thread.Sleep(300);
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => Shown(app) == IntPtr.Zero, 3000), "Esc did not close the clipboard panel");
        Assert.IsFalse(app.Proc.HasExited, "the app exited during the test");
        try { File.Delete(fx); } catch (IOException) { }
    }

    [TestMethod]
    public void An_empty_history_says_Nothing_copied_yet()
    {
        string fx = Fixture("[]");
        using var app = Launch("uitest-clip-empty", fx);

        var w = Open(app);
        Assert.AreEqual("Nothing copied yet", El(w, "clip.empty.t").Name, "the empty state's title");
        Assert.AreEqual("Copy text, a picture or files and it shows up here. Mantle keeps this history in memory only; pinned items are saved, encrypted.", El(w, "clip.empty.x").Name, "the empty state's line");
        Assert.IsNull(w.FindFirstDescendant(cf => cf.ByAutomationId("clip.row.0")), "a row in an empty history");
        try { File.Delete(fx); } catch (IOException) { }
    }
}
