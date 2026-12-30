using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>Files another program put on Windows' clipboard, and a folder so big that its list is still coming.</summary>
public partial class FilesHandTests
{
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr mem);

    /// What File Explorer leaves there after a copy (CF_HDROP), or nothing at all. The runner's clipboard, never a person's.
    static void OnClipboard(params string[] paths)
    {
        Host.Guard();
        Assert.IsTrue(Host.Until(() => OpenClipboard(IntPtr.Zero), 3000), "the clipboard is held by another program");
        try
        {
            EmptyClipboard();
            if (paths.Length == 0) return;
            byte[] names = Encoding.Unicode.GetBytes(string.Join("\0", paths) + "\0\0"), all = new byte[20 + names.Length];
            all[0] = 20; all[16] = 1;                                      // DROPFILES: where the names begin, and that they are wide
            names.CopyTo(all, 20);
            IntPtr mem = GlobalAlloc(0x2, (nuint)all.Length);
            Marshal.Copy(all, 0, GlobalLock(mem), all.Length);
            GlobalUnlock(mem);
            Assert.AreNotEqual(IntPtr.Zero, SetClipboardData(15, mem), "the files did not go on the clipboard");
        }
        finally { CloseClipboard(); }
    }

    [TestMethod]   // FILES-213
    public void Files_copied_in_another_program_are_pasted_and_with_none_it_says_so()
    {
        using var r = new FilesRun("hand-clip", make: x => { x.File(@"from\alpha.txt", "alpha text"); x.File(@"from\beta.txt"); x.File(@"from\gamma.txt"); x.Folder("to"); }, clip: true);
        r.Go(r.In("to"));
        OnClipboard();
        r.Key(VirtualKeyShort.KEY_V, VirtualKeyShort.CONTROL);
        r.Until(() => r.Toast().Contains("Nothing to paste", StringComparison.Ordinal), "with no files on the clipboard Paste says: " + r.Toast());
        r.Shot("dark-nothing-to-paste");
        OnClipboard(r.In("from", "alpha.txt"), r.In("from", "beta.txt"));
        r.Key(VirtualKeyShort.KEY_V, VirtualKeyShort.CONTROL);
        r.Until(() => File.Exists(r.In("to", "alpha.txt")) && File.Exists(r.In("to", "beta.txt")), "files copied in another program were not pasted");
        r.Until(() => r.Names().Contains("alpha.txt", StringComparison.Ordinal), "the pasted files are not in the list");
        Assert.AreEqual("alpha text", File.ReadAllText(r.In("to", "alpha.txt")));
        Assert.IsTrue(File.Exists(r.In("from", "alpha.txt")), "a copy took the first file away");
        // another program holds the clipboard for a moment: Paste waits for it. It never lets go: Paste says that, not "nothing"
        OnClipboard(r.In("from", "gamma.txt"));
        Assert.IsTrue(Host.Until(() => OpenClipboard(IntPtr.Zero), 3000), "the clipboard is held by another program");
        try { r.Key(VirtualKeyShort.KEY_V, VirtualKeyShort.CONTROL); Thread.Sleep(700); Assert.IsFalse(File.Exists(r.In("to", "gamma.txt")), "the clipboard was not held"); }
        finally { CloseClipboard(); }
        r.Until(() => File.Exists(r.In("to", "gamma.txt")), "Paste did not wait for a clipboard that was busy for a moment", 10000);
        Assert.IsTrue(Host.Until(() => OpenClipboard(IntPtr.Zero), 3000), "the clipboard is held by another program");
        try
        {
            r.Key(VirtualKeyShort.KEY_V, VirtualKeyShort.CONTROL);
            r.Until(() => r.Text("files-toast-sub").StartsWith("Another app is using Windows' clipboard", StringComparison.Ordinal), "a clipboard that can't be read is not said", 25000);
            r.Shot("dark-clipboard-busy");
        }
        finally { CloseClipboard(); }
        OnClipboard();
    }

    [TestMethod]   // FILES-014
    public void A_big_folder_seen_before_says_it_is_a_saved_view_until_the_live_list_is_in()
    {
        // A saved view (its first 400 rows) is for a WINDOW that opens on a folder seen before, as in lib/features/files.js#bootReply;
        // Back and Forward read the folder anew. The live list is in within a blink on a quick disk, so the app's helper, which reads the disk,
        // stands still while the window opens: a disk that is slow to answer. The app gives a list 6 s before it says it could not be read.
        const int many = 2000;
        using var r = new FilesRun("hand-big", make: x =>
        {
            string big = x.Folder("big");
            Parallel.For(0, many, i => File.WriteAllBytes(Path.Combine(big, $"item {i:00000}.txt"), []));
        });
        r.Go(r.In("big"));
        bool All(string s) => s.Replace(",", "").StartsWith(many + " items", StringComparison.Ordinal) && !s.Contains("Saved view", StringComparison.Ordinal);
        r.Until(() => All(r.Status()), "the big folder's count is not there: " + r.Status(), 30000);
        r.Key(VirtualKeyShort.LEFT, VirtualKeyShort.ALT);
        r.Until(() => r.Names() == "big", "Back did not leave the big folder");
        IntPtr first = r.Hwnd;
        Mouse.RightClick(r.On("big"));
        r.El("files-menu-open-in-new-window");
        string said = "", names = "";
        using (new StandStill(r))
        {
            r.Click("files-menu-open-in-new-window");
            r.Until(() => r.Windows().Any(h => h != first), "no second window");
            r.Look(r.Windows().First(h => h != first));
            Host.Until(() => (said = r.Status()).Contains("Saved view", StringComparison.Ordinal), 4000, 50);
            names = r.Names();
        }
        Console.WriteLine("BIG FOLDER said: " + said);
        StringAssert.Matches(said, new System.Text.RegularExpressions.Regex("Saved view from .+ ago · refreshing…"));
        StringAssert.Contains(names, "item 00000.txt", "the saved view shows no files");
        r.Until(() => All(r.Status()), "the live list never took the saved view's place: " + r.Status(), 20000);
    }

    /// The helper process of THIS app (its own child, no other Mantle's) stands still until it is disposed.
    sealed class StandStill : IDisposable
    {
        [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll")] static extern int NtResumeProcess(IntPtr process);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int what, [Out] IntPtr[] into, int size, out int got);
        readonly List<Process> _held = new();

        public StandStill(FilesRun r)
        {
            Host.Guard();
            var about = new IntPtr[6];                                      // PROCESS_BASIC_INFORMATION: the last is the parent
            foreach (var p in Process.GetProcessesByName("Mantle.Sidecar"))
                try { if (NtQueryInformationProcess(p.Handle, 0, about, 6 * IntPtr.Size, out _) == 0 && about[5] == r.App.Proc.Id && NtSuspendProcess(p.Handle) == 0) _held.Add(p); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }     // it has just ended
            Assert.IsTrue(_held.Count > 0, "PRECONDITION: the app's helper was not found");
        }
        public void Dispose() { foreach (var p in _held) NtResumeProcess(p.Handle); }
    }
}
