using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Another app with a file to drag: a small window in a process of its own, started without administrator rights as a
/// person's apps are, which starts a real Windows drag of the given items when pressed. The Files window is dropped on
/// exactly as from File Explorer or a browser. Only paths inside the test's own sandbox folder are taken
/// (<see cref="FilesRun.In"/> throws on any other).
/// </summary>
internal sealed class FilesDragSource : IDisposable
{
    static readonly Rectangle At = new(4, 560, 44, 44);
    readonly Process _proc;
    readonly string _dir;
    string _under = "";

    /// <summary>What the drop target said it did: 0 nothing, 1 copy, 2 move, 4 link.</summary>
    public uint Effect => Ended is { } e ? uint.Parse(e[2]) : 0;
    public int Result => Ended is { } e ? int.Parse(e[1]) : 0;
    string Said { get { try { using var s = new FileStream(Path.Combine(_dir, "said"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return new StreamReader(s).ReadToEnd(); } catch (IOException) { return ""; } } }
    string[]? Ended => Said.Split('\n').FirstOrDefault(l => l.StartsWith("ended ") && l.EndsWith(';'))?.TrimEnd(';').Split(' ');

    public FilesDragSource(FilesRun run, params string[] names) : this(names.Select(n => run.In(n)).ToArray()) =>
        run.Note = () => $"drag: source said [{Said.Replace("\n", " ").Trim()}], under the pointer {_under}, app says: "
            + string.Join(" / ", run.AppLog().Split('\n').Where(l => l.Contains(" drag ")).TakeLast(3).Select(l => l.Trim()));

    /// <summary>For another window's test: whole paths, every one inside that test's own folder in the temp folder.</summary>
    public static FilesDragSource From(string folder, params string[] paths)
    {
        string temp = Path.GetFullPath(Path.GetTempPath()), mine = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        Assert.IsTrue(mine.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && mine.Length > temp.Length + 1, "the test's folder is not in the temp folder");
        foreach (string p in paths) Assert.IsTrue(Path.GetFullPath(p).StartsWith(mine, StringComparison.OrdinalIgnoreCase), "a dragged path is not in the test's own folder");
        return new(paths);
    }

    /// <summary>A few words, as dragged out of a text: no files at all.</summary>
    public static FilesDragSource Words() => new([JustWords]);
    const string JustWords = "/words";

    FilesDragSource(string[] paths)
    {
        Host.Guard();
        _dir = Path.Combine(Path.GetTempPath(), "mantle-files-dragsource-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
        string script = Path.Combine(_dir, "source.ps1");
        File.WriteAllText(script, "Add-Type -IgnoreWarnings -TypeDefinition @'\n" + Code + "\n'@\n[DragSource]::Run($args)\n");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")) { UseShellExecute = false };
        foreach (string a in new[] { "-NoProfile", "-STA", "-WindowStyle", "Hidden", "-ExecutionPolicy", "Bypass", "-File", script, Path.Combine(_dir, "said"), $"{At.X},{At.Y},{At.Width},{At.Height}" }.Concat(paths))
            psi.ArgumentList.Add(a);
        _proc = Host.Track(FilesPlainStart.Start(psi));
        if (Host.Until(() => Said.Contains("up"), 30000)) return;
        Dispose();
        Assert.Fail("the test's drag source window did not open: " + Said);
    }

    // C# 5: Windows PowerShell compiles it with the compiler in Windows.
    const string Code = """
using System; using System.IO; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes;
public static class DragSource {
  static string said;
  static void Say(string s) { File.AppendAllText(said, s + ";\n"); }
  public static void Run(string[] a) {
    said = a[0];
    try {
      string[] at = a[1].Split(',');
      OleInitialize(IntPtr.Zero);
      // SS_NOTIFY, or a static window lets the press through; topmost, never activated.
      IntPtr h = CreateWindowExW(0x08000088, "Static", "drag source", 0x90000100, int.Parse(at[0]), int.Parse(at[1]), int.Parse(at[2]), int.Parse(at[3]), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
      Say(h == IntPtr.Zero ? "no window" : "up");
      MSG m;
      while (h != IntPtr.Zero && GetMessageW(out m, IntPtr.Zero, 0, 0) > 0) {
        if (m.message == 0x0201 && m.hwnd == h) { Say("pressed"); Drag(h, a); continue; }
        TranslateMessage(ref m); DispatchMessageW(ref m);
      }
    } catch (Exception e) { Say("error " + e.GetType().Name + " " + e.Message); }
  }
  static void Drag(IntPtr h, string[] a) {
    IntPtr[] ids = new IntPtr[a.Length - 2]; uint effect = 0, x; IntPtr data; int r = 0;
    if (a[2] == "/words") { if ((r = Words(out data)) >= 0) r = SHDoDragDrop(h, data, IntPtr.Zero, 7, out effect); Say("ended " + r + " " + effect); return; }
    for (int i = 0; i < ids.Length && r >= 0; i++) r = SHParseDisplayName(a[i + 2], IntPtr.Zero, out ids[i], 0, out x);
    // What File Explorer hands over: SHCreateDataObject alone carries no list of file names.
    Guid iid = new Guid("0000010e-0000-0000-C000-000000000046"), kind = new Guid("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4"); IShellItemArray items = null;
    if (r >= 0) r = SHCreateShellItemArrayFromIDLists((uint)ids.Length, ids, out items);
    if (r >= 0 && (r = items.BindToHandler(IntPtr.Zero, ref kind, ref iid, out data)) >= 0) r = SHDoDragDrop(h, data, IntPtr.Zero, 7, out effect);
    Say("ended " + r + " " + effect);
  }
  // Plain text in a data object of the shell's own.
  public static int Words(out IntPtr data) {
    Guid iid = new Guid("0000010e-0000-0000-C000-000000000046");
    int r = SHCreateDataObject(IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out data);
    if (r < 0) return r;
    char[] text = "Zephyr words\0".ToCharArray();
    IntPtr mem = GlobalAlloc(0, (UIntPtr)(uint)(text.Length * 2));          // GMEM_FIXED: the handle is the memory
    Marshal.Copy(text, 0, mem, text.Length);
    FORMATETC f = new FORMATETC(); f.cfFormat = 13; f.dwAspect = DVASPECT.DVASPECT_CONTENT; f.lindex = -1; f.tymed = TYMED.TYMED_HGLOBAL;
    STGMEDIUM m = new STGMEDIUM(); m.tymed = TYMED.TYMED_HGLOBAL; m.unionmember = mem;
    ((System.Runtime.InteropServices.ComTypes.IDataObject)Marshal.GetObjectForIUnknown(data)).SetData(ref f, ref m, true);
    return 0;
  }
  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; public uint priv; }
  [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr r);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
  [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
  [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
  [DllImport("shell32.dll")] static extern int SHCreateShellItemArrayFromIDLists(uint n, IntPtr[] ids, out IShellItemArray items);
  [DllImport("shell32.dll")] static extern int SHCreateDataObject(IntPtr folder, uint n, IntPtr ids, IntPtr inner, ref Guid iid, out IntPtr data);
  [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint how, UIntPtr size);
  [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellItemArray { [PreserveSig] int BindToHandler(IntPtr bc, ref Guid kind, ref Guid iid, out IntPtr data); }
  [DllImport("shell32.dll")] static extern int SHDoDragDrop(IntPtr hwnd, IntPtr data, IntPtr source, uint allowed, out uint effect);
}
""";

    /// <summary>Press on the source and carry the items to a point, still holding.</summary>
    public void CarryTo(Point p)
    {
        FilesRun.MoveTo(new Point(At.X + At.Width / 2, At.Y + At.Height / 2));
        Thread.Sleep(80);
        Mouse.Down(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => Said.Contains("pressed"), 4000), "the test's drag source was never pressed");
        Thread.Sleep(400);                                                  // the drag's own loop is up
        Over(p);
    }

    /// <summary>On to another point, then a small stir, as a hand does: Windows tells the target where the drag is.</summary>
    public void Over(Point p)
    {
        FilesRun.MoveTo(p, 20);
        for (int i = 0; i < 4; i++) { FilesRun.MoveTo(new Point(p.X + i % 2 * 2, p.Y), 1); Thread.Sleep(60); }
        _under = Under(p);
    }

    public void Drop()
    {
        Mouse.Up(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => Ended != null, 8000), "the drag did not end after the button came up");
        Assert.IsTrue(Result >= 0, $"the test's drag failed (0x{Result:X8})");
    }

    public void Dispose()
    {
        if (!Said.Contains("ended ")) Mouse.Up(MouseButton.Left);
        Host.Kill(_proc);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// The windows at a point, inside out, and which of them take drops: said when a drop does not arrive.
    static string Under(Point p)
    {
        var said = new StringBuilder();
        for (IntPtr h = WindowFromPoint(p); h != IntPtr.Zero; h = GetAncestor(h, 1))
        {
            var cls = new StringBuilder(128);
            GetClassNameW(h, cls, cls.Capacity);
            if (cls.ToString() == "#32769") break;                          // the desktop itself
            GetWindowThreadProcessId(h, out uint pid);
            said.Append(said.Length > 0 ? " < " : "").Append(cls).Append(" pid ").Append(pid).Append(GetPropW(h, "OleDropTargetInterface") != IntPtr.Zero ? " takes drops" : " takes none");
        }
        return said.ToString();
    }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint what);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetPropW(IntPtr h, string name);
}
