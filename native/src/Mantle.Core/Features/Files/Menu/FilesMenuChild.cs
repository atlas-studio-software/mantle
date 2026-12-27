// FilesMenuChild.cs - the real helper process. Only this process holds the other ends of its three pipes, it is in a job
// that ends it with Mantle, and it is ended through the handle Windows gave when it was made.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Microsoft.Win32.SafeHandles;

namespace Mantle.Core.Features.Files.Menu;

public sealed partial class FilesMenuChild : IMenuChild
{
    readonly object _gate = new();
    readonly ContainedChild _c;
    readonly SidecarJob _job;
    readonly long _born;
    readonly Action<string> _line, _end;
    Task _writes = Task.CompletedTask;
    bool _bye, _closed;

    /// The same program with the hidden switch: one file to build, sign and install.
    public static MenuStart Of(string exe) => (line, end) => Task.Run<IMenuChild>(() => Start(exe, new[] { FilesMenu.Switch }, line, end));

    internal static FilesMenuChild Start(string exe, IReadOnlyList<string> args, Action<string> line, Action<string> end)
    {
        // Without a job it could outlive a killed Mantle with another program stuck in it: then it does not run at all.
        var job = SidecarJob.TryCreate(out string why) ?? throw new InvalidOperationException(why);
        ContainedChild? c = null;
        try
        {
            c = ContainedChild.Start(exe, args, Environment.SystemDirectory, job, why);
            if (!c.InJob) { Win32Job.TerminateProcess(c.Process, 1); throw new InvalidOperationException("it is not in its job"); }
            return new FilesMenuChild(c, job, line, end);
        }
        catch { Close(c); job.Dispose(); throw; }
    }

    FilesMenuChild(ContainedChild c, SidecarJob job, Action<string> line, Action<string> end)
    {
        _c = c; _job = job; _line = line; _end = end;
        _born = Born(c.Process);
        new Thread(Read) { IsBackground = true, Name = "files menu helper" }.Start();
        new Thread(() => Drain(c.StdErr)) { IsBackground = true, Name = "files menu helper errors" }.Start();
    }

    internal int Pid => _c.Pid;

    public void Send(string line)
    {
        // its box may come to the front: this right is the foreground app's to give, and only for this one process
        AllowSetForegroundWindow(_c.Pid);
        byte[] b = Encoding.UTF8.GetBytes(line + "\n");
        Write(() => { _c.StdIn.Write(b); _c.StdIn.Flush(); });
    }

    public void Goodbye() { lock (_gate) { if (_bye) return; _bye = true; } Write(_c.StdIn.Dispose); }

    /// Off the host thread, one after the other: a helper that does not read would hold the writer.
    void Write(Action a)
    {
        lock (_gate)
            _writes = _writes.ContinueWith(_ => { try { a(); } catch (Exception x) when (x is IOException or ObjectDisposedException or UnauthorizedAccessException) { } },
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    public void Kill()
    {
        lock (_gate)
        {
            if (_closed) return;
            // the handle is the one CreateProcess gave, so it can only be our process; its start time says so once more
            if (_born != 0 && Born(_c.Process) == _born) Win32Job.TerminateProcess(_c.Process, 1);
        }
    }

    void Read()
    {
        string how = "ended";
        var line = new MemoryStream();
        var b = new byte[4096];
        try
        {
            for (int n; (n = _c.StdOut.Read(b, 0, b.Length)) > 0;)
            {
                int from = 0;
                for (int i = 0; i < n; i++)
                {
                    if (b[i] != '\n') continue;
                    line.Write(b, from, i - from);
                    from = i + 1;
                    if (line.Length > FilesMenu.MaxAnswer) break;
                    string s = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimEnd('\r');
                    line.SetLength(0);
                    if (s.Length > 0) _line(s);
                }
                if (line.Length <= FilesMenu.MaxAnswer) line.Write(b, from, n - from);
                if (line.Length > FilesMenu.MaxAnswer) { how = "too much"; Kill(); break; }
            }
        }
        catch (Exception x) when (x is IOException or ObjectDisposedException) { }
        // its answers are over; a process that stays without them is of no use
        if (Win32Job.WaitForSingleObject(_c.Process, 2000) != 0) Kill();
        lock (_gate) { _closed = true; }
        _end(how);
        Close(_c);
        _job.Dispose();
    }

    static void Drain(Stream s) { try { var b = new byte[1024]; while (s.Read(b, 0, b.Length) > 0) { } } catch (Exception x) when (x is IOException or ObjectDisposedException) { } }
    static void Close(ContainedChild? c)
    {
        if (c == null) return;
        foreach (IDisposable d in new IDisposable[] { c.StdIn, c.StdOut, c.StdErr, c.Process }) try { d.Dispose(); } catch (IOException) { }
    }

    static long Born(SafeProcessHandle p) { try { return GetProcessTimes(p, out long t, out _, out _, out _) ? t : 0; } catch (ObjectDisposedException) { return 0; } }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int pid);
}
