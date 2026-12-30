using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// One test's Files window: the real app, the real Core feature and the real sidecar, over a folder this test made.
/// Everything it writes is inside <see cref="Dir"/>, a fresh folder named "sandbox" under temp, which is also the only
/// place the app may write (MANTLE_FILES_SANDBOX, sidecar/FilesGuard.cs). <see cref="In"/> refuses any other path.
/// </summary>
internal sealed class FilesRun : IDisposable
{
    public const string Title = "Mantle Files";
    public BarApp App { get; }
    public string Dir { get; }
    public IntPtr Hwnd { get; private set; }
    public AutomationElement Win { get; private set; } = null!;
    readonly string _top;

    readonly bool _plain;

    /// <param name="open">Open a window with Win+E and go to <see cref="Dir"/>.</param>
    /// <param name="plain">Start the app as the person's own shell runs, without administrator rights: Windows gives an
    /// elevated WinUI app no drag and drop, and a build runner is elevated.</param>
    /// <param name="profile">Puts files into the app's own, empty test profile before it starts; it is given that folder.</param>
    /// <param name="clip">Paste reads the runner's Windows clipboard too; a test run otherwise leaves it alone.</param>
    public FilesRun(string name, string theme = "dark", Action<FilesRun>? make = null, bool open = true, bool plain = false, Action<string>? profile = null, bool clip = false)
    {
        _plain = plain;
        Host.Guard();
        _top = Path.Combine(Path.GetTempPath(), "mantle-files-uitest-" + Guid.NewGuid().ToString("N")[..8]);
        Dir = Path.Combine(_top, "sandbox");
        Directory.CreateDirectory(Dir);
        make?.Invoke(this);
        // the last run's folder is not this run's start
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-files-" + name);
        if (Directory.Exists(ud)) Directory.Delete(ud, true);
        if (profile != null) { Directory.CreateDirectory(ud); profile(ud); }
        App = plain ? FilesPlainStart.Bar("files-" + name, theme, Dir) : BarApp.Launch("files-" + name, theme, env: new Dictionary<string, string> { ["MANTLE_FILES_SANDBOX"] = Dir, ["MANTLE_FILES_CLIPBOARD"] = clip ? "1" : "" });
        if (!open) return;
        try { Open(); Go(Dir); }
        catch { Host.Screenshot("files-" + name + "-did-not-open"); Dispose(); throw; }
    }

    /// <summary>A path inside this test's own folder; anything else fails the test before it is touched.</summary>
    public string In(params string[] parts)
    {
        string p = Path.GetFullPath(Path.Combine(new[] { Dir }.Concat(parts).ToArray()));
        string temp = Path.GetFullPath(Path.GetTempPath());
        if (!p.StartsWith(Dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && !p.Equals(Dir, StringComparison.OrdinalIgnoreCase)
            || !p.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
            throw new AssertFailedException("a Files test may only touch its own sandbox folder");
        return p;
    }

    public string Folder(params string[] parts) { string p = In(parts); Directory.CreateDirectory(p); return p; }
    public string File(string name, string text = "synthetic") { string p = In(name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); System.IO.File.WriteAllText(p, text); return p; }

    /// <summary>What the app under test has logged so far.</summary>
    public string AppLog()
    {
        var sb = new System.Text.StringBuilder();
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
        foreach (var f in Directory.GetFiles(ud, "*.log").OrderBy(x => x, StringComparer.Ordinal))
            try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); sb.Append(new StreamReader(s).ReadToEnd()); }
            catch (IOException) { }
        return sb.ToString();
    }

    /// <summary>A second start of this profile, which hands its argument to the running app.</summary>
    public void Second(string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_FILES_SANDBOX"] = Dir;
        using var p = _plain ? FilesPlainStart.Start(psi) : Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    public List<IntPtr> Windows() => Win32.WindowsOf(App.Proc.Id, Title);

    /// <summary>Another of the app's open windows is the one these calls look at from here on.</summary>
    public void Look(IntPtr h) { Hwnd = h; Win = Host.Uia.FromHandle(h); }

    /// <summary>Win+E, and the new window it brings.</summary>
    public void Open()
    {
        var before = Windows();
        object? h = null;
        Host.Until(() => AppLog().Contains("listening for files.window"), 15000);   // the bar is up a moment before Files is
        // The bar is up a moment before the feature that owns Win+E: asked again only when the app said it was not taken.
        for (int go = 0; go < 8 && h == null; go++)
        {
            int at = AppLog().Length;
            Second("--test-chord=Win+E");
            bool Refused() { string l = AppLog(); return l.Length > at && (l.IndexOf("Delivered = False", at, StringComparison.Ordinal) >= 0 || l.IndexOf("would open File Explorer", at, StringComparison.Ordinal) >= 0); }
            Host.Until(() => (h = Windows().Except(before).Select(x => (object)x).FirstOrDefault()) != null || Refused(), 9000);
            if (h == null && !Refused()) break;
            if (h == null) Thread.Sleep(500);
        }
        Assert.IsNotNull(h, "no \"" + Title + "\" window after Win+E; windows: " + string.Join(" | ", Win32.WindowsOf(App.Proc.Id).Select(Win32.Title))
            + "; log: " + string.Join(" / ", AppLog().Split('\n').Where(l => l.Contains("Win+E") || l.Contains("files", StringComparison.OrdinalIgnoreCase)).TakeLast(12).Select(l => l.Trim())));
        Hwnd = (IntPtr)h!;
        Win = Host.Uia.FromHandle(Hwnd);
        El("files-panel", 8000);
        Until(() => !State().StartsWith("Reading"), "the first folder never finished reading");
    }

    // ---- finding things ----

    public AutomationElement? Try(string id, int ms = 0)
    {
        AutomationElement? F() { try { return Win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TimeoutException) { return null; } }
        return ms <= 0 ? F() : Host.Until(F, ms, 50);
    }
    public AutomationElement El(string id, int ms = 4000) => Try(id, ms) ?? throw new AssertFailedException($"no {id} in the Files window; ids: {string.Join(", ", Ids())}");
    public IEnumerable<string> Ids()
    {
        foreach (var e in Win.FindAllDescendants())
        {
            string id;
            try { id = e.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { continue; }
            if (id.StartsWith("files-") && !id.StartsWith("files-item-")) yield return id;
        }
    }
    public static string NameOf(AutomationElement? e) { try { return e?.Properties.Name.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    public string Text(string id) => NameOf(Try(id));
    public string State() => Text("files-state");
    public string Status() => Text("files-status");
    public string Toast() => Text("files-toast");

    /// <summary>The rows on screen, by their place in the list.</summary>
    public SortedDictionary<int, AutomationElement> Rows()
    {
        var d = new SortedDictionary<int, AutomationElement>();
        var list = Try("files-list");
        if (list == null) return d;
        foreach (var e in list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
        {
            string id;
            try { id = e.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { continue; }
            if (id.StartsWith("files-item-") && int.TryParse(id.AsSpan(11), out int i) && !Off(e)) d[i] = e;
        }
        return d;
    }
    static bool Off(AutomationElement e) { try { return e.Properties.IsOffscreen.ValueOrDefault && e.BoundingRectangle.IsEmpty; } catch (Exception) { return true; } }

    /// <summary>The names on screen, top to bottom, without the "folder" a screen reader hears.</summary>
    public string Names() => string.Join(",", Rows().Values.Select(e => Regex.Replace(NameOf(e), ", folder$", "")));
    public AutomationElement Row(string name) =>
        Host.Until(() => Rows().Values.FirstOrDefault(e => Regex.Replace(NameOf(e), ", folder$", "") == name), 4000) ?? throw new AssertFailedException($"no row \"{name}\"; the list shows [{Names()}], state \"{State()}\"");
    public string Picked() => string.Join(",", Rows().Values.Where(IsPicked).Select(e => Regex.Replace(NameOf(e), ", folder$", "")));
    public static bool IsPicked(AutomationElement e) { try { return e.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault ?? false; } catch (Exception) { return false; } }

    /// <summary>How many row elements the app made in all, how many are in use, of how many items.</summary>
    public (int Made, int Live, int Count) Cells()
    {
        string s = "";
        try { s = Try("files-list")?.Properties.ItemStatus.ValueOrDefault ?? ""; } catch (Exception) { }
        var m = Regex.Match(s, @"cells (\d+) live (\d+) of (\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : (-1, -1, -1);
    }

    // ---- doing things ----

    public void Until(Func<bool> f, string why, int ms = 5000)
    {
        if (Host.Until(f, ms, 50)) return;
        Host.Screenshot(App.Profile + "-failed");
        throw new AssertFailedException($"{why}; crumbs [{Crumbs()}], list [{Cut(Names())}], picked [{Cut(Picked())}], state \"{State()}\", toast \"{Toast()}\" {Text("files-toast-sub")}, status \"{Status()}\" {Note?.Invoke()}");
    }
    /// <summary>More to say when a wait fails.</summary>
    public Func<string>? Note;
    static string Cut(string s) => s.Length > 300 ? s[..300] + "..." : s;
    public void Sees(string names, string why, int ms = 5000) => Until(() => Names() == names, $"{why}: wanted [{names}]", ms);
    public void Picks(string names, string why, int ms = 3000) => Until(() => Picked() == names, $"{why}: wanted [{names}] picked", ms);

    public string Crumbs()
    {
        var c = Try("files-crumbs");
        if (c == null) return "";
        return string.Join("/", c.FindAllDescendants(cf => cf.ByControlType(ControlType.Button)).Where(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("files-crumb-")).Select(NameOf));
    }

    public Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }
    /// <summary>A point on the row's name, clear of the empty end of the row.</summary>
    public Point On(string name) { var r = Row(name).BoundingRectangle; return new Point(r.X + Math.Min(60, r.Width / 2), r.Y + r.Height / 2); }
    /// <summary>A click on a control once it is standing still: a menu's rows are there for UIA before the menu has finished opening.</summary>
    public void Click(string id)
    {
        var was = Rectangle.Empty;
        Host.Until(() => { var b = El(id).BoundingRectangle; bool still = b == was && b.Width > 0; was = b; return still; }, 2000, 60);
        Mouse.Click(Mid(El(id)));
    }
    /// <summary>A click on a row, and the wait until the window has it: the pointer's events arrive after keys sent later.</summary>
    public void ClickRow(string name)
    {
        Mouse.Click(On(name));
        Host.Until(() => IsPicked(Row(name)), 3000, 20);                    // the caller's own check says what is wrong if it never is
        Settle();
    }
    /// <summary>Time for pointer events already sent to reach the window before a key is sent.</summary>
    public static void Settle() => Thread.Sleep(150);
    public void Open(string name) => Mouse.DoubleClick(On(name));
    public void Key(VirtualKeyShort k, params VirtualKeyShort[] with)
    {
        foreach (var m in with) Keyboard.Press(m);
        try { Keyboard.Type(k); } finally { foreach (var m in with.Reverse()) Keyboard.Release(m); }
        Thread.Sleep(40);
    }

    /// <summary>Ctrl+L, a path, Enter: the address box.</summary>
    public void Go(string path, bool wait = true)
    {
        Front();
        Key(VirtualKeyShort.KEY_L, VirtualKeyShort.CONTROL);
        var box = El("files-address");
        box.AsTextBox().Text = path;
        Key(VirtualKeyShort.RETURN);
        if (wait) Until(() => Try("files-address") == null && Crumbs().EndsWith(Path.GetFileName(path)), "the window did not go to the typed folder");
    }
    bool HasKeys() { try { return Host.Uia.FocusedElement()?.Properties.ProcessId.ValueOrDefault == App.Proc.Id; } catch (Exception) { return false; } }
    public void Front()
    {
        if (Win32.GetForegroundWindow() != Hwnd)
        {
            var r = El("files-status").BoundingRectangle;
            Mouse.Click(new Point(r.X + 4, r.Y + r.Height / 2));
        }
        Until(() => Win32.GetForegroundWindow() == Hwnd, "the Files window did not come to the front");
        Until(HasKeys, "nothing in the Files window has the keyboard");
    }

    // ---- the hand: real pointer input ----
    // WinUI hears a pointer move only from real input; FlaUI's Mouse.MoveTo jumps the cursor (SetCursorPos), which reaches
    // the window as nothing at all. Its Mouse.Scroll sends 0 for a turn down (a negative double cast to uint).

    [StructLayout(LayoutKind.Sequential)] struct MouseIn { public int dx, dy; public uint data, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct InputIn { public uint type; public MouseIn mi; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, InputIn[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    static void Send(MouseIn m) => SendInput(1, [new InputIn { mi = m }], Marshal.SizeOf<InputIn>());

    /// <summary>A real move to a point, in steps a hand would make.</summary>
    public static void MoveTo(Point p, int steps = 12)
    {
        var from = Mouse.Position;
        int w = GetSystemMetrics(0) - 1, h = GetSystemMetrics(1) - 1;
        for (int i = 1; i <= steps; i++)
        {
            int x = from.X + (p.X - from.X) * i / steps, y = from.Y + (p.Y - from.Y) * i / steps;
            Send(new MouseIn { dx = (x * 65536 + w) / (w + 1), dy = (y * 65536 + h) / (h + 1), flags = 0x8001 });
            Thread.Sleep(15);
        }
    }
    /// <summary>Wheel notches where the pointer is; below 0 is down.</summary>
    public static void Wheel(int notches) => Send(new MouseIn { data = unchecked((uint)(notches * 120)), flags = 0x0800 });

    public void Shot(string name) { Mouse.MoveTo(new Point(4, 400)); Thread.Sleep(700); Host.Screenshot("files-" + name); }

    /// The same, with the pointer left where it is.
    public void Shot2(string name) => Host.Screenshot("files-" + name);

    public void Dispose()
    {
        App.Dispose();
        try { Directory.Delete(_top, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("the test's own folder was not removed: " + e.GetType().Name); }
    }
}
