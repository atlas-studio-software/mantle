using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clipboard;

/// <summary>
/// The clipboard panel, slice 2: every control pressed for real (paste, pin, delete, Clear all, the filter, the keys), and
/// every state it can be in (a failed act, a missing picture, the banners, no keyboard). The history is a file this test
/// writes (MANTLE_TEST_CLIP as an object, ClipSource.cs), read again at each open; a paste is always a dry run, and the
/// clipboard of the machine is never touched (its sequence number is compared).
/// </summary>
[TestClass]
public partial class ClipboardPanelTests
{
    const string Marker = "Zqx-private-7731";                               // stands for copied text: it may never be in a log

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, InputIn[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint f);
    struct RC { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct MouseIn { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct InputIn { public uint Type; public MouseIn Mi; }

    /// A real pointer move in small steps: WinUI hears no pointer from a SetCursorPos jump.
    static void PointTo(Point p)
    {
        var from = Mouse.Position;
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        for (int i = 1; i <= 10; i++)
        {
            int x = from.X + (p.X - from.X) * i / 10, y = from.Y + (p.Y - from.Y) * i / 10;
            SendInput(1, [new InputIn { Mi = new MouseIn { Dx = (x * 65535 + sw / 2) / (sw - 1), Dy = (y * 65535 + sh / 2) / (sh - 1), Flags = 0x8001 } }], Marshal.SizeOf<InputIn>());
            Thread.Sleep(15);
        }
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static Dictionary<string, object?> Text(int id, string text, bool pinned = false, int minutes = 1) => new()
    {
        ["id"] = "c" + id, ["kind"] = "text", ["ts"] = Now - minutes * 60_000L, ["pinned"] = pinned, ["bytes"] = text.Length * 2, ["rich"] = false,
        ["chars"] = text.Length, ["lines"] = text.Split('\n').Length, ["text"] = text,
    };

    static Dictionary<string, object?> Image(int id, int w, int h, string? thumb) => new()
    { ["id"] = "c" + id, ["kind"] = "image", ["ts"] = Now - 120_000L, ["pinned"] = false, ["bytes"] = 48_000, ["w"] = w, ["h"] = h, ["thumb"] = thumb };

    static Dictionary<string, object?> FilesOf(int id, params string[] names) => new()
    {
        ["id"] = "c" + id, ["kind"] = "files", ["ts"] = Now - 180_000L, ["pinned"] = false, ["bytes"] = 200, ["count"] = names.Length,
        ["files"] = names.Select(n => new Dictionary<string, object?> { ["name"] = n, ["path"] = @"X:\sample\" + n }).ToArray(),
    };

    static string Png(int w, int h)
    {
        using var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.SteelBlue); g.FillEllipse(Brushes.Gold, w / 4, h / 4, w / 2, h / 2); }
        using var ms = new MemoryStream();
        b.Save(ms, ImageFormat.Png);
        return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
    }

    sealed class Rig : IDisposable
    {
        public BarApp App = null!;
        public IntPtr H;
        public AutomationElement Win = null!;
        public Dictionary<string, object?> Held = [];
        string _profile = "";
        readonly string _file = Path.Combine(Path.GetTempPath(), "mantle-clip-panel-" + Guid.NewGuid().ToString("N")[..6] + ".json");

        public void Save() => File.WriteAllText(_file, JsonSerializer.Serialize(Held));
        public string Log
        {
            get
            {
                try
                {
                    using var fs = new FileStream(Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + _profile, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return new StreamReader(fs).ReadToEnd();
                }
                catch (IOException) { return ""; }
            }
        }
        string Tail => string.Join("\n", Log.Split('\n').TakeLast(25));
        public int Times(string s) => Log.Split(s).Length - 1;

        /// hold: MANTLE_TEST_CLIP_HOLD: the rows below the edge wait until something needs them, so a test's key is sure to be early.
        /// keys: MANTLE_TEST_CLIP_KEYS: "1" the panel takes the keyboard as in a live run, "refused" as if Windows refused it.
        public static Rig Up(string profile, object[] items, string theme = "dark", string keys = "1", bool open = true, bool hold = false)
        {
            var r = new Rig { _profile = profile };
            r.Held["items"] = items;
            r.Save();
            r.App = BarApp.Launch(profile, theme, env: new Dictionary<string, string> { ["MANTLE_TEST_CLIP"] = r._file, ["MANTLE_TEST_CLIP_KEYS"] = keys, ["MANTLE_TEST_CLIP_HOLD"] = hold ? "1" : "0" });
            if (open) r.Open();
            return r;
        }

        public bool Up_ => ClipboardSurfaceTests.Shown(App) != IntPtr.Zero;

        /// Win+V with the pointer in the clear part of the screen (the panel opens at it), then a click into the filter: the
        /// runner may refuse the panel the foreground, a real click gives it the keyboard.
        public void Open(bool click = true)
        {
            var mon = Win32.MonitorRect(App.Hwnd);
            PointTo(new Point(mon.Left + (mon.Right - mon.Left) / 2, mon.Top + 200));
            Win = ClipboardSurfaceTests.Open(App);
            H = ClipboardSurfaceTests.Shown(App);
            Host.Until(() => El("clip.q") != null, 3000);
            Thread.Sleep(350);                                             // the pop-in, and the keyboard check
            if (!click) return;
            Click("clip.q");
            Is(() => Win32.GetForegroundWindow() == H, "a click on the filter did not give the panel the keyboard");
        }

        public void Closed(string why) { Is(() => !Up_, "the panel is still up"); Said("hidden (" + why + ")"); Thread.Sleep(300); }

        public AutomationElement? El(string id) => Win.FindFirstDescendant(cf => cf.ByAutomationId(id));
        public AutomationElement Get(string id) { Is(() => El(id) != null, "no " + id); return El(id)!; }
        public string Name(string id) => El(id)?.Properties.Name.ValueOrDefault ?? "";
        public string Typed => El("clip.q")?.AsTextBox().Text ?? "";
        public List<AutomationElement> Rows => Win.FindAllDescendants(cf => cf.ByClassName("ClipRow")).ToList();
        public List<string> Names => Rows.Select(e => e.Properties.Name.ValueOrDefault ?? "").ToList();
        public int Sel => Rows.FindIndex(x => x.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault);
        public static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
        public string Help(string id) => Get(id).Properties.HelpText.ValueOrDefault ?? "";
        public void Click(string id) { var p = Mid(Get(id)); PointTo(p); Thread.Sleep(60); Mouse.Click(p); Thread.Sleep(80); }
        public void Press(VirtualKeyShort k, int times = 1) { for (int i = 0; i < times; i++) { Keyboard.Type(k); Thread.Sleep(60); } }
        public void Chord(params VirtualKeyShort[] k) { Keyboard.TypeSimultaneously(k); Thread.Sleep(80); }
        public void Is(Func<bool> f, string what, int ms = 5000) => Assert.IsTrue(Host.Until(f, ms, 40), what + "\n" + (Up_ ? "rows: " + string.Join(" / ", Names) + "; chosen " + Sel : "(closed)") + "\n" + Tail);
        public void Said(string s, int ms = 5000) => Assert.IsTrue(Host.Until(() => Log.Contains(s), ms, 40), $"the log never said \"{s}\":\n" + Tail);
        public void NotTold() => Assert.IsFalse(Log.Contains(Marker), "copied text is in the log");
        /// No file of the run's own data folder carries the copied text (CLIP-031).
        public void NothingOnDisk()
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + _profile), "*", SearchOption.AllDirectories))
            {
                byte[] all;
                try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var ms = new MemoryStream(); fs.CopyTo(ms); all = ms.ToArray(); }
                catch (IOException) { continue; }
                Assert.IsFalse(all.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(Marker)) >= 0 || all.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(Marker)) >= 0, "copied text is on disk in " + Path.GetFileName(f));
            }
        }
        public void Dispose() { App.Dispose(); try { File.Delete(_file); } catch (IOException) { } }
    }

    [TestMethod]   // CLIP-013, 014, 017, 049, 052, 076
    public void Enter_and_a_click_paste_as_a_dry_run_and_the_panel_goes_first()
    {
        uint clipboard = GetClipboardSequenceNumber();
        using var r = Rig.Up("uitest-clip-paste", [Text(3, Marker + " one"), Text(2, "Bravo"), Text(1, "Charlie")]);
        r.Press(VirtualKeyShort.DOWN);
        r.Is(() => r.Sel == 1, "Down did not choose the second row");
        r.Press(VirtualKeyShort.RETURN);
        r.Closed("paste");
        r.Said("dry-run paste");

        r.Open();
        Assert.AreEqual(0, r.Sel, "a new open starts at the top");
        var p = Rig.Mid(r.Get("clip.row.0"));
        PointTo(p);
        Mouse.DoubleClick(p);                                              // two quick clicks are one paste
        r.Is(() => r.Times("dry-run paste") == 2, "a click on a row did not paste");
        r.Is(() => !r.Up_, "the panel is still up after a click on a row");
        Thread.Sleep(500);
        Assert.AreEqual(2, r.Times("dry-run paste"), "a double click pasted twice");
        Assert.AreEqual(2, r.Times(" rows; "), "one line for each open");
        r.NotTold();
        r.NothingOnDisk();
        Assert.AreEqual(clipboard, GetClipboardSequenceNumber(), "a test paste touched the clipboard");
    }

    [TestMethod]   // CLIP-039, 046, 066, 067
    public void Pin_by_button_P_and_Ctrl_P_and_Clear_all_leaves_the_pinned()
    {
        using var r = Rig.Up("uitest-clip-pin", [Text(4, "Alpha"), Text(3, "Papa two"), Text(2, "Charlie"), Text(1, "Delta")]);
        Assert.AreEqual("4 items", r.Name("clip.count"));
        Assert.AreEqual("Pin: keep it after Clear all and restarts (P)", r.Help("clip.pin.0"));
        Assert.AreEqual("Remove every item that is not pinned", r.Help("clip.clear"));
        r.Click("clip.pin.0");
        r.Is(() => r.Name("clip.count") == "4 items, 1 pinned", "the pin button did not pin: " + r.Name("clip.count"));
        Assert.AreEqual("Unpin", r.Name("clip.pin.0"));
        Assert.AreEqual("Unpin (P)", r.Help("clip.pin.0"));
        Assert.AreEqual(ToggleState.On, r.Get("clip.pin.0").Patterns.Toggle.Pattern.ToggleState.Value, "a pinned row's button is pressed");
        Assert.IsTrue(r.Up_, "the pin button also pasted");

        r.Click("clip.q");
        r.Press(VirtualKeyShort.HOME);
        r.Press(VirtualKeyShort.DOWN);
        r.Press(VirtualKeyShort.KEY_P);
        r.Is(() => r.Name("clip.count") == "4 items, 2 pinned", "P did not pin the chosen row: " + r.Name("clip.count"));
        Assert.AreEqual("", r.Typed, "P went into the filter");
        // a pinned row keeps its pin; its X only when it is chosen or under the pointer
        r.Is(() => r.El("clip.pin.0") != null && r.El("clip.del.0") == null, "row 0 is pinned and not chosen: pin yes, X no");
        r.Is(() => r.El("clip.del.1") != null, "the chosen pinned row has its X");

        Assert.AreEqual("P", r.Name("clip.foot.pin"));
        Keyboard.Type("pa");                                               // "p" pins while the filter is empty, so start with "/"
        r.Is(() => r.Name("clip.count") == "4 items, 1 pinned", "P did not unpin");
        r.Is(() => r.Typed == "a", "the filter has \"" + r.Typed + "\"");
        r.Is(() => r.Name("clip.foot.pin") == "Ctrl+P", "the footer still says P while filtering");
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_P);
        r.Is(() => r.Name("clip.count") == "4 items", "Ctrl+P did not unpin the first match: " + r.Name("clip.count"));
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_P);
        r.Is(() => r.Name("clip.count") == "4 items, 1 pinned", "Ctrl+P did not pin");

        r.Press(VirtualKeyShort.BACK);
        r.Is(() => r.Names.Count == 4, "the filter did not clear");
        r.Click("clip.clear");
        r.Is(() => r.Names.SequenceEqual(new[] { "Alpha" }), "Clear all did not leave exactly the pinned row");
        Assert.AreEqual("1 item, 1 pinned", r.Name("clip.count"));
        Assert.IsFalse(r.Get("clip.clear").IsEnabled, "Clear all is on with nothing to clear");
        r.Press(VirtualKeyShort.DOWN);                                     // the filter has the keyboard again
        Assert.IsTrue(r.Up_);
    }

    [TestMethod]   // CLIP-046, 061
    public void Delete_by_key_and_by_button_keeps_the_place_and_the_pointer_chooses_by_moving()
    {
        using var r = Rig.Up("uitest-clip-delete", [Text(5, "Alpha"), Text(4, "Bravo"), Text(3, "Charlie"), Text(2, "Delta"), Text(1, "Echo")]);
        r.Press(VirtualKeyShort.DOWN);
        r.Press(VirtualKeyShort.DELETE);
        r.Is(() => r.Names.SequenceEqual(new[] { "Alpha", "Charlie", "Delta", "Echo" }), "Del did not delete the chosen row");
        Assert.AreEqual(1, r.Sel, "the row that took its place is chosen");
        PointTo(Rig.Mid(r.Get("clip.row.2")));
        r.Is(() => r.Sel == 2, "moving the pointer onto a row did not choose it");
        r.Press(VirtualKeyShort.UP);
        r.Is(() => r.Sel == 1, "a resting pointer took the choice from the keys");
        PointTo(Rig.Mid(r.Get("clip.row.2")));
        r.Click("clip.del.2");
        r.Is(() => r.Names.SequenceEqual(new[] { "Alpha", "Charlie", "Echo" }), "the X did not delete its row");
        Assert.IsTrue(r.Up_, "the X also pasted");
        Assert.AreEqual("3 items", r.Name("clip.count"));
        // CLIP-047: Clear all by the keyboard alone
        r.Click("clip.q");
        r.Press(VirtualKeyShort.TAB);
        r.Press(VirtualKeyShort.SPACE);
        r.Is(() => r.Name("clip.empty.t") == "Nothing copied yet", "Tab and Space did not press Clear all: " + r.Name("clip.count"));
        Assert.AreEqual("", r.Typed, "Space went into the filter");
        Assert.IsTrue(r.Up_, "Clear all by the keyboard also pasted");
    }

    [TestMethod]   // CLIP-072; privacy
    public void A_failed_act_says_so_with_its_reason_and_the_log_never_has_the_copied_text()
    {
        using var r = Rig.Up("uitest-clip-fail", [Text(2, Marker + " one"), Text(1, Marker + " two")], open: false);
        r.Held["fail"] = new Dictionary<string, string> { ["clip.pin"] = "the pins file is locked", ["clip.delete"] = "the sidecar is busy", ["clip.clear"] = "the sidecar is busy", ["clip.paste"] = "the window you came from is gone" };
        r.Save();
        r.Open();
        r.Press(VirtualKeyShort.KEY_P);
        r.Is(() => r.Name("clip.note.t") == "That did not work. The pins file is locked.", "a failed pin says: " + r.Name("clip.note.t"));
        r.Press(VirtualKeyShort.DOWN);                                     // any key for the list puts it away
        r.Is(() => r.El("clip.note.t") == null, "the notice stayed after a key");
        r.Press(VirtualKeyShort.DELETE);
        r.Is(() => r.Name("clip.note.t") == "That did not work. The sidecar is busy.", "a failed delete says: " + r.Name("clip.note.t"));
        Assert.AreEqual(2, r.Names.Count, "a refused delete took the row away");
        r.Click("clip.clear");
        r.Is(() => r.El("clip.note.t") != null && r.Names.Count == 2, "a failed Clear all says nothing");
        r.Is(() => r.El("clip.note.t") == null, "the notice did not go by itself", 7000);

        // the panel is gone when a paste fails: it comes back to say so, and goes again
        r.Press(VirtualKeyShort.RETURN);
        r.Said("hidden (paste)");
        r.Is(() => r.Up_ && r.Name("clip.note.t") == "Not pasted. The window you came from is gone.", "a failed paste says: " + r.Name("clip.note.t"));
        r.Is(() => !r.Up_, "the notice's panel did not go", 9000);
        r.NotTold();
    }

    [TestMethod]   // CLIP-064
    public void Pictures_are_drawn_a_broken_one_says_so_and_files_show_three_names()
    {
        using var r = Rig.Up("uitest-clip-kinds", [Image(4, 640, 360, Png(160, 90)), Image(3, 200, 100, "data:image/png;base64,AAAA"), FilesOf(2, "Plan.txt", "Photos", "Notes.md", "More.csv", "Last.log"), Text(1, "  \n ")]);
        r.Is(() => r.El("clip.pic.0")?.ControlType == ControlType.Image, "the picture is not drawn");
        Assert.AreEqual("Picture, 640 by 360", r.Name("clip.pic.0"));
        r.Is(() => r.Name("clip.pic.1") == "This picture's preview could not be drawn", "a broken picture says: " + r.Name("clip.pic.1"));
        r.Said("a picture's preview could not be drawn");
        var words = r.Get("clip.row.2").FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name).ToList();
        foreach (var w in new[] { "Plan.txt", "Photos", "Notes.md", "+ 2 more" }) CollectionAssert.Contains(words, w, string.Join(" / ", words));
        CollectionAssert.DoesNotContain(words, "More.csv");
        Assert.AreEqual("Only spaces or line breaks", r.Names[3]);
        Assert.IsTrue(r.Get("clip.row.2").FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Any(t => t.Name == "Plan.txt" && (t.Properties.HelpText.ValueOrDefault ?? "").EndsWith("Plan.txt", StringComparison.Ordinal) && t.Properties.HelpText.Value.Length > 8), "a file's tooltip is not its path");
        // the pixels: gold on blue inside the picture's box
        var b = r.Get("clip.pic.0").BoundingRectangle;
        var px = Win32.Grab(b.X + b.Width / 2, b.Y + b.Height / 2, 2, 2);
        Assert.IsTrue(px[2] > 180 && px[1] > 150 && px[0] < 90, $"the middle of the picture is {px[2]},{px[1]},{px[0]}, not gold");
    }

    [TestMethod]   // CLIP-042, 055, 068, 069, 070, 071
    public void The_banner_and_the_empty_states_say_what_is_going_on()
    {
        using var r = Rig.Up("uitest-clip-banner", [Text(1, "Alpha")]);
        Assert.IsNull(r.El("clip.banner"), "a banner with nothing to say");
        Keyboard.Type("zz");
        r.Is(() => r.Name("clip.empty.t") == "Nothing matches “zz”", "no match says: " + r.Name("clip.empty.t"));
        Assert.AreEqual("Backspace edits the filter.", r.Name("clip.empty.x"));
        void Reopen(string banner, object? status, object? arm, string? armError = null)
        {
            r.Press(VirtualKeyShort.ESCAPE);
            r.Closed("esc");
            r.Held["status"] = status; r.Held["arm"] = arm;
            r.Held["fail"] = armError == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["clip.arm"] = armError };
            r.Save();
            r.Open();
            r.Is(() => r.Name("clip.banner") == banner, $"the banner says \"{r.Name("clip.banner")}\", not \"{banner}\"");
            Assert.AreEqual("", r.Typed, "the filter kept its words from the last open");
        }
        Reopen("Clipboard history is switched off in the Mantle tray menu.", new { mode = "off", stopped = true }, null);
        Reopen("Not recording new copies: the listener stopped.", new { mode = "off", error = "the listener stopped" }, null);
        Reopen("Pinned items: the saved pins could not be opened.", new { pinsError = "the saved pins could not be opened" }, null);
        Reopen("The window you came from runs as administrator. Windows does not let Mantle type into it: choose an item, then press Ctrl+V.", null, new { elevated = true, selfElevated = false });
        Reopen("Test mode: new copies are counted, not kept.", new { mode = "observe" }, null);
        Reopen("Mantle could not tell which window you came from (the sidecar is busy), so choosing an item will copy it but not paste it.", null, null, "the sidecar is busy");
        Reopen("Your last copy is not here: it is larger than the 4 MB an item can be.", new { stats = new { recent = new[] { new { result = "skipped", reason = "tooLarge" } } } }, null);

        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Held = new() { ["items"] = Array.Empty<object>(), ["fail"] = new { x = "" } };
        r.Save();
        r.Open();
        r.Is(() => r.Name("clip.empty.t") == "Nothing copied yet" && r.Name("clip.count") == "" && !r.Get("clip.clear").IsEnabled, "an empty history says: " + r.Name("clip.empty.t"));
        Assert.IsTrue(r.Name("clip.empty.x").EndsWith("in memory only; pinned items are saved, encrypted.", StringComparison.Ordinal), r.Name("clip.empty.x"));
        // a run without a pins file (Electron Mantle is running, say): neither the empty state nor the pin says "saved"
        foreach (bool some in new[] { false, true })
        {
            r.Press(VirtualKeyShort.ESCAPE);
            r.Closed("esc");
            r.Held["status"] = new { pinsSaved = false };
            r.Held["items"] = some ? [Text(1, "Alpha")] : Array.Empty<object>();
            r.Save();
            r.Open();
            if (some) Assert.AreEqual("Pin: keep it after Clear all, until Mantle closes (P)", r.Help("clip.pin.0"));
            else r.Is(() => r.Name("clip.empty.x").EndsWith("in memory only, and pinned items are kept only until Mantle closes this time.", StringComparison.Ordinal), "without a pins file it says: " + r.Name("clip.empty.x"));
        }
        r.Held["items"] = Array.Empty<object>();
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Held["fail"] = new Dictionary<string, string> { ["clip.list"] = "the sidecar did not answer" };
        r.Save();
        r.Open();
        r.Is(() => r.Name("clip.empty.t") == "The clipboard history could not be read" && r.Name("clip.empty.x") == "The sidecar did not answer.", $"a failed read says: {r.Name("clip.empty.t")} / {r.Name("clip.empty.x")}");
    }

    static object[] Many() => Enumerable.Range(1, 25).Select(i => (object)Text(60 - i, (i == 23 ? "papa " : "item ") + i, i == 24)).ToArray();
    static readonly string[] ManyNames = Enumerable.Range(1, 25).Select(i => (i == 23 ? "papa " : "item ") + i).ToArray();

    /// One wheel notch where the pointer is, down for -1.
    static void Notch(int by) => SendInput(1, [new InputIn { Mi = new MouseIn { Data = unchecked((uint)(by * 120)), Flags = 0x0800 } }], Marshal.SizeOf<InputIn>());

    [TestMethod]   // CLIP-062: the panel comes up with the rows it can show; whatever comes before the others are drawn has them all
    public void Keys_a_filter_and_the_wheel_that_come_before_the_last_rows_are_drawn_act_on_the_whole_list()
    {
        using var r = Rig.Up("uitest-clip-early", Many(), hold: true);
        void Partial(string when)
        {
            int n = r.Rows.Count;
            Assert.IsTrue(n is >= 3 and < 25 && r.Names.SequenceEqual(ManyNames.Take(n)), when + ": not the first rows only: " + string.Join(" / ", r.Names));
            Assert.IsTrue(r.Rows[^1].BoundingRectangle.Bottom >= r.Get("clip.foot.close").BoundingRectangle.Top - 20, when + ": the rows drawn before the show leave room under them");
            Assert.AreEqual("25 items, 1 pinned", r.Name("clip.count"), when);
        }
        void Whole(string when) => r.Is(() => r.Names.SequenceEqual(ManyNames), when + ": not the whole list, in its order");
        void Again() { r.Press(VirtualKeyShort.ESCAPE); r.Closed("esc"); r.Open(); }
        bool InView(string id) => r.Get(id).BoundingRectangle is var b && r.Get("clip.list").BoundingRectangle is var l && b.Height > 0 && b.Top >= l.Top && b.Bottom <= l.Bottom + 1;

        Partial("the open");
        r.Press(VirtualKeyShort.END);
        r.Is(() => r.Sel == 24, "an early End is not the last row");
        Whole("End");
        r.Is(() => InView("clip.row.24"), "the last row is not in view after an early End");
        Assert.IsNotNull(r.El("clip.pin.23"), "a pinned row drawn late has no pin");

        Again();                                                           // the next open starts over
        Partial("the second open");
        int page = 0;
        while (r.Rows.Count < 25 && page < 6) { r.Press(VirtualKeyShort.NEXT); page++; Assert.AreEqual(page * 4, r.Sel, "PageDown " + page); }
        Whole("PageDown");

        Again();
        Partial("the third open");
        Keyboard.Type("/papa");                                            // "/" first: a P by itself is the Pin key (CLIP-067)
        r.Is(() => r.Names.SequenceEqual(new[] { "papa 23" }), "an early filter does not find a row that was not drawn");
        Assert.AreEqual("25 items, 1 pinned", r.Name("clip.count"), "a filter typed early pinned something");
        r.Press(VirtualKeyShort.BACK, 4);
        Whole("the emptied filter");

        Again();
        Partial("the fourth open");
        PointTo(Rig.Mid(r.Get("clip.row.1")));
        var before = r.Rows.Take(3).Select(x => x.BoundingRectangle).ToList();
        Notch(1);                                                          // up, at the top: the rest is drawn and nothing scrolls
        Whole("the wheel");
        Assert.IsTrue(before.SequenceEqual(r.Rows.Take(3).Select(x => x.BoundingRectangle)), "the rows on screen moved when the rest came");

        Again();
        Partial("the fifth open");
        PointTo(Rig.Mid(r.Get("clip.row.1")));
        // until the last of ALL the rows is seen: the last one drawn early may be whole on the screen before the first notch
        for (int i = 0; i < 40 && !(r.El("clip.row.24") != null && InView("clip.row.24")); i++) { Notch(-1); Thread.Sleep(60); }
        Whole("the wheel down");
        r.Is(() => InView("clip.row.24"), "the wheel does not reach the last row");
        Assert.AreEqual(0, r.Times("dry-run paste"));
    }

    [TestMethod]   // CLIP-062
    public void The_last_rows_come_by_themselves_soon_after_the_open_and_a_quick_close_and_open_leaves_one_list()
    {
        using var r = Rig.Up("uitest-clip-late", Many(), open: false);
        for (int i = 0; i < 4; i++)
        {
            r.Win = ClipboardSurfaceTests.Open(r.App);                     // no waiting: the close can come before the last rows
            ClipboardSurfaceTests.Second(r.App, "--test-chord=Win+V");
            r.Is(() => !r.Up_, "Win+V did not close it");
        }
        r.Open(click: false);
        r.Is(() => r.Names.SequenceEqual(ManyNames), "not every row, once, in order", 1000);
        r.Said("more rows after the first frame");
        Assert.AreEqual(0, r.Sel);
        Assert.AreEqual(5, r.Times(" rows; "), "one line per open");
    }

    [TestMethod]   // CLIP-062, 067
    public void The_keys_move_and_slash_starts_a_filter_with_p()
    {
        using var r = Rig.Up("uitest-clip-keys", Enumerable.Range(1, 12).Select(i => (object)Text(20 - i, (i == 7 ? "papa " : "item ") + i)).ToArray());
        r.Press(VirtualKeyShort.NEXT);
        r.Is(() => r.Sel == 4, "PageDown moves by four");
        r.Press(VirtualKeyShort.END);
        r.Is(() => r.Sel == 11, "End is the last row");
        var list = r.Get("clip.list").BoundingRectangle;
        r.Is(() => r.Get("clip.row.11").BoundingRectangle is var b && b.Bottom <= list.Bottom + 1 && b.Top >= list.Top, "the chosen row is not in view");
        r.Press(VirtualKeyShort.HOME);
        r.Is(() => r.Sel == 0, "Home is the first row");
        Keyboard.Type("/");
        r.Is(() => r.Name("clip.foot.pin") == "Ctrl+P" && r.Typed == "", "\"/\" did not arm the filter: \"" + r.Typed + "\"");
        Keyboard.Type("papa");
        r.Is(() => r.Names.SequenceEqual(new[] { "papa 7" }), "the filter does not find it");
        Assert.AreEqual("12 items", r.Name("clip.count"), "P pinned while a filter was typed");
        foreach (var (verb, key) in new[] { ("choose", "↑↓"), ("paste", "Enter"), ("delete", "Del"), ("close", "Esc") }) Assert.AreEqual(key, r.Name("clip.foot." + verb));
        // closing forgets the filter's words, and that "/" armed it; nothing was pasted
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Open();
        Assert.IsTrue(r.Typed == "" && r.Names.Count == 12, "the filter kept its words");
        Keyboard.Type("/");
        r.Is(() => r.Name("clip.foot.pin") == "Ctrl+P", "\"/\" did not arm the filter");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Open();
        Assert.AreEqual("P", r.Name("clip.foot.pin"), "the filter stayed armed over a close");
        Assert.AreEqual(0, r.Times("dry-run paste"));
    }

    [TestMethod]   // CLIP-013, 014, 016
    public void A_click_in_another_window_closes_it_and_Esc_hands_the_keyboard_back()
    {
        using var other = new Host.Fixture("Clipboard neighbour", 20, 20, Host.Fixture.Native);
        using var r = Rig.Up("uitest-clip-blur", [Text(1, "Alpha")], open: false);
        GetWindowRect(other.Hwnd, out var o);
        void Neighbour() { ZOrder.Click(o.L + 60, o.T + 12); r.Is(() => Win32.GetForegroundWindow() == other.Hwnd, "the fixture never got the keyboard"); }
        Neighbour();
        r.Open(click: false);                                              // no click: the open itself gives it the keyboard
        r.Is(() => Win32.GetForegroundWindow() == r.H, "the panel was not given the keyboard");
        Keyboard.Type("al");
        r.Is(() => r.Typed == "al", "typing went somewhere else: \"" + r.Typed + "\"");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Said("gave the keyboard back to the window that had it");
        r.Is(() => Win32.GetForegroundWindow() == other.Hwnd, "Esc did not hand the keyboard back");
        SetWindowPos(r.H, new IntPtr(-2), 0, 0, 0, 0, 0x13);                           // Windows let it sink: not topmost any more
        Assert.AreEqual(0, GetWindowLongPtrW(r.H, -20).ToInt64() & 0x8, "the test could not sink it");
        r.Open();
        Assert.AreNotEqual(0, GetWindowLongPtrW(r.H, -20).ToInt64() & 0x8, "a sunk panel was not lifted");
        Neighbour();
        r.Is(() => !r.Up_, "it is still up after a click in another window");
        Assert.AreEqual(1, r.Times("gave the keyboard back"), "it took the keyboard from the window that was just clicked");
    }

    [TestMethod]   // CLIP-014, 015, 072
    public void Without_the_keyboard_it_says_so_a_click_in_it_ends_that_and_Esc_still_closes_it()
    {
        using var r = Rig.Up("uitest-clip-nokeys", [Text(1, "Alpha")], keys: "refused", open: false);
        r.Open(click: false);
        r.Is(() => r.Name("clip.note.t").StartsWith("No keyboard. ", StringComparison.Ordinal) && r.Name("clip.note.t").EndsWith("click outside or press Esc to close.", StringComparison.Ordinal), "no keyboard says: " + r.Name("clip.note.t"));
        r.Click("clip.q");
        r.Is(() => r.El("clip.note.t") == null, "the notice stayed after a click in the panel");
        r.Said("the keyboard arrived");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Open(click: false);
        r.Is(() => r.El("clip.note.t") != null, "the second open says nothing");
        r.Press(VirtualKeyShort.ESCAPE);                                   // typed into the app in front: only the watch sees it
        r.Said("closing without the keyboard: ");
        r.Is(() => !r.Up_, "Esc did not close a panel without the keyboard");
        r.Open(click: false);
        var b = r.Get("clip.panel").BoundingRectangle;
        var outside = new Point(b.Right + 80, b.Top + 200);
        PointTo(outside); Thread.Sleep(60); Mouse.Click(outside);
        r.Is(() => !r.Up_ && r.Times("closing without the keyboard: ") == 2, "a click outside did not close a panel without the keyboard");
    }

    [TestMethod]   // CLIP-008, 074
    public void The_window_is_on_top_without_a_taskbar_button_and_a_reader_is_told_what_is_what()
    {
        using var r = Rig.Up("uitest-clip-window", [Text(2, "Alpha", pinned: true), Text(1, "Bravo")]);
        long ex = GetWindowLongPtrW(r.H, -20).ToInt64(), st = GetWindowLongPtrW(r.H, -16).ToInt64();
        Assert.IsTrue((ex & 0x8) != 0, "not always on top");
        Assert.IsTrue((ex & 0x40000) == 0 && ((ex & 0x80) != 0 || (ex & 0x8000000) != 0), $"it can have a taskbar button (0x{ex:x})");
        Assert.IsTrue((st & 0xC00000) != 0xC00000, "it has a caption");
        var p = r.Get("clip.panel");
        double s = Win32.GetDpiForWindow(r.H) / 96.0;
        Assert.AreEqual(360, p.BoundingRectangle.Width / s, 1.5, "the panel's width");
        Assert.AreEqual(460, p.BoundingRectangle.Height / s, 1.5, "the panel's height");
        Assert.AreEqual("Clipboard history", p.Name);
        Assert.IsTrue(p.Properties.IsDialog.ValueOrDefault, "the panel is not a dialog to a reader");
        Assert.AreEqual("Filter the clipboard history", r.Name("clip.q"));
        Assert.AreEqual("Clipboard items", r.Name("clip.list"));
        Assert.AreEqual(ControlType.ListItem, r.Get("clip.row.0").ControlType);
        StringAssert.StartsWith(r.Get("clip.row.0").Properties.HelpText.ValueOrDefault, "Pinned, ");
        Assert.AreEqual(ControlType.Button, r.Get("clip.pin.0").ControlType);
        r.Get("clip.row.1").Patterns.SelectionItem.Pattern.Select();
        r.Is(() => r.Sel == 1, "a reader's select does not choose");
        r.Get("clip.pin.1").Patterns.Invoke.Pattern.Invoke();
        r.Is(() => r.Name("clip.count") == "2 items, 2 pinned", "a reader's press does not pin");
        r.Get("clip.row.1").Patterns.Invoke.Pattern.Invoke();
        r.Closed("paste");
    }

    [TestMethod]   // CLIP-009
    public void It_opens_under_the_caret_and_without_one_at_the_pointer()
    {
        using var r = Rig.Up("uitest-clip-place", [Text(1, "Alpha")], open: false);
        double s = Win32.GetDpiForWindow(r.App.Hwnd) / 96.0;
        var mon = Win32.MonitorRect(r.App.Hwnd);
        void At(double x, double y, string what)
        {
            var b = r.Get("clip.panel").BoundingRectangle;
            Assert.AreEqual(x, b.X, 2, what + ": left"); Assert.AreEqual(y + 6 * s, b.Y, 2, what + ": 6 under it");
        }
        r.Open();
        At(mon.Left + (mon.Right - mon.Left) / 2, mon.Top + 200, "at the pointer");
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Held["arm"] = new { caret = new { x = mon.Left + 300, y = mon.Top + 260, h = 18 } };
        r.Save();
        r.Open();
        At(mon.Left + 300, mon.Top + 260, "at the caret");
    }

    [TestMethod]   // CLIP-073
    [DataRow("dark")]
    [DataRow("light")]
    public void Look(string theme)
    {
        using var r = Rig.Up("uitest-clip-look-" + theme, [Text(6, "The quick brown fox jumps over the lazy dog, then goes back to see whether it can do it once more from the other side of the garden"),
            Text(5, "pinned sample", pinned: true, minutes: 50), Image(4, 640, 360, Png(160, 90)), FilesOf(3, "Plan.txt", "Photos", "Notes.md", "More.csv"), Text(2, "last", minutes: 3000)], theme);
        r.Is(() => r.El("clip.pic.2") != null, "the picture is not drawn");
        r.Press(VirtualKeyShort.DOWN);
        PointTo(new Point(Rig.Mid(r.Get("clip.row.2")).X, Rig.Mid(r.Get("clip.row.2")).Y));
        Shot(r, "clipboard-" + theme);
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Held["status"] = new { mode = "off", stopped = true };
        r.Held["fail"] = new Dictionary<string, string> { ["clip.pin"] = "the pins file is locked" };
        r.Save();
        r.Open();
        Keyboard.Type("/");
        r.Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_P);
        r.Is(() => r.El("clip.note.t") != null, "no notice");
        Shot(r, "clipboard-notes-" + theme);
        r.Held["items"] = Array.Empty<object>();
        r.Held["status"] = null;
        r.Save();
        r.Press(VirtualKeyShort.ESCAPE);
        r.Closed("esc");
        r.Open();
        Shot(r, "clipboard-empty-" + theme);
    }

    /// The panel and a little round it, twice its size.
    static void Shot(Rig r, string name)
    {
        Thread.Sleep(400);
        var b = r.Get("clip.panel").BoundingRectangle;
        b.Inflate(16, 16);
        using var img = FlaUI.Core.Capturing.Capture.Rectangle(b);
        using var big = new Bitmap(b.Width * 2, b.Height * 2);
        using (var g = Graphics.FromImage(big)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(img.Bitmap, 0, 0, big.Width, big.Height); }
        big.Save(Path.Combine(Host.OutDir, name + ".png"), ImageFormat.Png);
    }
}
