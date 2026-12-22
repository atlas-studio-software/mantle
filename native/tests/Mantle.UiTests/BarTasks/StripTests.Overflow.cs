using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarTasks;

/// <summary>
/// The strip's fit and "+N" (ui/bar/bar.page.test.js "fit"; BAR-056, BAR-235..238, the "+N" part of BAR-242): 48 scratch
/// pins (charmap, never launched: a click on a pin is a dry run) cannot fit the bar, so the tail waits behind "+N". Lane
/// r13-bar-islands: the dock may now span the screen less the M, the status island and 12 DIP gaps (no 1120 cap), at
/// 42 DIP a cell (40 + the 2 gap): about 36 on a 1920 DIP screen, so 30 pins all fit there; 48 (2016 DIP) never do.
/// </summary>
public partial class StripTests
{
    static AutomationElement? Find(AutomationElement w, string id) => w.FindFirstDescendant(cf => cf.ByAutomationId(id));

    static Point Mid(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    const string OvfPanel = "Mantle pop-up: Apps that do not fit";

    [TestMethod]
    public void Apps_that_do_not_fit_wait_behind_plus_N_and_its_panel_acts_like_the_strip()
    {
        const string profile = "uitest-strip-overflow";
        _profile = profile;
        string tag = Guid.NewGuid().ToString("N")[..6];
        const int total = 48;
        // one pin per app: 48 pins of the same exe are one app on the strip, so each pin gets its own copy of charmap.exe
        string exes = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-ovf-exes-" + tag);
        Directory.CreateDirectory(exes);
        var targets = Enumerable.Range(1, total).Select(i => { string t = Path.Combine(exes, $"ovf{i:00}.exe"); File.Copy(CharmapExe, t, true); return t; }).ToArray();
        var pins = PinFolder("ovf-" + tag, Enumerable.Range(1, total).Select(i => ($"Ovf {i:00}", targets[i - 1])).ToArray());
        string fx = Path.Combine(Path.GetTempPath(), "mantle-jl-fixture-ovf-" + tag + ".json");
        File.WriteAllText(fx, "{\"apps\":{\"*\":{\"sections\":[],\"none\":\"this app doesn't publish one\"}}}");
        using var app = BarApp.Launch(profile, env: new Dictionary<string, string> {
            ["MANTLE_TEST_PINS_DIR"] = pins, ["MANTLE_TEST_JUMPLIST"] = fx, ["MANTLE_TEST_JL_KEYS"] = "1" });
        Func<string> log = () => LogSince(profile, 0);

        // BAR-235: the "+N" button, the tail of the order behind it, no icon cut off
        AutomationElement? more = null;
        var cs = new List<Cell>();
        Assert.IsTrue(Host.Until(() => {
            cs = Cells(app);
            more = Find(app.Window, "bar.apps.more");
            return cs.Count > 0 && more != null && !more.IsOffscreen && (more.Name ?? "").EndsWith("that do not fit", StringComparison.Ordinal);
        }, 20000, 250), $"in 20 s no \"+N\" button showed for {total} pins; cells: {Describe(cs)}; log: {Tail(log())}");
        Thread.Sleep(500);
        cs = Cells(app);
        more = Find(app.Window, "bar.apps.more")!;
        int hidden = int.Parse(more.Name.Split(' ')[0]);
        int keep = cs.Count, all = keep + hidden;   // the 48 pins, then any running-only app the runner has (after them)
        Assert.IsTrue(all >= total && keep < total, $"\"{more.Name}\" and {keep} icons on the strip: not the {total} pins with the tail behind \"+N\"; cells: {Describe(cs)}");
        Assert.AreEqual(hidden == 1 ? "1 more app that do not fit" : $"{hidden} more apps that do not fit", more.Name);
        CollectionAssert.AreEqual(Enumerable.Range(0, keep).ToArray(), cs.Select(c => c.Index).ToArray(), $"the icons on the strip are not the order's head: {Describe(cs)}");
        CollectionAssert.AreEqual(Enumerable.Range(1, keep).Select(i => $"Ovf {i:00}").ToArray(), cs.Select(c => c.Name).ToArray(), "the strip's order");
        Host.LogContains(log, $"bar tasks: fit: {keep} of {all} on the strip, {hidden} behind \"+{hidden}\"", "the fit was not logged");
        // lane r13-bar-islands, the prototype's dock island (apps-r3/mantle-bar look.css .b-dock: padding 0 4, gap 2;
        // .cell 40 x 36): every icon and "+N" inside the dock island, "+N" one dock gap (2 DIP) after the last icon,
        // the first icon 4 DIP in from the island's left edge
        var dock = Find(app.Window, "bar.island.dock")!.BoundingRectangle;
        var right = Find(app.Window, "bar.island.right")!.BoundingRectangle;
        var mr = more.BoundingRectangle;
        double s = cs[0].Rect.Width / 40.0;
        foreach (var c in cs)
            Assert.IsTrue(c.Rect.Left >= dock.Left && c.Rect.Right <= dock.Right, $"{c.Name} at {c.Rect} is not inside the dock island ({dock})");
        Assert.IsTrue(mr.Left > cs.Last().Rect.Right && mr.Right <= dock.Right, $"\"+N\" at {mr} is not after the last icon ({cs.Last().Rect}) and inside the dock island ({dock})");
        Assert.IsTrue(dock.Right + (int)Math.Round(12 * s) <= right.Left + 2, $"the dock island ({dock}) is not 12 DIP clear of the status island ({right})");
        // the collapsed tail takes no room: "+N" sits one dock gap (2 DIP) after the last icon on the strip
        Assert.IsTrue(Math.Abs(mr.Left - cs.Last().Rect.Right - 2 * s) <= 2, $"\"+N\" is {mr.Left - cs.Last().Rect.Right} px after the last icon, not 2 DIP ({2 * s:0.#} px)");
        // the dock island's padding: the first icon 4 DIP in from its left edge
        Assert.IsTrue(Math.Abs(cs[0].Rect.Left - dock.Left - 4 * s) <= 2, $"the first icon is {cs[0].Rect.Left - dock.Left} px in from the dock island, not 4 DIP");

        // BAR-242 ("+N" part): a drag never reaches the tail; its slots are only the icons on the strip
        var last = cs.Last();
        DragTo(app, Mid(last.Rect), new Point(mr.Right + 150, Mid(last.Rect).Y));
        Host.LogContains(log, $"bar tasks: drag: lifted a pinned app at {keep} of {keep}", "the drag's group counted the apps behind \"+N\"");

        // BAR-236: the panel lists exactly the hidden apps, in order, up to 4 across
        Invoke(Find(app.Window, "bar.apps.more")!);
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, OvfPanel)), 4000), $"the panel did not open; log: {Tail(log())}");
        var pw = Host.Uia.FromHandle(h);
        Assert.IsNotNull(Host.Until(() => Find(pw, "bar.ovf"), 3000), "the panel has no bar.ovf");
        var tiles = Host.Until(() => { var t = pw.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button)).Where(e => (e.AutomationId ?? "").StartsWith("bar.ovf.", StringComparison.Ordinal)).ToList(); return t.Count == hidden ? t : null; }, 3000);
        Assert.IsNotNull(tiles, $"the panel does not hold {hidden} tiles");
        CollectionAssert.AreEqual(Enumerable.Range(keep, hidden).Select(i => "bar.ovf." + i).ToArray(), tiles!.Select(t => t.AutomationId).ToArray(), "the tiles are not the hidden apps in order");
        CollectionAssert.AreEqual(Enumerable.Range(keep + 1, total - keep).Select(i => $"Ovf {i:00}").ToArray(), tiles.Take(total - keep).Select(t => t.Name).ToArray(), "every tile names its app, in order");
        Assert.IsTrue(tiles.All(t => !string.IsNullOrEmpty(t.Name)), "a tile has no name");
        int cols = Math.Min(4, hidden);
        var tr = tiles.Select(t => t.BoundingRectangle).ToList();
        Assert.AreEqual(cols, tr.Select(r => r.X).Distinct().Count(), $"the panel is not {cols} column(s) wide: {string.Join(" ", tr)}");
        Assert.IsTrue(Math.Abs(tr[0].Width - 76 * s) <= 2, $"a tile is {tr[0].Width} px wide, not 76 DIP");

        // BAR-238: Esc closes it (the panel has the keyboard with MANTLE_TEST_JL_KEYS=1)
        Host.LogContains(log, "bar tasks: overflow: the panel has the keyboard", "the panel never took the keyboard");
        Levitated(profile, "Apps that do not fit");
        Host.Screenshot("strip-overflow-light");
        FlipTheme(app, "dark", "bar tasks: overflow: the panel took the dark theme", "strip-overflow-dark");
        Assert.IsNotNull(Find(pw, "bar.ovf." + (all - 1)), "the panel lost its last tile when the theme changed");
        Keyboard.Type(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, OvfPanel)), 3000), "Esc did not close the panel");

        // BAR-237: a tile acts like its icon: a click opens (a dry run here), middle-click asks for another, right-click the menu
        string lastName = $"Ovf {total:00}";
        AutomationElement Tile(string id)
        {
            // a panel that is closing (its 160 ms exit) is not one to click in: wait for it to go, then open it again
            Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, OvfPanel)), 1500);
            Thread.Sleep(300);
            var w0 = FrameProbe.Find(app.Proc.Id, OvfPanel);
            if (!FrameProbe.Showing(w0)) { Invoke(Find(app.Window, "bar.apps.more")!); Assert.IsTrue(Host.Until(() => FrameProbe.Showing(w0 = FrameProbe.Find(app.Proc.Id, OvfPanel)), 4000), "the panel did not reopen"); }
            var e = Host.Until(() => Find(Host.Uia.FromHandle(w0), id), 3000);
            Assert.IsNotNull(e, "the panel has no " + id);
            return e!;
        }
        long at = LogLength(profile);
        Invoke(Tile("bar.ovf." + (total - 1)));
        Assert.IsTrue(Host.Until(() => LogSince(profile, at).Contains("launch dry run", StringComparison.Ordinal), 6000, 200), $"a tile's click did not open its app; log: {Tail(LogSince(profile, at))}");
        StringAssert.Contains(LogSince(profile, at), lastName + ".lnk", "the tile opened another app");
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, OvfPanel)), 3000), "the panel stayed open after its app opened");

        at = LogLength(profile);
        var tile = Tile("bar.ovf." + (total - 1));
        Thread.Sleep(300);
        Mouse.Click(Mid(tile.BoundingRectangle), MouseButton.Middle);
        Assert.IsTrue(Host.Until(() => LogSince(profile, at).Contains("middle-click on bar.ovf." + (total - 1), StringComparison.Ordinal) && LogSince(profile, at).Contains("launch dry run", StringComparison.Ordinal), 6000, 200),
            $"a tile's middle-click did not ask for its app; log: {Tail(LogSince(profile, at))}");

        tile = Tile("bar.ovf." + (total - 1));
        Thread.Sleep(300);
        RightClick(tile);
        Menu(app, lastName, profile);
        Assert.IsFalse(FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, OvfPanel)), "the panel stayed open under the app menu");
    }
}
