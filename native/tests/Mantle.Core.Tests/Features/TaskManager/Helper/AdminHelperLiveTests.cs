using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Helper;

// The one test with the real administrator helper: built, set up, used and removed on a throwaway cloud machine.
// CiFact skips it everywhere else, and it checks once more itself that it is on GitHub's own runner.
public sealed class AdminHelperLiveTests
{
    private const string Task = "Mantle test program";

    [CiFact]
    public void The_real_helper_lets_native_in_and_ends_a_program_of_the_systems_account()
    {
        Assert.Equal(("true", "github-hosted"), (Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")));
        var root = AdminHelperTests.Root();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var known = Path.Combine(local, "MantleNative", "test-" + Guid.NewGuid().ToString("N")[..8]);
        var unknown = Path.Combine(local, "NotMantle-" + Guid.NewGuid().ToString("N")[..8]);
        var program = "mantletest" + Guid.NewGuid().ToString("N")[..8];
        var exe = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "ProgramData", program + ".exe");
        try
        {
            Run("powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(root, "sidecar", "elevated", "build.ps1"));
            CopyClient(root, known); CopyClient(root, unknown);
            Assert.True(Ask(known, root, "setup").GetProperty("ok").GetBoolean());

            // a made-up program of the system's own account: an administrator without the debug privilege may not end it
            File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
            Run("schtasks", "/Create", "/F", "/TN", Task, "/SC", "ONCE", "/ST", "00:00", "/RU", "SYSTEM", "/TR", exe + " -n 600 127.0.0.1");
            Run("schtasks", "/Run", "/TN", Task);
            Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(100); return Process.GetProcessesByName(program).Length == 1; }, 15_000), "the test program did not start");
            using var p = Process.GetProcessesByName(program).Single();
            var (pid, created) = (p.Id.ToString(CultureInfo.InvariantCulture), p.StartTime.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture));

            var stranger = Ask(unknown, root, "end", pid, created, "yes");
            Assert.False(stranger.GetProperty("ok").GetBoolean());
            Assert.Contains("not under a known Mantle folder", stranger.GetProperty("reason").GetString());

            var asks = Ask(known, root, "end", pid, created);
            Assert.True(asks.GetProperty("needsConfirm").GetBoolean(), asks.GetRawText());
            Assert.False(p.HasExited);

            var other = Ask(known, root, "end", pid, "1", "yes");   // the same number with another start: not this one
            Assert.False(other.GetProperty("ok").GetBoolean());
            Assert.False(p.HasExited);

            var done = Ask(known, root, "end", pid, created, "yes");
            Assert.True(done.GetProperty("ok").GetBoolean(), done.GetRawText());
            Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(100); return Process.GetProcessesByName(program).Length == 0; }, 10_000), "the program is still there");
        }
        finally
        {
            Quietly(() => Run("schtasks", "/End", "/TN", Task));
            Quietly(() => Run("schtasks", "/Delete", "/F", "/TN", Task));
            Quietly(() => Ask(known, root, "remove"));
            foreach (var d in new[] { known, unknown }) Quietly(() => Directory.Delete(d, true));
            Quietly(() => File.Delete(exe));
        }
    }

    private static void Quietly(Action a) { try { a(); } catch (Exception) { } }

    private static void CopyClient(string root, string to)
    {
        var bin = Path.Combine(root, "native", "tests", "Mantle.AdminClient", "bin");
        var built = Directory.GetFiles(bin, "MantleNative.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).First();
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(built)!)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
    }

    private static JsonElement Ask(string client, string root, params string[] what)
    {
        var said = Run(Path.Combine(client, "MantleNative.exe"), what.Prepend(root).ToArray());
        return JsonDocument.Parse(said).RootElement.Clone();
    }

    private static string Run(string file, params string[] args)
    {
        var how = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) how.ArgumentList.Add(a);
        using var p = Process.Start(how)!;
        var err = p.StandardError.ReadToEndAsync();
        var said = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(120_000), file + " did not finish");
        Assert.True(p.ExitCode == 0, $"{Path.GetFileName(file)} {args.ElementAtOrDefault(1)} exit {p.ExitCode}: {said} {err.Result}");
        return said;
    }
}
