using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>
/// lane flake-explain (step 2): the shared foreground guard for the UI tests that need a window of their own in front
/// (a fixture, or the bar for its keys). Its contract: a case that cannot be set up because ANOTHER process (not the app
/// under test, not this test host, not one of the test's own fixtures) holds or takes the foreground ends Inconclusive,
/// naming that window; a failure with only our own windows in front stays a failure. Never a silent pass.
///
/// From the guard's start a watch samples the window in front every 25 ms and writes each change to the test's output
/// (the trx StdOut): "FOREGROUND-GUARD &lt;test&gt;: HH:mm:ss.fff in front: &lt;exe&gt; pid &lt;n&gt; class &lt;c&gt; "&lt;title&gt;"".
/// Front puts a window in front and starts the record over; Require judges a failed check by what the record holds
/// since then. Each Inconclusive also goes to native/out/logs/foreground-guard.log (one line, in the CI artifacts).
/// Run 20261205-081447-c07f63 is why: the Windows Shell Experience Host took the front during PopupTests and both
/// TopmostTests could not give their fixture the front, and all three read as product failures.
/// </summary>
internal sealed class ForegroundGuard : IDisposable
{
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder b, int n);

    sealed record Seen(DateTime At, IntPtr Hwnd, int Pid, string Says);

    readonly string _test;
    readonly object _gate = new();
    readonly HashSet<int> _ours = new() { Environment.ProcessId };
    readonly List<Seen> _seen = new();   // the windows in front since the last Front (or the start), in order
    readonly Thread _watch;
    volatile bool _stop;
    string _put = "(nothing was put in front yet)";

    /// <param name="test">a short name for the log lines</param>
    /// <param name="ours">the processes whose windows count as the test's own (the app under test, the fixtures)</param>
    public ForegroundGuard(string test, params int[] ours)
    {
        _test = test;
        foreach (int p in ours) _ours.Add(p);
        _watch = new Thread(Watch) { IsBackground = true, Name = "foreground guard " + test };
        _watch.Start();
    }

    /// One more process of the test's own (a fixture or an app started after the guard).
    public void Own(int pid) { lock (_gate) _ours.Add(pid); }

    /// Put `h` in front for the case to start from. Refused: Inconclusive when a foreign window holds the front, else a
    /// failure that says what does. <paramref name="take"/> replaces ZOrder.Foreground (ForegroundGuardTests forces a refusal).
    public void Front(IntPtr h, string what, Func<IntPtr, bool>? take = null)
    {
        if ((take ?? ZOrder.Foreground)(h))
        {
            var now = Describe(Win32.GetForegroundWindow());
            lock (_gate) { _seen.Clear(); _seen.Add(now); _put = what; }
            return;
        }
        var holder = Describe(Win32.GetForegroundWindow());
        if (Foreign(holder)) Inconclusive($"{what}: {holder.Says} held the foreground and kept it, so the case could not be set up and proves nothing either way");
        Assert.Fail($"{what}; in front: {holder.Says}");
    }

    /// A check that depends on the window put in front by Front staying there. Failed: Inconclusive when a foreign window
    /// was in front at any time since that Front (or is now), else the plain failure with what is in front.
    public void Require(bool ok, string message)
    {
        if (ok) return;
        var now = Describe(Win32.GetForegroundWindow());
        Seen? foreign;
        string put;
        lock (_gate) { _seen.Add(now); foreign = _seen.FirstOrDefault(Foreign); put = _put; }
        if (foreign is not null) Inconclusive($"{message}, but {foreign.Says} took the foreground at {foreign.At:HH:mm:ss.fff} (after \"{put}\"), so the check proves nothing either way");
        Assert.Fail($"{message}; in front: {now.Says}");
    }

    public void Dispose()
    {
        _stop = true;
        _watch.Join(500);
    }

    void Watch()
    {
        IntPtr last = IntPtr.Zero;
        while (!_stop)
        {
            IntPtr h = Win32.GetForegroundWindow();
            if (h != last)
            {
                last = h;
                var s = Describe(h);
                lock (_gate) _seen.Add(s);
                Console.WriteLine($"FOREGROUND-GUARD {_test}: {s.At:HH:mm:ss.fff} in front: {s.Says}");
            }
            Thread.Sleep(25);
        }
    }

    bool Foreign(Seen s)
    {
        lock (_gate) return s.Hwnd != IntPtr.Zero && s.Pid != 0 && !_ours.Contains(s.Pid);
    }

    static Seen Describe(IntPtr h)
    {
        if (h == IntPtr.Zero) return new Seen(DateTime.Now, h, 0, "nothing (no window in front)");
        GetWindowThreadProcessId(h, out uint pid);
        string exe;
        try { using var p = Process.GetProcessById((int)pid); exe = p.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { exe = "(gone)"; }
        var c = new StringBuilder(256);
        GetClassNameW(h, c, c.Capacity);
        return new Seen(DateTime.Now, h, (int)pid, $"{exe} pid {pid} class {c} \"{Win32.Title(h)}\" (0x{h.ToInt64():X})");
    }

    void Inconclusive(string reason)
    {
        string line = $"FOREGROUND-GUARD INCONCLUSIVE {_test}: {reason}";
        Console.WriteLine(line);
        try
        {
            string dir = Path.Combine(Host.RepoRoot, "native", "out", "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "foreground-guard.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("foreground-guard.log not written: " + e.Message); }
        Assert.Inconclusive("FOREGROUND-GUARD: " + reason);
    }
}
