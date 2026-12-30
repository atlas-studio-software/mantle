using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>One test's Wallpapers window, over a <see cref="Walls"/> with a made-up library. Every picture in it is drawn here.</summary>
internal sealed class WallsWindow : IDisposable
{
    public const string Title = "Mantle wallpapers";
    public Walls Up { get; }
    public IntPtr Hwnd { get; private set; }
    public AutomationElement Win { get; private set; } = null!;
    readonly string _name;

    public WallsWindow(string name, string theme = "dark", IReadOnlyDictionary<string, string>? env = null, Action<Walls>? before = null, bool plain = false, params (string Id, string Type, string Entry, byte[] Bytes)[] items)
    {
        _name = "walls-" + name;
        Up = Walls.Up("win-" + name, theme, env, null, plain, items);
        try { before?.Invoke(Up); Open(); }
        catch { Host.Screenshot(_name + "-did-not-open"); Up.Dispose(); throw; }
    }

    public void Open()
    {
        Up.Second("--test-surface=show:wallpapers");
        Assert.IsTrue(Host.Until(IsUp, 15000), "no \"" + Title + "\" window:\n" + Up.Tail());
        Hwnd = Win32.WindowsOf(Up.Proc.Id, Title)[0];
        SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);  // over the desktop layer, which the test raised; not activated
        Win = Host.Uia.FromHandle(Hwnd);
        El("walls.island", 8000);
        Until(() => Has("walls.card.0") || Has("walls.empty"), "neither a card nor the empty library came", 15000);
    }
    public bool IsUp() => Win32.WindowsOf(Up.Proc.Id, Title).Count > 0;

    // ---- finding things ----

    public AutomationElement? Try(string id, int ms = 0)
    {
        AutomationElement? F() { try { return Win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch (Exception e) when (e is COMException or TimeoutException) { return null; } }
        return ms <= 0 ? F() : Host.Until(F, ms, 50);
    }
    public AutomationElement El(string id, int ms = 4000) => Try(id, ms) ?? throw new AssertFailedException($"no {id} in the Wallpapers window; ids: {string.Join(", ", Ids())}");
    public bool Has(string id) { try { return Try(id) is { } e && !e.BoundingRectangle.IsEmpty; } catch (Exception) { return false; } }
    public string Text(string id) => FilesRun.NameOf(Try(id));
    public IEnumerable<string> Ids()
    {
        var l = new List<string>();
        foreach (var e in Win.FindAllDescendants())
            try { if (e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("walls.") && !l.Contains(id)) l.Add(id); } catch (Exception) { }
        return l;
    }

    /// The cards that are drawn now, first to last.
    public List<AutomationElement> Cards()
    {
        var l = new List<(int At, AutomationElement E)>();
        foreach (var e in Win.FindAllDescendants())
            try { if (e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("walls.card.") && int.TryParse(id[11..], out int at) && !e.BoundingRectangle.IsEmpty) l.Add((at, e)); } catch (Exception) { }
        return l.OrderBy(x => x.At).Select(x => x.E).ToList();
    }
    public AutomationElement? Card(string title) => Cards().FirstOrDefault(c => Called(c) == title);
    /// What a card is called, without what it says about itself after it.
    public static string Called(AutomationElement e) => FilesRun.NameOf(e).Split(", ")[0];
    public static bool OnDesktop(AutomationElement? e) { try { return e?.Properties.ItemStatus.ValueOrDefault == "On the desktop"; } catch (Exception) { return false; } }

    // ---- doing things ----

    public void Until(Func<bool> f, string why, int ms = 6000)
    {
        if (Host.Until(() => { try { return f(); } catch (Exception e) when (e is COMException or FlaUI.Core.Exceptions.ElementNotAvailableException or IOException or System.Text.Json.JsonException) { return false; } }, ms, 50)) return;
        Host.Screenshot(_name + "-failed");
        throw new AssertFailedException($"{why}; side \"{Text("walls.name")}\", notice \"{Text("walls.news")}\", cards [{string.Join(" | ", Cards().Take(12).Select(FilesRun.NameOf))}], ids: {string.Join(", ", Ids())}\n{Up.Tail()}");
    }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);

    /// The middle of a thing that has stopped moving.
    Point Still(Func<AutomationElement?> find, string what)
    {
        var was = Rectangle.Empty;
        Until(() => { var b = find()?.BoundingRectangle ?? Rectangle.Empty; bool still = b == was && b.Width > 0; was = b; return still; }, what + " is not there to press");
        return new Point(was.X + was.Width / 2, was.Y + was.Height / 2);
    }
    public void Click(string id) => Press(Still(() => Try(id), id));
    /// A click on a card gives it the keys: that is asked for here, every time.
    public void ClickCard(string title)
    {
        Press(Still(() => Card(title), title));
        Until(() => Card(title)?.Properties.HasKeyboardFocus.ValueOrDefault == true, "a click on " + title + " did not give it the keys");
    }
    /// Mouse.Click returns before the click is delivered, and a key sent in the same millisecond has come before it. No hand is that fast.
    static void Press(Point at) { Mouse.Click(at); Wait.UntilInputIsProcessed(); }
    public void DoubleClickCard(string title) => Mouse.DoubleClick(Still(() => Card(title), title));
    public void RightClickCard(string title) => Mouse.RightClick(Still(() => Card(title), title));
    public void Key(VirtualKeyShort k) { Keyboard.Type(k); Thread.Sleep(60); }

    /// Takes a slider by its thumb to `part` of its length (0 to 1), as a hand does.
    public void Drag(string id, double part)
    {
        var mid = Still(() => Try(id), id);
        var s = El(id);
        var r = s.BoundingRectangle;
        var v = s.Patterns.RangeValue.Pattern;
        double now = (v.Value.Value - v.Minimum.Value) / (v.Maximum.Value - v.Minimum.Value);
        int room = r.Height / 2;                                              // about half a thumb at each end
        int At(double x) => (int)(r.X + room + x * (r.Width - 2 * room));
        FilesRun.MoveTo(new Point(At(now), mid.Y));
        Mouse.Down(MouseButton.Left);
        try { Thread.Sleep(80); FilesRun.MoveTo(new Point(At(part), mid.Y), 20); }
        finally { Mouse.Up(MouseButton.Left); }
    }
    public void Resize(int w, int h) { Win.Patterns.Transform.Pattern.Resize(w, h); Thread.Sleep(300); }
    public void Shot(string name) { Mouse.MoveTo(new Point(4, 400)); Thread.Sleep(700); Host.Screenshot("walls-" + name); }

    // ---- what is on the disk ----

    public JsonObject Library
    {
        get
        {
            using var fs = new FileStream(Path.Combine(Up.Library, "library.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(fs)!.AsObject();
        }
    }
    public JsonObject? Item(string id) => Library["items"]!.AsArray().OfType<JsonObject>().FirstOrDefault(x => (string?)x["id"] == id);
    public string? Selected => (string?)Library["selected"];

    // ---- made-up pictures ----

    static readonly (string Sky, string Far, string Near)[] Paints =
    {
        ("#274C77", "#6096BA", "#A3CEF1"), ("#5F0F40", "#9A031E", "#FB8B24"), ("#283618", "#606C38", "#DDA15E"), ("#22223B", "#4A4E69", "#C9ADA7"),
        ("#003049", "#D62828", "#F77F00"), ("#1B4332", "#40916C", "#B7E4C7"), ("#3D405B", "#81B29A", "#F2CC8F"), ("#0B132B", "#3A506B", "#5BC0BE"),
    };
    /// What fills the middle of picture `n`.
    public static Color Far(int n) => ColorTranslator.FromHtml(Paints[n % Paints.Length].Far);

    /// Sky, hills and a sun: a different one for each number.
    public static byte[] Scene(int n, int w = 960, int h = 540)
    {
        var (sky, far, near) = Paints[n % Paints.Length];
        using var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(ColorTranslator.FromHtml(sky));
            using var f = new SolidBrush(ColorTranslator.FromHtml(far));
            using var c = new SolidBrush(ColorTranslator.FromHtml(near));
            g.FillEllipse(c, w * (12 + n % 4 * 18) / 100, h * 8 / 100, h / 6, h / 6);
            g.FillPolygon(f, new[] { new Point(0, h * 40 / 100), new Point(w * 35 / 100, h * 30 / 100), new Point(w * 65 / 100, h * 38 / 100), new Point(w, h * 28 / 100), new Point(w, h), new Point(0, h) });
            g.FillPolygon(c, new[] { new Point(0, h * 88 / 100), new Point(w / 2, h * 80 / 100), new Point(w, h * 90 / 100), new Point(w, h), new Point(0, h) });
        }
        using var m = new MemoryStream();
        b.Save(m, ImageFormat.Png);
        return m.ToArray();
    }

    /// Pictures p1, p2, ...: "Made up p1" and so on in the window.
    public static (string, string, string, byte[])[] Pictures(int n) => Enumerable.Range(1, n).Select(i => ("p" + i, "picture", "p" + i + ".png", Scene(i - 1))).ToArray();

    public void Dispose() => Up.Dispose();
}
