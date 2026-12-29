using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Installer;

/// <summary>Where native/installer is, and how its scripts are run by the tests: only ever with -DryRun.</summary>
static class InstallerFiles
{
    public static string Dir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
            string c = Path.Combine(d.FullName, "native", "installer");
            if (File.Exists(Path.Combine(c, "put-windows-back-native.ps1"))) return c;
        }
        throw new DirectoryNotFoundException("native/installer was not found above the tests");
    }

    /// The repository's root (native/ is in it).
    public static string Repo() => Path.GetFullPath(Path.Combine(Dir(), "..", ".."));

    public static string Read(params string[] rel) => File.ReadAllText(Path.Combine(new[] { Repo() }.Concat(rel).ToArray())).Replace("\r\n", "\n");

    /// Run one script with Windows PowerShell 5.1; null on a machine without it.
    public static (int Code, List<string> Lines)? Run(string script, IDictionary<string, string?>? env, params string[] args)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(ps)) return null;
        var psi = new ProcessStartInfo(ps) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(args)) psi.ArgumentList.Add(a);
        if (env != null) foreach (var (k, v) in env) { if (v == null) psi.Environment.Remove(k); else psi.Environment[k] = v; }
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60000), script + " did not finish in 60 s");
        Assert.True(err.Result.Trim().Length == 0, script + " wrote to stderr: " + err.Result);
        return (p.ExitCode, text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).ToList());
    }
}

/// <summary>
/// lane n-install: native/installer/put-windows-back-native.ps1, the gate in front of every install and uninstall. Run
/// ONLY with -DryRun and made-up processes: nothing is listed, started, ended or restored here, and no log is written.
/// </summary>
public class PutWindowsBackTests
{
    sealed record Proc(int pid, string name, string path, string cmd);

    static Proc P(TestDir d, int pid, string rel, string cmd = "") => new(pid, Path.GetFileName(rel), Path.Combine(d.Path, "app", rel), cmd);

    static TestDir Native(bool restore = true)
    {
        var d = new TestDir("putback");
        d.Write(Path.Combine("app", "MantleNative.exe"), "not a real exe");
        if (restore) d.Write(Path.Combine("app", "tools", "restore-windows-native.ps1"), "throw 'a dry run never runs this'");
        return d;
    }

    static TestDir Electron()
    {
        var d = new TestDir("putback");
        d.Write(Path.Combine("app", "Mantle.exe"), "not a real exe");
        d.Write(Path.Combine("app", "resources", "app", "tools", "restore-windows.ps1"), "throw 'a dry run never runs this'");
        return d;
    }

    static (int Code, List<string> Lines)? Play(TestDir d, Proc[] before, Proc[]? afterQuit = null, Proc[]? afterRestore = null, int code = 0, string[]? says = null, bool brief = false)
    {
        string file = d.Write("assume.json", JsonSerializer.Serialize(new {
            before, afterQuit = afterQuit ?? [], afterRestore = afterRestore ?? [], restoreCode = code, restoreLines = says ?? ["verified: the taskbar is as it was"],
        }));
        var args = new List<string> { "-DryRun", "-Assume", file, "-InstallDir", Path.Combine(d.Path, "app") };
        if (brief) args.Add("-Brief");
        return InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "put-windows-back-native.ps1"), null, [.. args]);
    }

    static void Is(int code, string[] wanted, (int Code, List<string> Lines) got)
    {
        string all = string.Join("\n", got.Lines);
        Assert.True(got.Code == code, $"exit {got.Code}, not {code}\n{all}");
        int at = -1;
        foreach (var w in wanted) {
            int i = got.Lines.FindIndex(at + 1, l => l.Contains(w, StringComparison.Ordinal));
            Assert.True(i > at, $"expected, after line {at}: {w}\n--- got ---\n{all}");
            at = i;
        }
    }

    [Fact]
    public void INST010_a_running_native_Mantle_is_asked_to_quit_before_its_restore_script_runs()
    {
        using var d = Native();
        if (Play(d, [P(d, 11, "MantleNative.exe", "--live"), P(d, 12, "Mantle.Sidecar.exe")]) is not { } r) return;
        Is(0, ["asking Mantle (pid 11) to put Windows back and quit", "MantleNative.exe\" --quit", "Mantle quit and put Windows back",
            @"would run: " + Path.Combine(d.Path, "app", "tools", "restore-windows-native.ps1"), "restore-windows-native.ps1: verified", "Windows is back, and nothing runs from"], r);
    }

    [Fact]
    public void INST010_a_running_Electron_Mantle_is_put_away_by_its_own_road_and_only_its_window_process_is_asked()
    {
        using var d = Electron();
        if (Play(d, [P(d, 21, "Mantle.exe", "--live"), P(d, 22, "Mantle.exe", "--type=gpu-process"), P(d, 23, @"resources\app\sidecar\bin\Mantle.Sidecar.exe")]) is not { } r) return;
        Is(0, ["asking Mantle (pid 21) to put Windows back and quit", "Mantle.exe\" --quit", "Mantle quit and put Windows back",
            "would run: " + Path.Combine(d.Path, "app", "resources", "app", "tools", "restore-windows.ps1"), "restore-windows.ps1: verified", "Windows is back"], r);
    }

    [Fact]
    public void INST010_a_Mantle_that_does_not_finish_quitting_is_left_to_the_restore_script_and_said()
    {
        using var d = Native();
        var mantle = P(d, 11, "MantleNative.exe", "--live");
        if (Play(d, [mantle], afterQuit: [mantle]) is not { } r) return;
        Is(0, ["asking Mantle (pid 11)", "Mantle did not finish quitting in 45 s (MantleNative.exe 11); the restore script stops it", "verified"], r);
    }

    [Fact]
    public void INST010_without_a_Mantle_what_else_runs_from_the_folder_is_named()
    {
        using var d = Native();
        if (Play(d, [P(d, 12, "Mantle.Sidecar.exe")]) is not { } r) return;
        Is(0, ["no Mantle is running, but these are, from its folder: Mantle.Sidecar.exe 12", "verified"], r);
        Assert.DoesNotContain(r.Lines, l => l.Contains("--quit"));
    }

    [Fact]
    public void INST011_only_an_answer_that_ended_well_and_starts_with_verified_counts()
    {
        using var d = Native();
        foreach (var (code, says) in new (int, string[])[] {
            (1, ["verified: the taskbar", "NOT VERIFIED - a Mantle could not be stopped"]),   // a good line, a bad end
            (0, ["the taskbar was not verified"]),                                              // a good end, no such line
            (0, ["NOT VERIFIED - the taskbar is hidden"]),
            (0, []),
        }) {
            if (Play(d, [], code: code, says: says) is not { } r) return;
            Is(1, ["Windows is NOT confirmed back: the restore script did not confirm it (" + (says.LastOrDefault() ?? "it said nothing")], r);
            Assert.DoesNotContain(r.Lines, l => l.StartsWith("Windows is back"));
        }
    }

    [Fact]
    public void INST011_a_copy_without_its_restore_script_stops_the_install_even_when_nothing_runs()
    {
        using var d = Native(restore: false);
        if (Play(d, []) is not { } r) return;
        Is(1, ["Windows is NOT confirmed back: ", ], r);
        Assert.Contains("restore-windows-native.ps1 is missing, so Windows cannot be checked", r.Lines[^1]);
    }

    [Fact]
    public void INST011_an_empty_folder_has_nothing_to_put_back()
    {
        using var d = new TestDir("putback");
        if (Play(d, []) is not { } r) return;
        Is(0, ["Mantle is not running", "nothing installed in", "Windows is back, and nothing runs from"], r);
        Assert.DoesNotContain(r.Lines, l => l.Contains("would run"));
    }

    [Fact]
    public void INST012_what_still_runs_after_the_restore_stops_everything_but_an_uninstaller_in_place_does_not()
    {
        using var d = Native();
        if (Play(d, [], afterRestore: [P(d, 12, "Mantle.Sidecar.exe")]) is not { } bad) return;
        Is(1, ["verified", "these still run from"], bad);
        Assert.Contains("Mantle.Sidecar.exe 12", bad.Lines[^1]);

        var self = P(d, 31, "Uninstall Mantle.exe");
        if (Play(d, [self], afterRestore: [self]) is not { } ok) return;
        Is(0, ["Mantle is not running", "Windows is back"], ok);
    }

    [Fact]
    public void INST012_a_Mantle_from_another_folder_is_never_asked_and_never_counted()
    {
        using var d = Native();
        var other = new[] { new Proc(41, "MantleNative.exe", Path.Combine(d.Path, "app2", "MantleNative.exe"), "--live"), new Proc(42, "Mantle.exe", @"X:\clone\Mantle.exe", "--live") };
        if (Play(d, other, afterRestore: other) is not { } r) return;
        Is(0, ["Mantle is not running", "Windows is back"], r);
        // The test's own folder is taken out first: its random name can hold any two digits. What is left never names a
        // process of the other folder, and never has the words for asking, waiting for or counting one.
        foreach (var line in r.Lines) {
            string said = line.Replace(d.Path, "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"(?i)\b4[12]\b|--quit|asking Mantle|did not finish quitting|these are, from its folder|still run from|app2|X:\\clone", said);
        }
    }

    [Fact]
    public void INST013_the_installers_box_gets_one_line_the_reason()
    {
        using var d = Native();
        if (Play(d, [P(d, 11, "MantleNative.exe", "--live")], code: 1, says: ["NOT VERIFIED - the taskbar is hidden"], brief: true) is not { } r) return;
        Assert.Equal(1, r.Code);
        Assert.Equal(["Windows is NOT confirmed back: the restore script did not confirm it (NOT VERIFIED - the taskbar is hidden)."], r.Lines);
    }

    [Fact]
    public void INST012_the_script_ends_no_process_itself_and_a_dry_run_without_made_up_answers_refuses()
    {
        string code = Regex.Replace(InstallerFiles.Read("native", "installer", "put-windows-back-native.ps1"), @"(?m)^\s*#.*$", "");
        Assert.DoesNotMatch(new Regex(@"Stop-Process|taskkill|\.Kill\(|TerminateProcess|Remove-Item|Move-Item", RegexOptions.IgnoreCase), code);
        using var d = Native();
        var r = InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "put-windows-back-native.ps1"), null, "-DryRun", "-InstallDir", Path.Combine(d.Path, "app"));
        if (r is not { } got) return;
        Is(1, ["-DryRun needs -Assume"], got);
    }
}
