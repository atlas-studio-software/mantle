// FilesMenuHost.cs - the helper's own side: Windows' right-click menu for a few items, read and run in a process of its
// own (MantleNative.exe --files-menu-helper; FILES-202, FILES-203). Other programs' code is loaded here, so this process
// may hang or die at any moment; Mantle only ever reads lines from it.
//
// It asks for one menu, runs at most one command of it and goes. It stays only while a window that command opened is
// open, or while Windows says the command still works in the background; neither can keep it for good (Stays, MustEnd).
// It writes no log and no file.
// COM is called through its tables by hand: the shipped program is ahead-of-time compiled and has no built-in marshalling.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Mantle.Core.Features.Files.Menu;

public static unsafe class FilesMenuHost
{
    /// The whole life of the helper process; it does not come back.
    public static int Run()
    {
        SetErrorMode(0x8003);                                   // no crash boxes and no "insert a disk"
        var input = Console.OpenStandardInput();
        var output = Console.OpenStandardOutput();
        // other programs' code prints where it likes: not into the answers
        SetStdHandle(-10, 0); SetStdHandle(-11, 0); SetStdHandle(-12, 0);
        // Mantle does not start it as administrator; if anything ever does, no other program's code is loaded
        if (!Environment.IsPrivilegedProcess) Serve(input, output, End);
        End();
        return 0;
    }

    /// Ends this process without asking the loaded code: one of them could hang on the way out.
    static void End() => TerminateProcess(GetCurrentProcess(), 0);

    /// <summary>Serves until the questions end and nothing a command opened is open. <c>stuck</c> is called when it should
    /// be over and another program's code still holds the thread.</summary>
    internal static void Serve(Stream input, Stream output, Action stuck, MenuProbe? probe = null)
    {
        var s = new Session(input, output, stuck);
        if (probe != null) probe.Say = s.Holding;
        var t = new Thread(s.Main) { IsBackground = true, Name = "files menu" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
    }

    /// Longest life without a command, how long a command may still open its window after it returned, and how long the
    /// menu's thread may take to end once nothing is left to wait for.
    internal const int NoRunMs = 90_000, LingerMs = 1_500, StuckMs = 4_000;
    /// How long "it still works in the background" counts with no window open: some code never gives that word back, and
    /// Mantle ends such a helper after the same time (FilesMenu.AfterLimit).
    internal static readonly long HoldMs = (long)FilesMenu.AfterLimit.TotalMilliseconds;
    /// How long a window may stay open without ever being in front. The PC's sleep does not count.
    internal const long BoxMs = 24L * 60 * 60 * 1000;

    /// Whether something the command left keeps the helper: a window for as long as it is open, a background reference only
    /// until nothing was open for HoldMs.
    internal static bool Stays(bool window, bool held, long quietMs) => window || held && quietMs < HoldMs;

    /// Whether the helper must end now, whatever holds the menu's thread.
    internal static bool MustEnd(bool eof, bool ran, long ageMs, long idleMs, long unseenMs) =>
        eof && idleMs > StuckMs || !ran && ageMs > NoRunMs || unseenMs > BoxMs;

    /// <summary>For the tests: what holds a helper now, in plain words, without a path or a name.</summary>
    internal sealed class MenuProbe { public Func<string> Say = () => "it did not start"; }

    sealed class Session(Stream input, Stream output, Action stuck)
    {
        readonly ConcurrentQueue<string> _asked = new();
        readonly AutoResetEvent _wake = new(false);
        readonly object _out = new();
        readonly long _born = Environment.TickCount64;
        volatile bool _eof, _ran, _returned, _over, _boxes, _hadBox;
        volatile string _at = "starting";
        long _lastBusy = Environment.TickCount64, _quiet;
        nint _owner;
        int* _refs; int _refs0; void* _ref;

        public void Main()
        {
            int ole = OleInitialize(null);
            _owner = CreateWindowExW(0x80 | 0x80000 /* tool window, layered */, "Static", "", 0x80000000 /* popup */, 0, 0, 1, 1, 0, 0, 0, 0);
            if (_owner != 0) SetLayeredWindowAttributes(_owner, 0, 0, 2);          // nothing to see: it only owns the boxes
            // a command that goes on in the background holds a reference; the process stays as long as it does
            _refs = (int*)NativeMemory.AllocZeroed(sizeof(int));
            void* r = null;
            if (SHCreateThreadRef(_refs, &r) >= 0 && r != null) { _ref = r; SHSetThreadRef(r); SHSetInstanceExplorer(r); }
            _refs0 = Volatile.Read(ref *_refs);
            new Thread(ReadQuestions) { IsBackground = true, Name = "files menu questions" }.Start();
            new Thread(Watch) { IsBackground = true, Name = "files menu watch" }.Start();
            var menu = new ShellMenu();
            try
            {
                if (ole < 0 || _owner == 0) { Say(FilesMenu.SayNo("menu")); return; }
                while (true)
                {
                    while (_asked.TryDequeue(out var line)) if (!Answer(menu, line)) return;
                    if (_eof && _asked.IsEmpty && (!_ran || !Busy() && Environment.TickCount64 - Volatile.Read(ref _lastBusy) > LingerMs)) return;
                    nint h = _wake.SafeWaitHandle.DangerousGetHandle();
                    _at = "waiting";
                    MsgWaitForMultipleObjectsEx(1, &h, 250, 0x4FF, 0x4);
                    MSG m;
                    _at = "in a message";
                    while (PeekMessageW(&m, 0, 0, 0, 1) != 0) { TranslateMessage(&m); DispatchMessageW(&m); }
                }
            }
            finally
            {
                _at = "ending";
                menu.Dispose();
                if (_ran) OleFlushClipboard();                                      // what a command copied stays on the clipboard
                if (_ref != null) { SHSetInstanceExplorer(null); SHSetThreadRef(null); Free(_ref); }
                if (_owner != 0) DestroyWindow(_owner);
                if (ole >= 0) OleUninitialize();
                _at = "over";
                _over = true;
            }
        }

        /// False = the question cannot be used, or there is nothing more to do here.
        bool Answer(ShellMenu menu, string line)
        {
            string ask; int pick = 0; long near = 0; var paths = new List<string>();
            try
            {
                using var d = JsonDocument.Parse(line);
                var e = d.RootElement;
                ask = e.GetProperty("ask").GetString() ?? "";
                if (ask == "menu") foreach (var p in e.GetProperty("paths").EnumerateArray()) paths.Add(p.GetString() ?? "");
                else if (ask == "run") { pick = e.GetProperty("pick").GetInt32(); near = e.GetProperty("near").GetInt64(); }
                else return false;
            }
            catch (Exception x) when (x is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return false; }
            if (ask == "menu")
            {
                _at = "reading the menu";
                string? no = _ran ? "menu" : menu.Open(_owner, paths);            // one command only: after it there is no second menu
                if (no != null) { Say(FilesMenu.SayNo(no)); return true; }
                var all = menu.Commands;
                string say = FilesMenu.SayMenu(all);
                while (say.Length > FilesMenu.MaxAnswer && all.Count > 1) { all = all.Take(all.Count / 2).ToArray(); say = FilesMenu.SayMenu(all); }
                Say(say);
                return true;
            }
            if (_ran || !menu.Has(pick)) { Say(FilesMenu.SayNo("stale")); return true; }
            _ran = true;
            _at = "running the command";
            Front(near);
            bool ok = menu.Invoke(_owner, pick);
            _returned = true;
            Volatile.Write(ref _lastBusy, Environment.TickCount64);
            Say(ok ? FilesMenu.SayDone() : FilesMenu.SayNo("failed"));
            // the menu is let go as soon as its command returned: what it still held must not look like work in the background
            _at = "letting go of the menu";
            menu.Dispose();
            return true;
        }

        /// The owner goes to the middle of the Files window and to the front, so a box of the command's opens there.
        void Front(long near)
        {
            RECT r;
            int x = 0, y = 0;
            if (GetWindowRect((nint)near, &r) != 0) { x = r.L + (r.R - r.L) / 2; y = r.T + (r.B - r.T) / 2; }
            SetWindowPos(_owner, 0, x, y, 1, 1, 0x40 | 0x4 /* show, same place in the stack */);
            SetForegroundWindow(_owner);
        }

        void Say(string line)
        {
            byte[] b = Encoding.UTF8.GetBytes(line + "\n");
            try { lock (_out) { output.Write(b, 0, b.Length); output.Flush(); } }
            catch (Exception x) when (x is IOException or ObjectDisposedException or UnauthorizedAccessException) { }     // Mantle is gone: the questions end too
        }

        void ReadQuestions()
        {
            var line = new MemoryStream();
            var buf = new byte[16 * 1024];
            try
            {
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] != '\n') { line.WriteByte(buf[i]); if (line.Length > FilesMenu.MaxQuestion) return; continue; }
                        _asked.Enqueue(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r'));
                        line.SetLength(0);
                        _wake.Set();
                    }
            }
            catch (Exception x) when (x is IOException or ObjectDisposedException or UnauthorizedAccessException) { }
            finally { _eof = true; _wake.Set(); }
        }

        bool Held() => _ref != null && Volatile.Read(ref *_refs) > _refs0;
        bool Busy() => Stays(_boxes, Held(), Volatile.Read(ref _quiet));

        internal string Holding() =>
            $"a window is open now: {_boxes}, was ever open: {_hadBox}, references: {(_refs == null ? -1 : Volatile.Read(ref *_refs))} (at the start {_refs0}), "
            + $"nothing open for {Volatile.Read(ref _quiet)} ms, the menu's thread: {_at}, the questions ended: {_eof}, a command was run: {_ran}, it returned: {_returned}";

        /// Beside the menu's thread, which another program may hold: says whether a window is open, and ends a stuck helper.
        void Watch()
        {
            long last = Environment.TickCount64, unseen = 0;
            bool back = false;
            while (!_over)
            {
                Thread.Sleep(250);
                long now = Environment.TickCount64, step = Math.Min(now - last, 1000);     // a PC that slept did not wait
                last = now;
                bool open = _ran && AnyWindow(), returned = _returned;
                Volatile.Write(ref _quiet, !_ran || open || returned != back ? 0 : _quiet + step);
                back = returned;
                if (open) unseen = InFront() ? 0 : unseen + step;
                if (open) _hadBox = true;
                if (open != _boxes) { _boxes = open; Volatile.Write(ref _lastBusy, now); Say(FilesMenu.SayBox(open)); }
                if (Busy()) Volatile.Write(ref _lastBusy, now);
                if (_over) return;
                if (MustEnd(_eof, _ran, now - _born, now - Volatile.Read(ref _lastBusy), unseen)) { stuck(); return; }
            }
        }

        /// One of the command's windows is the one the person works in.
        bool InFront()
        {
            nint h = GetForegroundWindow();
            uint pid = 0;
            if (h != 0) GetWindowThreadProcessId(h, &pid);
            return h != 0 && h != _owner && pid == (uint)Environment.ProcessId;
        }

        bool AnyWindow()
        {
            var f = new Finding { Pid = (uint)Environment.ProcessId, Owner = _owner };
            EnumWindows(&Each, &f);
            return f.Found != 0;
        }
    }

    struct Finding { public uint Pid; public nint Owner; public int Found; }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    static int Each(nint hwnd, Finding* f)
    {
        uint pid = 0;
        GetWindowThreadProcessId(hwnd, &pid);
        if (pid != f->Pid || hwnd == f->Owner || IsWindowVisible(hwnd) == 0) return 1;
        RECT r;                                                                     // like the owner here: "visible", with nothing to see
        if (GetWindowRect(hwnd, &r) != 0 && (r.R - r.L <= 1 || r.B - r.T <= 1)) return 1;
        f->Found = 1;
        return 0;
    }

    /// <summary>The menu itself, on its one thread.</summary>
    sealed class ShellMenu : IDisposable
    {
        void* _cm, _cm2, _cm3;
        nint _menu;
        string _folder = "";
        readonly Dictionary<int, string> _verbs = new();
        int _left = FilesMenu.MaxCommands;
        public IReadOnlyList<MenuCommand> Commands { get; private set; } = Array.Empty<MenuCommand>();
        public bool Has(int cmd) => _verbs.TryGetValue(cmd, out var v) && !FilesMenu.IsOwn(v);

        /// Null, or why there is no menu.
        public string? Open(nint owner, List<string> paths)
        {
            if (_menu != 0 || paths.Count is 0 or > 1000) return "menu";
            if (paths.Any(p => p.Length == 0 || !Path.IsPathFullyQualified(p))) return "missing";
            string? dir = Path.GetDirectoryName(paths[0]);
            if (paths.Any(p => !string.Equals(Path.GetDirectoryName(p), dir, StringComparison.OrdinalIgnoreCase))) return "folder";
            _folder = dir ?? paths[0];
            var ids = stackalloc void*[paths.Count]; var kids = stackalloc void*[paths.Count];
            new Span<nint>(ids, paths.Count).Clear();
            void* folder = null;
            try
            {
                Guid iidFolder = IidFolder, iid = IidMenu, iid2 = IidMenu2, iid3 = IidMenu3;
                for (int i = 0; i < paths.Count; i++)
                {
                    void* id = null, f = null, kid = null; uint attrs;
                    fixed (char* p = paths[i]) if (SHParseDisplayName(p, null, &id, 0, &attrs) < 0 || id == null) return "missing";
                    ids[i] = id;
                    if (SHBindToParent(id, &iidFolder, &f, &kid) < 0 || f == null) return "missing";
                    kids[i] = kid;
                    if (folder == null) folder = f; else Free(f);
                }
                void* cm = null;
                var v = *(void***)folder;
                if (((delegate* unmanaged[Stdcall]<void*, nint, uint, void**, Guid*, uint*, void**, int>)v[10])(folder, owner, (uint)paths.Count, kids, &iid, null, &cm) < 0 || cm == null) return "menu";
                _cm = cm;
                _cm2 = As(cm, &iid2); _cm3 = As(cm, &iid3);
                _menu = CreatePopupMenu();
                if (_menu == 0) return "menu";
                if (((delegate* unmanaged[Stdcall]<void*, nint, uint, uint, uint, uint, int>)(*(void***)cm)[3])(cm, _menu, 0, FilesMenu.FirstId, FilesMenu.LastId, 0x100 /* the longer menu, as with Shift */) < 0) return "menu";
                Commands = Walk(_menu, 0);
                return null;
            }
            finally
            {
                for (int i = 0; i < paths.Count; i++) if (ids[i] != null) CoTaskMemFree(ids[i]);
                Free(folder);
            }
        }

        List<MenuCommand> Walk(nint menu, int depth)
        {
            var list = new List<MenuCommand>();
            int n = GetMenuItemCount(menu);
            char* text = stackalloc char[512];
            for (int i = 0; i < n && _left > 0; i++)
            {
                var m = new MENUITEMINFOW { Size = (uint)sizeof(MENUITEMINFOW), Mask = 0x147, Text = text, Chars = 511 };
                text[0] = '\0';
                if (GetMenuItemInfoW(menu, (uint)i, 1, &m) == 0 || (m.Type & 0x800) != 0 || (m.State & 3) != 0) continue;    // a line, or greyed
                text[511] = '\0';
                string label = FilesMenu.Unmark(new string(text));
                if (label.Length == 0) continue;                                    // drawn by the other program: no words to show
                _left--;
                if (m.Sub != 0)
                {
                    if (depth >= FilesMenu.MaxDepth) continue;
                    Fill(m.Sub, i);
                    var sub = Walk(m.Sub, depth + 1);
                    if (sub.Count > 0) list.Add(new(0, label, "", sub));
                    continue;
                }
                if (m.Id is < FilesMenu.FirstId or > FilesMenu.LastId) continue;
                string verb = VerbOf((int)m.Id);
                _verbs[(int)m.Id] = verb;
                list.Add(new((int)m.Id, label, verb, Array.Empty<MenuCommand>()));
            }
            return list;
        }

        /// Many submenus are empty until they are about to open.
        void Fill(nint sub, int at)
        {
            nint result;
            if (_cm3 != null) ((delegate* unmanaged[Stdcall]<void*, uint, nint, nint, nint*, int>)(*(void***)_cm3)[7])(_cm3, 0x117, sub, at, &result);
            else if (_cm2 != null) ((delegate* unmanaged[Stdcall]<void*, uint, nint, nint, int>)(*(void***)_cm2)[6])(_cm2, 0x117, sub, at);
        }

        string VerbOf(int cmd)
        {
            char* b = stackalloc char[260];
            b[0] = '\0';
            if (((delegate* unmanaged[Stdcall]<void*, nuint, uint, uint*, byte*, uint, int>)(*(void***)_cm)[5])(_cm, (nuint)(cmd - FilesMenu.FirstId), 4, null, (byte*)b, 256) != 0) return "";
            b[259] = '\0';
            var s = new string(b);
            return s.Length > 64 ? "" : s;
        }

        public bool Invoke(nint owner, int cmd)
        {
            fixed (char* dir = _folder)
            {
                var c = new CMINVOKECOMMANDINFOEX { Size = (uint)sizeof(CMINVOKECOMMANDINFOEX), Mask = 0x4000, Owner = owner, Verb = cmd - FilesMenu.FirstId, VerbW = cmd - FilesMenu.FirstId, Show = 1, DirectoryW = dir };
                int hr = ((delegate* unmanaged[Stdcall]<void*, CMINVOKECOMMANDINFOEX*, int>)(*(void***)_cm)[4])(_cm, &c);
                return hr >= 0 || hr == unchecked((int)0x800704C7);                  // the person said no in its box: that is an answer
            }
        }

        public void Dispose()
        {
            Free(_cm3); Free(_cm2); Free(_cm); _cm = _cm2 = _cm3 = null;
            if (_menu != 0) DestroyMenu(_menu);
            _menu = 0;
        }
    }

    static void* As(void* p, Guid* iid)
    {
        void* q = null;
        return ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)(*(void***)p)[0])(p, iid, &q) < 0 ? null : q;
    }
    static void Free(void* p) { if (p != null) ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)p)[2])(p); }

    static readonly Guid IidFolder = new("000214E6-0000-0000-C000-000000000046"), IidMenu = new("000214E4-0000-0000-C000-000000000046"),
        IidMenu2 = new("000214F4-0000-0000-C000-000000000046"), IidMenu3 = new("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719");

    struct RECT { public int L, T, R, B; }
    struct MSG { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; public uint Private; }
    struct MENUITEMINFOW { public uint Size, Mask, Type, State, Id; public nint Sub, Checked, Unchecked; public nuint Data; public char* Text; public uint Chars; public nint Item; }
    struct CMINVOKECOMMANDINFOEX
    {
        public uint Size, Mask; public nint Owner, Verb; public byte* Parameters, Directory; public int Show; public uint HotKey; public nint Icon; public byte* Title;
        public nint VerbW; public char* ParametersW, DirectoryW, TitleW; public int X, Y;
    }

    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")] static extern int SetStdHandle(int which, nint handle);
    [DllImport("kernel32.dll")] static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern int TerminateProcess(nint process, uint code);
    [DllImport("ole32.dll")] static extern int OleInitialize(void* reserved);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("ole32.dll")] static extern int OleFlushClipboard();
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(void* p);
    [DllImport("shlwapi.dll")] static extern int SHCreateThreadRef(int* refs, void** unk);
    [DllImport("shlwapi.dll")] static extern int SHSetThreadRef(void* unk);
    [DllImport("shell32.dll")] static extern void SHSetInstanceExplorer(void* unk);
    [DllImport("shell32.dll")] static extern int SHParseDisplayName(char* name, void* bind, void** id, uint attrsIn, uint* attrsOut);
    [DllImport("shell32.dll")] static extern int SHBindToParent(void* id, Guid* iid, void** folder, void** child);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll")] static extern int DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] static extern int SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern int SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowRect(nint hwnd, RECT* r);
    [DllImport("user32.dll")] static extern int IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, uint* pid);
    [DllImport("user32.dll")] static extern int EnumWindows(delegate* unmanaged[Stdcall]<nint, Finding*, int> each, Finding* f);
    [DllImport("user32.dll")] static extern uint MsgWaitForMultipleObjectsEx(uint n, nint* handles, uint ms, uint mask, uint flags);
    [DllImport("user32.dll")] static extern int PeekMessageW(MSG* m, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] static extern int TranslateMessage(MSG* m);
    [DllImport("user32.dll")] static extern nint DispatchMessageW(MSG* m);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] static extern int DestroyMenu(nint menu);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] static extern int GetMenuItemInfoW(nint menu, uint item, int byPosition, MENUITEMINFOW* info);
}
