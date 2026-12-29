// SnapStandIns.cs - the windows a UI test of snapping moves. The sidecar of a test run moves only a window whose process
// Mantle itself started (sidecar/Snap.cs, OursToMove), so the Mantle under test starts them. A live run starts nothing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Snap;

/// <summary>A stand-in that was started, or in plain words why there is none (then nothing is left running).</summary>
public readonly record struct SnapStandIn(int Pid, long Hwnd, string? Why);

public static partial class SnapStandIns
{
    /// The one folder, under the temp folder, a stand-in may start from. The test copies its own fixture there.
    public const string Folder = "mantle-snap-fixture";
    static readonly string[] Names = { "Mantle.UiFixture.exe", "Mantle.UiFixtureB.exe" };
    static readonly TimeSpan ShownIn = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Starts one of the test's own windows as Mantle's child, in Mantle's job so that it ends with Mantle even on a kill,
    /// and waits until its window is up. <paramref name="ask"/> is {exe, title, x, y}. The log gets ids only.
    /// </summary>
    public static async Task<SnapStandIn> StartAsync(bool testRun, JsonObject ask, Action<string> log)
    {
        SnapStandIn No(string why) { log("snap: no stand-in window: " + why); return new(0, 0, why); }

        if (Refused(testRun, Word(ask, "exe"), Path.GetTempPath(), out string exe) is { } no) return No(no);
        if (Word(ask, "title") is not { Length: > 0 } title || Number(ask, "x") is not { } x || Number(ask, "y") is not { } y)
            return No("a stand-in needs a title and a place");
        string[] args = { title, x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture) };

        // off the host thread: a virus scan of the exe can hold the start up
        SnapStandIn got = await Task.Run(() => RunAsync(exe, args)).ConfigureAwait(true);
        if (got.Why is { } why) return No(why);
        log($"snap: stand-in window {got.Hwnd} is up, process {got.Pid}, a child of this test run");
        return got;
    }

    /// <summary>Why this program may not start (null = it may, as <paramref name="full"/>). The reason never holds the path.</summary>
    internal static string? Refused(bool testRun, string? exe, string temp, out string full)
    {
        const string Unread = "the stand-in's place could not be read";
        full = "";
        if (!testRun) return "only a visible test run starts a stand-in window";
        if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\", StringComparison.Ordinal) || exe.IndexOf(':', 2) >= 0)
            return "a stand-in is named by its full path on this PC";
        try
        {
            string root = Path.GetFullPath(Path.Combine(temp, Folder)), at = Path.GetFullPath(exe);
            if (!at.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return "a stand-in starts only from the test's own folder";
            if (!Names.Contains(Path.GetFileName(at), StringComparer.OrdinalIgnoreCase)) return "that program is not one of the test's stand-ins";
            if (!File.Exists(at)) return "the stand-in is not there";
            for (string? p = at; p != null && p.Length >= root.Length; p = Path.GetDirectoryName(p))
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return "a stand-in is not started through a link";
            full = at;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return Unread; }
    }

    /// The window a line of the fixture's output names ("HWND 1234"), 0 for any other line.
    internal static long HwndOf(string? line) =>
        line != null && line.StartsWith("HWND ", StringComparison.Ordinal) && long.TryParse(line.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : 0;

    static async Task<SnapStandIn> RunAsync(string exe, IReadOnlyList<string> args)
    {
        ContainedChild c;
        try
        {
            // Without the job it could outlive a killed Mantle: then it does not run at all.
            var job = SidecarJob.ForThisProcess(out string noJob);
            if (job == null) return new(0, 0, noJob);
            c = ContainedChild.Start(exe, args, Path.GetDirectoryName(exe)!, job, noJob);
        }
        catch (Exception e) when (e is SaidException or IOException or UnauthorizedAccessException) { return new(0, 0, PlatformWords.Why(e)); }

        SnapStandIn End(string why) { Win32Job.TerminateProcess(c.Process, 1); return new(0, 0, why); }

        // The readers stay until its output ends (it writes a line for each key), then close its pipes.
        var shown = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => Read(c, shown)) { IsBackground = true, Name = "snap stand-in" }.Start();
        new Thread(() => Drain(c.StdErr)) { IsBackground = true, Name = "snap stand-in errors" }.Start();
        if (!c.InJob) return End("the stand-in is not in Mantle's job, so it could outlive the test");

        long hwnd;
        try { hwnd = await shown.Task.WaitAsync(ShownIn).ConfigureAwait(false); }
        catch (TimeoutException) { return End("the stand-in did not show its window in time"); }
        if (hwnd == 0) return End("the stand-in ended before its window was up");
        // the window must be its own: what it says is not enough to have a window moved
        if (GetWindowThreadProcessId(new IntPtr(hwnd), out uint pid) == 0 || pid != (uint)c.Pid) return End("the window the stand-in named is not its own");
        return new(c.Pid, hwnd, null);
    }

    static void Read(ContainedChild c, TaskCompletionSource<long> shown)
    {
        try
        {
            using var r = new StreamReader(c.StdOut, Encoding.UTF8);
            while (r.ReadLine() is { } line)
                if (HwndOf(line) is not 0 and var h) shown.TrySetResult(h);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        shown.TrySetResult(0);
        try { c.StdIn.Dispose(); } catch (IOException) { }
    }

    static void Drain(Stream s)
    {
        try { using (s) { var b = new byte[1024]; while (s.Read(b, 0, b.Length) > 0) { } }
        } catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    static string? Word(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int? Number(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out int n) ? n : null;

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
}
