using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TrayIcons;

/// <summary>
/// The bar's notification-area strip from outside (Surfaces/Bar/Tray/BarWindow.Tray.cs, lane n-bar-qs): the buttons' size,
/// the letter tile, the plate under a picture the theme would swallow through a live theme switch, and an unreadable tray.
/// MANTLE_TEST_TRAY is the list: the runner's own icons are never read or clicked. The words are Mantle.Core's
/// (TrayStripTests there); the clicks and the hidden icons are NotificationsTests'.
/// </summary>
[TestClass]
public class TrayStripTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "test");
        FrameProbe.CursorAway();
        Host.KillAll();
    }

    /// A 10 px square in a 16 px picture, as a data: PNG (the tray's picture shape).
    static string Png(Color c)
    {
        using var b = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        for (int y = 3; y < 13; y++) for (int x = 3; x < 13; x++) b.SetPixel(x, y, c);
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    static string Item(string id, string title, string? icon) =>
        "{\"id\":\"" + id + "\",\"title\":\"" + title + "\",\"icon\":" + (icon == null ? "null" : "\"" + icon + "\"") + ",\"promoted\":true,\"clickable\":true,\"reason\":null}";

    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 30))); }
    static string Status(AutomationElement e) => e.Properties.ItemStatus.ValueOrDefault ?? "";
    static string Help(AutomationElement e) => e.Properties.HelpText.ValueOrDefault ?? "";

    static (BarApp App, string Dir, Dictionary<string, string> Env) Launch(string profile, string tray)
    {
        string dir = FrameProbe.NewDir(profile);
        var env = new Dictionary<string, string> { ["MANTLE_TEST_TRAY"] = tray };
        return (BarApp.Launch(profile, "light", env: env, extra: new[] { "--bench-out=" + dir }), dir, env);
    }

    [TestMethod]
    public void Icons_are_26_px_buttons_and_a_missing_or_broken_picture_is_a_letter()
    {
        var (app, dir, _) = Launch("tray-letters", "[" + Item("n:1", "Sync", Png(Color.FromArgb(255, 47, 111, 224))) + "," + Item("n:2", "Lettered", null) + "," +
            Item("n:3", "Broken", "data:image/png;base64,bm90IGEgcGljdHVyZQ==") + "]");
        using var bar = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "tray: the strip shows 3 icons", 15000), "the strip was not drawn. Log:\n" + Tail(dir));
        double px = 26 * Win32.GetDpiForWindow(app.Hwnd) / 96.0;
        foreach (var (id, name) in new[] { ("n:1", "Sync"), ("n:2", "Lettered"), ("n:3", "Broken") }) {
            var b = app.Find("bar.tray." + id);
            Assert.AreEqual(name, b.Name);
            Assert.AreEqual(px, b.BoundingRectangle.Width, 1.5, id + " width");
            Assert.AreEqual(px, b.BoundingRectangle.Height, 1.5, id + " height");
        }
        Assert.AreEqual("Sync", Help(app.Find("bar.tray.n:1")));
        Assert.IsNull(app.Find("bar.tray.n:1").FindFirstDescendant(cf => cf.ByName("S")), "an icon with a picture also shows its letter");
        Assert.IsNotNull(Letter(app, "n:2", "L"), "the icon without a picture has no letter");
        Assert.IsNotNull(Letter(app, "n:3", "B"), "the icon whose picture does not load has no letter. Log:\n" + Tail(dir));
        var broken = app.Find("bar.tray.n:3");
        Assert.IsTrue(Host.Until(() => Help(broken).StartsWith("Broken\n(its contrast could not be checked, so it is drawn as it came: ", StringComparison.Ordinal), 3000), "the tooltip is: " + Help(broken));
    }

    static AutomationElement? Letter(BarApp app, string id, string letter) =>
        Host.Until(() => app.Find("bar.tray." + id).FindFirstDescendant(cf => cf.ByName(letter)), 4000);

    [TestMethod]
    public void The_plate_is_under_a_white_icon_in_light_and_a_black_one_in_dark_and_switching_back_restores_it()
    {
        var (app, dir, env) = Launch("tray-plates", "[" + Item("n:1", "White", Png(Color.White)) + "," + Item("n:5", "Black", Png(Color.FromArgb(255, 21, 23, 27))) + "," +
            Item("n:6", "Blue", Png(Color.FromArgb(255, 47, 111, 224))) + "]");
        using var bar = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "tray: the strip shows 3 icons", 15000), "the strip was not drawn. Log:\n" + Tail(dir));
        Assert.IsTrue(Host.Until(() => Status(app.Find("bar.tray.n:1")) == "light" && Status(app.Find("bar.tray.n:5")) == "dark" && Status(app.Find("bar.tray.n:6")) == "normal", 4000), "the tones are not light, dark and normal");
        FrameProbe.CursorAway();
        Plates(app, "light", white: true, black: false);
        Theme(app, env, "dark");
        Plates(app, "dark", white: false, black: true);
        Theme(app, env, "light");
        Plates(app, "light again", white: true, black: false);
    }

    /// The tile's rim (between the 16 px picture and the 20 px tile's edge) against the same spot of the blue icon, which never has a plate.
    static void Plates(BarApp app, string step, bool white, bool black)
    {
        string said = "";
        bool ok = Host.Until(() => {
            double bare = Rim(app, "n:6"), w = Math.Abs(Rim(app, "n:1") - bare), b = Math.Abs(Rim(app, "n:5") - bare);
            said = $"bare rim {bare:0}, the white icon's differs by {w:0}, the black one's by {b:0}";
            return w > 40 == white && b > 40 == black;
        }, 5000);
        Console.WriteLine($"{step}: {said}");
        Host.Screenshot("tray-plates-" + step.Replace(' ', '-'));
        Assert.IsTrue(ok, $"{step}: the plate should be under the white icon: {white}, under the black one: {black}; {said}");
    }

    static double Rim(BarApp app, string id)
    {
        var r = app.Find("bar.tray." + id).BoundingRectangle;
        double s = r.Width / 26.0;
        int x = (int)Math.Round(r.Left + 4 * s), y = (int)Math.Round(r.Top + 13 * s);
        using var bmp = new Bitmap(1, 3, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(x, y - 1, 0, 0, bmp.Size);
        double sum = 0;
        for (int i = 0; i < 3; i++) { var c = bmp.GetPixel(0, i); sum += 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B; }
        return sum / 3;
    }

    /// theme.set {mode} from a second start in the same profile, which hands its ask to the running app and exits.
    static void Theme(BarApp app, Dictionary<string, string> env, string mode)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", "--theme=light", "--test-theme=" + mode }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        foreach (var (k, v) in env) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (theme " + mode + ") did not exit");
    }

    [TestMethod]
    public void An_unreadable_tray_leaves_the_strip_empty_and_more_says_why()
    {
        const string why = "the taskbar did not answer";
        var (app, dir, _) = Launch("tray-unavailable", "{\"status\":\"unavailable\",\"reason\":\"" + why + "\",\"items\":[" + Item("n:1", "Sync", null) + "]}");
        using var bar = app;
        Assert.IsTrue(FrameProbe.LogHas(dir, "tray: the strip is empty: " + why, 15000), "the strip did not say why it is empty. Log:\n" + Tail(dir));
        Assert.IsNull(app.TryFind("bar.tray.n:1", 500), "an icon is on the strip of an unreadable tray");
        QsClick.Click(app.Find("bar.more"));
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: More")), 3000), "More did not open. Log:\n" + Tail(dir));
        var line = Host.Until(() => Host.Uia.FromHandle(h).FindFirstDescendant(cf => cf.ByAutomationId("more.prob.tray")), 3000);
        Assert.IsNotNull(line, "More has no line about the tray");
        Assert.AreEqual("Tray icons not shown", line!.Name);
        Assert.AreEqual(why, Help(line));
    }
}
