using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>
/// Another app with a file to drag: a small window of the test's own which, when pressed, starts a real Windows drag of the
/// given items, so the Files window is dropped on exactly as from File Explorer or a browser. Only paths inside the test's
/// own sandbox folder are taken (<see cref="FilesRun.In"/> throws on any other).
/// </summary>
internal sealed class FilesDragSource : IDisposable
{
    static readonly Rectangle At = new(4, 560, 44, 44);
    readonly Thread _thread;
    readonly ManualResetEventSlim _up = new(), _ended = new();
    IntPtr _hwnd;
    uint _tid;
    volatile bool _pressed;

    /// <summary>What the drop target said it did: 0 nothing, 1 copy, 2 move, 4 link.</summary>
    public uint Effect { get; private set; }
    public int Result { get; private set; }

    public FilesDragSource(FilesRun run, params string[] names)
    {
        Host.Guard();
        run.Note = () => $"drag: pressed {_pressed}, ended {_ended.IsSet}, result 0x{Result:X8}, effect {Effect}, elevated {Environment.IsPrivilegedProcess}, app says: "
            + string.Join(" / ", run.AppLog().Split('\n').Where(l => l.Contains("drag") && !l.Contains("argument")).TakeLast(3).Select(l => l.Trim()));
        var paths = names.Select(n => run.In(n)).ToArray();
        _thread = new Thread(() => Run(paths)) { IsBackground = true, Name = "drag source" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        Assert.IsTrue(_up.Wait(5000) && _hwnd != IntPtr.Zero, "the test's drag source window did not open");
    }

    void Run(string[] paths)
    {
        OleInitialize(IntPtr.Zero);
        _tid = GetCurrentThreadId();
        // SS_NOTIFY, or a static window lets the press through; topmost, never activated.
        _hwnd = CreateWindowExW(0x08000088, "Static", "drag source", 0x90000100, At.X, At.Y, At.Width, At.Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        _up.Set();
        while (_hwnd != IntPtr.Zero && GetMessageW(out MSG m, IntPtr.Zero, 0, 0) > 0)
        {
            if (m.message == 0x0201 && m.hwnd == _hwnd) { _pressed = true; Drag(paths); _ended.Set(); continue; }
            TranslateMessage(ref m); DispatchMessageW(ref m);
        }
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        OleUninitialize();
    }

    void Drag(string[] paths)
    {
        var ids = new IntPtr[paths.Length];
        try
        {
            for (int i = 0; i < paths.Length; i++) if ((Result = SHParseDisplayName(paths[i], IntPtr.Zero, out ids[i], 0, out _)) < 0) return;
            if ((Result = SHCreateDataObject(IntPtr.Zero, (uint)ids.Length, ids, IntPtr.Zero, new Guid("0000010e-0000-0000-C000-000000000046"), out IntPtr data)) < 0) return;
            Result = SHDoDragDrop(_hwnd, data, IntPtr.Zero, 7, out uint effect);
            Effect = effect;
            Marshal.Release(data);
        }
        finally { foreach (var id in ids) if (id != IntPtr.Zero) CoTaskMemFree(id); }
    }

    /// <summary>Press on the source and carry the items to a point, still holding.</summary>
    public void CarryTo(Point p)
    {
        Mouse.MoveTo(new Point(At.X + At.Width / 2, At.Y + At.Height / 2));
        Thread.Sleep(80);
        Mouse.Down(MouseButton.Left);
        Assert.IsTrue(Host.Until(() => _pressed, 4000), "the test's drag source was never pressed");
        Thread.Sleep(250);                                                  // the drag's own loop is up
        Over(p);
    }

    /// <summary>On to another point, then a small stir, as a hand does: Windows tells the target where the drag is.</summary>
    public void Over(Point p)
    {
        Mouse.MoveTo(p);
        for (int i = 0; i < 4; i++) { Mouse.Position = new Point(p.X + i % 2, p.Y); Thread.Sleep(60); }
    }

    public void Drop()
    {
        Mouse.Up(MouseButton.Left);
        Assert.IsTrue(_ended.Wait(8000), "the drag did not end after the button came up");
        Assert.IsTrue(Result >= 0, $"the test's drag failed (0x{Result:X8})");
    }

    public void Dispose()
    {
        if (!_ended.IsSet) Mouse.Up(MouseButton.Left);
        PostThreadMessageW(_tid, 0x0012, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(3000);
    }

    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; public uint priv; }
    [DllImport("ole32.dll")] static extern int OleInitialize(IntPtr r);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll")] static extern int SHCreateDataObject(IntPtr folder, uint n, IntPtr[] ids, IntPtr inner, in Guid iid, out IntPtr data);
    [DllImport("shell32.dll")] static extern int SHDoDragDrop(IntPtr hwnd, IntPtr data, IntPtr source, uint allowed, out uint effect);
}
