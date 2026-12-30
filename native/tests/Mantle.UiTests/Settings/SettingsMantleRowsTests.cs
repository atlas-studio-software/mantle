using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>What only the screen can prove of Mantle's own Settings pages: where the keyboard lands, what a found row looks
/// like, the mouse's Back, the banner, the pictures and the window that is kept ready.</summary>
[TestClass]
public class SettingsMantleRowsTests
{
    [TestMethod]
    public void A_found_row_is_opened_by_the_keyboard_lit_for_a_moment_and_Back_leaves_the_results()
    {
        using var k = new SettingsRig("settings-found", "light");
        k.Open();
        k.Press("settings.find", scroll: false);
        Keyboard.Type("cursor");
        k.El("settings.found.ex.toggle");
        k.Is(() => k.Name("settings.heading"), "Results for \u201Ccursor\u201D", "the results' title");
        Host.Screenshot("settings-found-light");
        k.Press("settings.back", scroll: false);                           // out of the results, not out of the page behind them
        k.Heading("Home");
        k.Is(() => k.Typed("settings.find"), "", "Back out of the results");

        k.Press("settings.find", scroll: false);
        Keyboard.Type("zqxzqx");
        k.Is(() => k.Name("settings.nomatch"), "Nothing in Mantle Settings matches zqxzqx.", "a search that finds nothing");
        k.El("settings.nomatch.windows");
        k.Press("settings.nomatch.clear", scroll: false);
        k.Heading("Home");

        // where the row and the one under it stand, read before: its light lasts 1.6 s
        k.Kinds("rows");
        Point In(string row) { var r = k.El("settings.group." + row).BoundingRectangle; return new Point(r.Left + (int)(8 * k.Scale), r.Top + r.Height / 2); }
        Point one = In("ex.toggle"), two = In("ex.refuse");
        int Lit() => Far(ShotApp.Px(one.X, one.Y), ShotApp.Px(two.X, two.Y));
        Assert.IsTrue(Host.Until(() => Lit() <= 1, 3000), $"the two rows differ by {Lit()} before one is lit");
        k.Press("settings.side.home");                                     // the sidebar was scrolled down to the last section
        k.Heading("Home");

        k.Press("settings.find", scroll: false);
        Keyboard.Type("hide the pointer");
        k.El("settings.found.ex.toggle");
        k.Key(VirtualKeyShort.DOWN);
        k.Focused("settings.found.ex.toggle", "Down out of the field");
        Keyboard.Type(VirtualKeyShort.ENTER);
        Assert.IsTrue(Host.Until(() => k.Name("settings.heading") == "Every kind of row" && Lit() >= 4, 1600), $"the row the result names is not lit: {Lit()}\n{k.Tail()}");
        Host.Screenshot("settings-lit-light");
        k.Focused("settings.row.ex.toggle", "the row the result names");
        Assert.IsTrue(Host.Until(() => Lit() <= 1, 5000), $"the row stays lit: {Lit()}\n{k.Tail()}");
        Assert.IsFalse(k.On("settings.row.ex.toggle"), "opening the row turned its switch");
    }

    [TestMethod]
    public void The_mouse_and_browser_keys_go_back_and_forward()
    {
        using var k = new SettingsRig("settings-side-buttons", "dark");
        k.Open();
        k.Kinds("rows");
        var page = k.El("settings.page").BoundingRectangle;
        var bare = new Point(page.Left + 6, page.Top + page.Height / 2);
        ShotApp.MoveTo(bare);
        Mouse.Click(bare, MouseButton.XButton1);
        Assert.IsTrue(Host.Until(() => k.Name("settings.heading") != "Every kind of row", 4000), "the mouse's Back button did nothing\n" + k.Tail());
        Mouse.Click(bare, MouseButton.XButton2);
        k.Heading("Every kind of row");
        k.Key(VirtualKeyShort.BROWSER_BACK);
        Assert.IsTrue(Host.Until(() => k.Name("settings.heading") != "Every kind of row", 4000), "the Back key did nothing\n" + k.Tail());
        k.Key(VirtualKeyShort.BROWSER_FORWARD);
        k.Heading("Every kind of row");
    }

    [TestMethod]
    public void A_link_under_the_page_opens_Mantles_own_page_and_one_to_a_row_that_is_gone_says_so_until_dismissed()
    {
        using var k = new SettingsRig("settings-links", "light");
        k.Open();
        string link = "";
        Assert.IsTrue(Host.Until(() => (link = Enumerable.Range(0, 8).Select(i => "settings.more." + i).FirstOrDefault(id => k.Name(id).StartsWith("Personalization", StringComparison.Ordinal)) ?? "") != "", 6000),
            "Home has no link to Personalization: " + string.Join(", ", Enumerable.Range(0, 8).Select(i => k.Name("settings.more." + i))));
        k.Press(link);
        k.Heading("Background");                                           // the section's first page
        Assert.IsTrue(k.On("settings.side.personalization"), "the link did not go to Mantle's own section");

        k.Kinds("late");
        k.Press("settings.row.ex.lost");
        k.Heading("Every kind of row");
        k.Is(() => k.Name("settings.said"), "That setting is not on this page right now: Mantle did not report it", "a row that never came");
        Host.Screenshot("settings-banner-light");
        k.Press("settings.said.close", scroll: false);
        Assert.IsTrue(Host.Until(() => k.Name("settings.said") == "", 4000), "Dismiss left the banner there\n" + k.Tail());
        k.Heading("Every kind of row");
    }

    [TestMethod]
    public void Esc_closes_what_a_row_has_open_puts_the_focus_back_and_keeps_the_window()
    {
        using var k = new SettingsRig("settings-esc", "dark");
        k.Open();
        k.Kinds("pictures");
        k.Press("settings.item.ex.nets.n1.open");
        k.Press("settings.row.ex.password");
        k.Focused("settings.row.ex.password", "a press on the field");
        k.Key(VirtualKeyShort.ESCAPE);
        Assert.IsTrue(Host.Until(() => k.Try("settings.row.ex.password") is null or { IsOffscreen: true }, 4000), "Esc left the network open\n" + k.Tail());
        k.Focused("settings.item.ex.nets.n1.open", "Esc");
        Assert.IsTrue(k.Up, "Esc closed the window");

        k.Kinds("rows");
        k.See("settings.group.ex.status");
        k.Is(() => k.Name("settings.group.ex.status"), "Pen", "a status row's name");
        k.Is(() => k.Name("settings.value.ex.status"), "Connected", "a status row's value");
    }

    [TestMethod]
    public void Kept_ready_the_window_is_only_hidden_and_not_kept_it_is_gone()
    {
        using var k = new SettingsRig("settings-kept", "light");
        const string row = "settings.row.mantle.keepready.settings";
        k.Open();
        k.Press("settings.side.mantle");
        k.Press(row);
        k.Turns(row, true, "keep Settings ready");
        Assert.IsTrue(Host.Until(() => Kept(k) == "true", 5000), "keep-ready.json says " + Kept(k));
        k.Press("settings.close", scroll: false);
        Assert.IsTrue(Host.Until(() => !k.Up, 6000), "Close left it on the screen\n" + k.Tail());
        Host.LogContains(() => k.Log, "hidden: keep ready is on", "Close");
        var was = k.Hwnd;
        Assert.IsTrue(Win32.IsWindow(was), "Close ended the window that was to be kept ready\n" + k.Tail());

        k.Open();
        Assert.AreEqual(was, k.Hwnd, "a second window was made though one was kept ready");
        k.Heading("Home");
        k.Press("settings.side.mantle");
        k.Press(row);
        k.Turns(row, false, "stop keeping Settings ready");
        k.Press("settings.close", scroll: false);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindow(was), 6000), "it is still there, hidden, after keep ready was turned off\n" + k.Tail());
    }

    [TestMethod]
    public void It_stands_in_the_taskbar_as_Mantle_Settings_with_its_own_icon_and_the_keyboard()
    {
        using var k = new SettingsRig("settings-identity", "dark");
        k.Open();                                                          // in front with the keyboard in it, or it fails there
        Assert.AreEqual("Mantle.Settings", AppId(k.Hwnd));
        Assert.AreNotEqual(IntPtr.Zero, Icon(k.Hwnd), "the window has no icon");
        foreach (var bad in new[] { "no icon of its own", "icon was not set", "taskbar identity was not set", "no keyboard focus" })
            Assert.IsFalse(k.Log.Contains(bad, StringComparison.Ordinal), "the log says: " + bad + "\n" + k.Tail());
        Assert.IsTrue(k.Log.Contains("takes the keyboard", StringComparison.Ordinal), "the log does not say it takes the keyboard\n" + k.Tail());
    }

    [TestMethod]
    public void The_background_is_a_wide_picture_the_account_a_round_one_and_each_font_is_shown_in_its_own_face()
    {
        using var k = new SettingsRig("settings-pictures", "light");
        k.Open();
        k.Kinds("pictures");
        var round = k.See("settings.picture.ex.picture").BoundingRectangle;
        Assert.IsTrue(Near(round.Width, 96 * k.Scale) && Near(round.Height, 96 * k.Scale), $"the account's picture is {round.Size} at {k.Scale}");
        var wide = k.See("settings.picture.ex.wall").BoundingRectangle;
        Assert.IsTrue(Near(wide.Width, 320 * k.Scale) && Near(wide.Height, 180 * k.Scale), $"the background's picture is {wide.Size} at {k.Scale}");
        Assert.IsTrue(Host.Until(() => Colours(wide) > 8, 5000), $"the picture is not drawn: {Colours(wide)} colours in it\n{k.Tail()}");
        Host.Screenshot("settings-picture-wide-light");

        k.See("settings.row.ex.fonts");
        var a = Ink(k, "settings.font.Consolas");
        var b = Ink(k, "settings.font.Georgia");
        Host.Screenshot("settings-fonts-light");
        Assert.IsTrue(a.Zip(b).Count(p => Math.Abs(p.First - p.Second) > 40) > 40, "two fonts look the same: the sample is not written in its own face");
    }

    [TestMethod]
    public void The_accent_now_in_use_stands_beside_its_choice()
    {
        using var k = new SettingsRig("settings-accent", "dark");
        k.Open();
        k.Press("settings.side.personalization");
        k.Press("settings.page.personalization.colors");
        const string spot = "settings.accent.personalization.colors.accent-mode";
        var r = k.See(spot).BoundingRectangle;
        Assert.IsTrue(Near(r.Width, 16 * k.Scale) && Near(r.Height, 16 * k.Scale), $"the spot is {r.Size} at {k.Scale}");
        (byte, byte, byte) In() { var s = k.El(spot).BoundingRectangle; return ShotApp.Px(s.Left + s.Width / 2, s.Top + s.Height / 2); }
        (byte, byte, byte) By() { var s = k.El(spot).BoundingRectangle; return ShotApp.Px(s.Left - (int)(6 * k.Scale), s.Top + s.Height / 2); }
        Assert.IsTrue(Far(In(), By()) > 40, $"the spot is {In()} on {By()}: not the accent\n{k.Tail()}");
        Host.Screenshot("settings-accent-dark");
    }

    static string Kept(SettingsRig k)
    {
        try { return System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(k.Ud, "keep-ready.json"))).RootElement.TryGetProperty("keepReady.settings", out var v) ? v.GetRawText() : ""; }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { return "(" + e.GetType().Name + ")"; }
    }

    static bool Near(double a, double b) => Math.Abs(a - b) <= 2;
    static int Far((byte B, byte G, byte R) a, (byte B, byte G, byte R) b) => Math.Max(Math.Abs(a.B - b.B), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.R - b.R)));

    /// How many different colours are in it.
    static int Colours(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        var seen = new HashSet<int>();
        for (int i = 0; i < px.Length; i += 4) seen.Add(px[i] >> 3 | px[i + 1] >> 3 << 5 | px[i + 2] >> 3 << 10);
        return seen.Count;
    }

    /// The upper half of a font's line (its sample; its name stands under it), as brightness.
    static int[] Ink(SettingsRig k, string id)
    {
        var r = k.See(id).BoundingRectangle;
        int x = r.X + (int)(16 * k.Scale), w = (int)(160 * k.Scale), h = (int)(32 * k.Scale);
        var px = Win32.Grab(x, r.Y + (int)(6 * k.Scale), w, h);
        return Enumerable.Range(0, w * h).Select(i => (px[i * 4] + px[i * 4 + 1] + px[i * 4 + 2]) / 3).ToArray();
    }

    /// What Windows groups the window's taskbar button by (PKEY_AppUserModel_ID; 4: what a pin of it is called), read from outside the app.
    internal static string AppId(IntPtr hwnd, uint id = 5)
    {
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(hwnd, new Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), out IPropertyStore store));
        var key = new PropKey { Set = new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), Id = id };
        try
        {
            Marshal.ThrowExceptionForHR(store.GetValue(ref key, out var v));
            try { return v.Type == 31 ? Marshal.PtrToStringUni(v.Text) ?? "" : $"(type {v.Type})"; } finally { PropVariantClear(ref v); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    internal static IntPtr Icon(IntPtr hwnd)
    {
        for (int size = 0; size <= 2; size++)
            if (SendMessageTimeoutW(hwnd, 0x007F, size, 0, 2, 2000, out var icon) != 0 && icon != 0) return icon;   // WM_GETICON
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Set; public uint Id; }
    [StructLayout(LayoutKind.Sequential)] struct PropValue { public ushort Type, A, B, C; public IntPtr Text, More; }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint i, out PropKey key);
        [PreserveSig] int GetValue(ref PropKey key, out PropValue v);
        [PreserveSig] int SetValue(ref PropKey key, ref PropValue v);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, in Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropValue v);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(IntPtr hwnd, uint msg, nint w, nint l, uint flags, uint ms, out nint result);
}
