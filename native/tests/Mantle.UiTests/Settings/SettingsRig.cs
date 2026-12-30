using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>
/// A test Mantle, with the made-up Settings pages unless told not to (MANTLE_SETTINGS_TEST_PAGES=1, Mantle.Core SettingsTestPages.cs), and the
/// Settings window in it, used as a person uses it: Win+I (a second start's --test-chord), the real wheel, mouse and
/// keyboard. The made-up pages change things in memory only; their Mantle rows change the TEST profile's files, which are
/// read back here. Never %APPDATA%\mantle, and nothing of Windows is changed or opened.
/// </summary>
sealed class SettingsRig : IDisposable
{
    public const string Title = "Mantle Settings";
    public readonly BarApp App;
    public readonly string Ud;
    /// Where screenshots are saved to when <c>shots</c> is asked for; "" = the profile says nothing about it.
    public readonly string Folder = "";
    public AutomationElement W = null!;
    public IntPtr Hwnd;

    /// <param name="madeUp">the made-up pages too; without them it is the list of pages a person has.</param>
    /// <param name="shots">a folder of its own is already chosen for screenshots, as Electron would have saved it.</param>
    /// <param name="env">more of the app's environment.</param>
    public SettingsRig(string profile, string theme, bool madeUp = true, bool shots = false, IReadOnlyDictionary<string, string>? env = null)
    {
        Win32.DpiAware();
        Ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        if (Directory.Exists(Ud)) Directory.Delete(Ud, true);
        Directory.CreateDirectory(Path.Combine(Ud, "features"));
        File.WriteAllText(Path.Combine(Ud, "features.json"), "{}");
        if (shots)
        {
            Folder = Ud + "-shots";
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Ud, "features", "screenshot.json"), "{\"saveDir\":" + JsonSerializer.Serialize(Folder) + "}");
        }
        Mouse.Position = new Point(5, 700);
        var all = env == null ? new Dictionary<string, string>() : new Dictionary<string, string>(env);
        if (madeUp) all["MANTLE_SETTINGS_TEST_PAGES"] = "1";
        App = BarApp.Launch(profile, theme, env: all);
    }

    public string Log
    {
        get
        {
            try
            {
                using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new StreamReader(fs, Encoding.UTF8).ReadToEnd();
            }
            catch (IOException) { return ""; }
        }
    }

    public string Tail() { var l = Log; return l.Length > 1800 ? l[^1800..] : l; }

    /// Win+I, as a second start hands it over.
    public void WinI()
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={Ud}", "--test-chord=Win+I" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not exit in 20 s");
    }

    public bool Up => Win32.WindowsOf(App.Proc.Id, Title).Count > 0;

    public void Open()
    {
        WinI();
        Assert.IsTrue(Host.Until(() => (Hwnd = Win32.WindowsOf(App.Proc.Id, Title).FirstOrDefault()) != IntPtr.Zero, 15000), "Win+I opened no Mantle Settings:\n" + Tail());
        W = Host.Uia.FromHandle(Hwnd);
        El("settings.side.home", 8000);
        Thread.Sleep(700);                                                 // the open motion ends
        Front();
    }

    /// The window is in front with the keyboard in it: by itself, as the real one is, or asked of Windows here. Without it every
    /// key a test presses goes elsewhere, so that ends the test here with its reason.
    public void Front()
    {
        if (!Host.Until(() => Win32.GetForegroundWindow() == Hwnd, 1500) && !ZOrder.Foreground(Hwnd))
            Assert.Fail("Mantle Settings did not come to the front, so no key reaches it\n" + Tail());
        if (!Host.Until(HasKeys, 4000)) Assert.Fail("Mantle Settings is in front, but nothing in it has the keyboard\n" + Tail());
    }

    bool HasKeys()
    {
        try { return Host.Uia.FocusedElement()?.Properties.ProcessId.ValueOrDefault == App.Proc.Id; }
        catch (Exception e) when (BarApp.Gone(e)) { return false; }
    }

    public AutomationElement? Try(string id)
    {
        try { return W.FindFirstDescendant(cf => cf.ByAutomationId(id)); }
        catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    public AutomationElement El(string id, int ms = 4000)
    {
        var e = Host.Until(() => Try(id), ms);
        if (e == null) Assert.Fail($"no {id} in Mantle Settings; it has: {string.Join(", ", Ids())}\n{Tail()}");
        return e!;
    }

    /// Every settings.* id there is now; one that goes away while it is read is left out.
    public List<string> Ids()
    {
        var ids = new List<string>();
        foreach (var e in W.FindAllDescendants())
        {
            try { if (e.Properties.AutomationId.ValueOrDefault is { } s && s.StartsWith("settings.", StringComparison.Ordinal)) ids.Add(s); }
            catch (Exception x) when (BarApp.Gone(x)) { }
        }
        return ids;
    }

    /// The real wheel until it is wholly inside what scrolls it (the page, or the sidebar for one of its sections).
    public AutomationElement See(string id)
    {
        El(id);
        bool side = id.StartsWith("settings.side.", StringComparison.Ordinal);
        var isl = El("settings.island").BoundingRectangle;
        var page = El("settings.page").BoundingRectangle;
        var box = side ? Rectangle.FromLTRB(isl.Left, page.Top, page.Left, isl.Bottom) : page;
        // the page's left edge is bare: no slider or list there takes the wheel
        ShotApp.MoveTo(new Point(side ? box.Left + box.Width / 2 : box.Left + 6, box.Top + box.Height / 2));
        Rectangle r = default;
        // what is scrolled out of view has no place at all, whether it is above or below: down to the end first, then up
        bool down = true;
        int downs = 0, ups = 0;
        var way = new List<string> { "at the start " + Scroller(id).Words };
        for (int i = 0; i < 120; i++)
        {
            r = El(id).BoundingRectangle;
            if (r.IsEmpty && Scroller(id) is { At: { } at } end && (down ? at >= 99.5 : at <= .5))
            {
                // the last turn may still have been moving it when its place was read: look again before turning round
                Thread.Sleep(150);
                r = El(id).BoundingRectangle;
                if (r.IsEmpty) { down = !down; way.Add($"{(down ? "down" : "up")} from turn {i} at {end.Words}"); }
            }
            bool under = r.IsEmpty ? down : r.Bottom > box.Bottom - 4, over = r.IsEmpty ? !down : r.Top < box.Top + 4;
            if (!under && !over) { Thread.Sleep(150); if (El(id).BoundingRectangle == r) return El(id); continue; }
            if (under) downs++; else ups++;
            FrameProbe.Wheel(under ? -1 : 1);                               // FlaUI's own Mouse.Scroll(-1) sends nothing on .NET 9 and later
            Thread.Sleep(140);
        }
        way.Add("at the end " + Scroller(id).Words);
        var p = Mouse.Position;
        var top = FrameProbe.TopAt(p.X, p.Y);
        string whose = top == Hwnd ? "Settings' own" : Win32.PidOf(top) == App.Proc.Id ? "another one of Mantle's" : "another program's";
        Assert.Fail($"the wheel never brought {id} into view: it is at {r}, between {box.Top} and {box.Bottom}; {downs} turns down, {ups} up; " +
            $"what scrolls it: {string.Join(", ", way)}; the pointer is at {p}, over a {Win32.ClassOf(top)} window, {whose}\n{Tail()}");
        return null!;
    }

    /// How far down what scrolls it is, in percent, and that in words; no number when nothing round it scrolls or it did not say.
    (double? At, string Words) Scroller(string id)
    {
        try
        {
            for (var e = Try(id)?.Parent; e != null; e = e.Parent)
                if (e.Patterns.Scroll.PatternOrDefault is { } s && s.VerticallyScrollable.ValueOrDefault)
                    return s.VerticalScrollPercent.TryGetValue(out double at) && at >= 0 ? (at, $"{at:0.0}%") : (null, "a scroller that gave no percent");
        }
        catch (Exception x) when (BarApp.Gone(x)) { return (null, "a scroller that went away while it was read"); }
        return (null, "no scroller found");
    }

    /// A real press in the middle of it, scrolled into view first when it is in the page or the sidebar.
    public void Press(string id, bool scroll = true)
    {
        var r = (scroll ? See(id) : El(id)).BoundingRectangle;
        var p = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        ShotApp.MoveTo(p);
        Mouse.Click(p);
        ShotApp.MoveTo(new Point(p.X, p.Y + 1), 1);
    }

    public void Key(VirtualKeyShort k, int times = 1)
    {
        for (int i = 0; i < times; i++) { Keyboard.Type(k); Thread.Sleep(150); }
    }

    public void Chord(VirtualKeyShort with, VirtualKeyShort k)
    {
        Keyboard.Press(with);
        try { Keyboard.Type(k); } finally { Keyboard.Release(with); }
        Thread.Sleep(150);
    }

    /// The made-up section's pages, by the sidebar and its own list.
    public void Kinds(string page)
    {
        Press("settings.side.kinds");
        Press("settings.page.kinds." + page);
        Heading(page switch { "rows" => "Every kind of row", "pictures" => "Pictures and lists", _ => "A read that fails first" });
    }

    public void Heading(string want) => Is(() => Name("settings.heading"), want, "the page's title");

    public string Name(string id)
    {
        try { return Try(id)?.Properties.Name.ValueOrDefault ?? ""; }
        catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    /// Why a row did not do it, and its other lines (what a screen reader hears after it: the ItemStatus of its control, or
    /// of the row itself when it has none).
    public string Status(string row)
    {
        try { return (Try("settings.row." + row) ?? Try("settings.group." + row))?.Properties.ItemStatus.ValueOrDefault ?? ""; }
        catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    public void Says(string row, string part) =>
        Assert.IsTrue(Host.Until(() => Status(row).Contains(part, StringComparison.Ordinal), 5000), $"{row} says \"{Status(row)}\", without \"{part}\"\n{Tail()}");

    public bool On(string id) => El(id).Patterns.Toggle.Pattern.ToggleState.Value == FlaUI.Core.Definitions.ToggleState.On;
    public void Turns(string id, bool on, string what) => Assert.IsTrue(Host.Until(() => On(id) == on, 5000), $"{what}: {id} is {(on ? "off" : "on")}\n{Tail()}");
    public string Typed(string id) => El(id).AsTextBox().Text;
    public bool HasFocus(string id) { try { return Try(id)?.Properties.HasKeyboardFocus.ValueOrDefault == true; } catch (Exception e) when (BarApp.Gone(e)) { return false; } }
    public void Focused(string id, string what) => Assert.IsTrue(Host.Until(() => HasFocus(id), 3000), $"{what}: the focus is on \"{FocusId()}\", not on {id}\n{Tail()}");
    static string FocusId() { try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception e) when (BarApp.Gone(e)) { return "(gone)"; } }

    /// A value of features\<name>.json as it is written in the file, "" = the key (or the file) is not there.
    public string Saved(string name, string key) => In(Path.Combine(Ud, "features", name + ".json"), key);
    public string Switch(string name) => In(Path.Combine(Ud, "features.json"), name);

    static string In(string file, string key)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(file));
            return d.RootElement.TryGetProperty(key, out var v) ? v.GetRawText() : "";
        }
        catch (IOException) { return ""; }
        catch (JsonException) { return "(half written)"; }
    }

    public void Is(Func<string> read, string want, string what) =>
        Assert.IsTrue(Host.Until(() => read() == want, 5000), $"{what}: \"{read()}\", not \"{want}\"\n{Tail()}");

    public Rectangle Bounds => ShotApp.RectOf(Hwnd);
    public double Scale => Win32.GetDpiForWindow(Hwnd) / 96.0;

    /// The window's size in DIP, as a drag of its edge would set it (Windows asks the window for its smallest size here too).
    public void Size(int w, int h)
    {
        SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, (int)(w * Scale), (int)(h * Scale), 0x0002 | 0x0004 | 0x0010);   // no move, no z-order, no activation
        Thread.Sleep(500);
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);

    public void Dispose() => App.Dispose();
}
