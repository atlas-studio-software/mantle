using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Helper;

/// <summary>A program to start. <paramref name="Elevated"/> = Windows asks for administrator rights first.</summary>
internal sealed record ProgramRun(string File, IReadOnlyList<string> Args, bool Elevated, TimeSpan Limit);

/// <summary>How it went: its code, or why there is none, or a no to Windows' question.</summary>
internal sealed record ProgramEnd(int? Exit, string? Error = null, bool Declined = false) { public string Output { get; init; } = ""; }

/// <summary>Everything <see cref="AdminHelper"/> does outside itself. Tests hand in their own, so none of them can
/// start a program, a scheduled task or a question of Windows.</summary>
internal interface IAdminHelperOs
{
    int Pid { get; }
    bool Exists(string path);
    /// A small text file, or null when it is not there or cannot be read.
    string? Read(string path);
    /// Writes a file that is new (an old one goes first): null, or why not.
    string? WriteNew(string path, string text);
    void Delete(string path);
    ValueTask<ProgramEnd> RunAsync(ProgramRun run);
    /// One try to get onto the pipe: null when nobody serves it.
    ValueTask<IAdminLine?> ConnectAsync(string pipe);
}

/// <summary>The pipe, a line at a time.</summary>
internal interface IAdminLine : IDisposable
{
    /// Null, or why it was not sent.
    ValueTask<string?> WriteAsync(string line);
    /// Null when the other side is gone.
    ValueTask<string?> ReadAsync();
}

/// <summary>Where things are. <paramref name="Kit"/> is the folder that has the set-up script, or null.</summary>
internal sealed record AdminHelperPaths(string InstallDir, string Handshake, string? Kit, string Tasks, string PowerShell)
{
    // the same places in a checkout and beside a published MantleNative.exe
    internal static readonly string Script = Path.Combine("tools", "mantle-elevated-setup.ps1");
    internal static readonly string KitVersion = Path.Combine("sidecar", "elevated", "VERSION");
    internal static readonly string KitExe = Path.Combine("sidecar", "elevated", "bin", AdminHelper.ExeName);

    internal static AdminHelperPaths ForWindows(string appDir) => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mantle", "Elevated"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mantle", "elevated", "handshake.json"),
        FindKit(appDir, File.Exists),
        // by full path: never whatever program of that name comes first
        Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));

    /// Beside the program, else the checkout it was built in.
    internal static string? FindKit(string appDir, Func<string, bool> exists)
    {
        for (var d = new DirectoryInfo(appDir); d is not null; d = d.Parent)
            if (exists(Path.Combine(d.FullName, Script)) && exists(Path.Combine(d.FullName, KitVersion))) return d.FullName;
        return null;
    }
}

/// <summary>The real thing. No test uses it, except the one that runs on a cloud machine only.</summary>
internal sealed class WindowsAdminHelperOs : IAdminHelperOs
{
    private const int DeclinedByUser = 1223;   // ERROR_CANCELLED: "No" to Windows' question

    public int Pid => Environment.ProcessId;
    public bool Exists(string path) => File.Exists(path);

    public string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? WriteNew(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path);
            using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            f.Write(Encoding.UTF8.GetBytes(text));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return PlatformWords.Why(e); }
    }

    public void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public async ValueTask<ProgramEnd> RunAsync(ProgramRun run)
    {
        var how = new ProcessStartInfo(run.File) { UseShellExecute = run.Elevated, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var a in run.Args) how.ArgumentList.Add(a);
        if (run.Elevated) how.Verb = "runas";
        else (how.RedirectStandardOutput, how.RedirectStandardError) = (true, true);
        try
        {
            // off the host thread: with an elevated one this only comes back once the person has answered Windows
            using var p = await Task.Run(() => Process.Start(how)).ConfigureAwait(true);
            if (p is null) return new ProgramEnd(null, "Windows did not start it");
            using var limit = new CancellationTokenSource(run.Limit);
            try
            {
                var said = run.Elevated ? Task.FromResult("") : p.StandardOutput.ReadToEndAsync(limit.Token);
                var wrong = run.Elevated ? Task.FromResult("") : p.StandardError.ReadToEndAsync(limit.Token);
                await p.WaitForExitAsync(limit.Token).ConfigureAwait(true);
                var output = await said.ConfigureAwait(true);
                await wrong.ConfigureAwait(true);
                return new ProgramEnd(p.ExitCode) { Output = output };
            }
            catch (OperationCanceledException) { return new ProgramEnd(null, $"it did not finish in {run.Limit.TotalSeconds:0} seconds"); }
        }
        catch (Win32Exception e) when (e.NativeErrorCode == DeclinedByUser) { return new ProgramEnd(null, null, Declined: true); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return new ProgramEnd(null, PlatformWords.Why(e)); }
    }

    public async ValueTask<IAdminLine?> ConnectAsync(string pipe)
    {
        // Identification: the helper may see who asks, it can never act as them
        var s = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try { await s.ConnectAsync(0).ConfigureAwait(true); return new PipeLine(s); }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { s.Dispose(); return null; }
    }

    private sealed class PipeLine(NamedPipeClientStream pipe) : IAdminLine
    {
        private readonly StreamReader _in = new(pipe, new UTF8Encoding(false));

        public async ValueTask<string?> WriteAsync(string line)
        {
            try { await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")).ConfigureAwait(true); return null; }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { return PlatformWords.Why(e); }
        }

        public async ValueTask<string?> ReadAsync()
        {
            try { return await _in.ReadLineAsync().ConfigureAwait(true); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { return null; }
        }

        public void Dispose() => pipe.Dispose();
    }
}
