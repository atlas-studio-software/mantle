using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Mantle.Core.Boot;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>
/// lane r12-boot: native/tools/install-autostart.ps1, switch-back.ps1 and switch-to-native.ps1, run ONLY with
/// -DryRun (they print what they would do and change nothing: no schtasks call, no process, no restore). The
/// Task Scheduler is never read here either: the installer's -AssumeTask stands in for it. Windows PowerShell
/// 5.1 (powershell.exe) runs them, the floor they are written for; a machine without it skips (returns).
/// </summary>
public class BootScriptTests
{
    static string? ToolsDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
            foreach (var c in new[] { Path.Combine(d.FullName, "tools"), Path.Combine(d.FullName, "native", "tools") })
                if (File.Exists(Path.Combine(c, "switch-back.ps1")) && File.Exists(Path.Combine(c, "install-autostart.ps1"))) return c;
        }
        return null;
    }

    static string? PowerShell()
    {
        if (!OperatingSystem.IsWindows()) return null;
        string p = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(p) ? p : null;
    }

    /// Run a script with -DryRun (always added) and the given arguments; its stdout lines and exit code.
    static (int Code, List<string> Lines)? DryRun(string script, params string[] args)
    {
        string? ps = PowerShell();
        string? tools = ToolsDir();
        Assert.True(tools != null, "native/tools was not found above the tests");
        if (ps == null) return null;
        var psi = new ProcessStartInfo(ps) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetTempPath() };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(tools!, script), "-DryRun" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60000), script + " -DryRun did not finish in 60 s");
        string e = err.Result;
        Assert.True(e.Trim().Length == 0, script + " wrote to stderr: " + e);
        return (p.ExitCode, text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList());
    }

    static void InOrder(List<string> lines, params string[] wanted)
    {
        int at = -1;
        foreach (var w in wanted) {
            int i = lines.FindIndex(at + 1, l => l.Contains(w, StringComparison.Ordinal));
            Assert.True(i > at, $"expected, after line {at}: {w}\n--- got ---\n" + string.Join("\n", lines));
            at = i;
        }
    }

    [Fact]
    public void BOOT005_BOOT006_the_installers_dry_run_prints_LogonTask_Xml_exactly_and_the_schtasks_command()
    {
        using var d = new TestDir("boot");
        string exe = d.Write(Path.Combine("A&B O'Neil", "Mantle Native", "MantleNative.exe"), "not a real exe");
        const string user = @"PC\A&B O'Neil";
        string log = d.File(Path.Combine("A&B O'Neil", "mantle-native.log"));
        var r = DryRun("install-autostart.ps1", "-Exe", exe, "-User", user, "-Log", log);
        if (r == null) return;
        var (code, lines) = r.Value;
        Assert.True(code == 0, "exit " + code + ":\n" + string.Join("\n", lines));
        int a = lines.IndexOf("----- task xml -----"), b = lines.IndexOf("----- end task xml -----");
        Assert.True(a >= 0 && b > a, string.Join("\n", lines));
        string printed = string.Join("\n", lines.Skip(a + 1).Take(b - a - 1));
        string want = LogonTask.Xml(user, exe, log).Replace("\r\n", "\n").TrimEnd('\n');
        Assert.Equal(want, printed);
        Assert.Contains(lines, l => l.StartsWith("would run: schtasks.exe /Create /TN \"Mantle Native\" /XML ", StringComparison.Ordinal) && l.EndsWith(" /F", StringComparison.Ordinal) && l.Contains("mantle-native-logon-task.xml"));
        Assert.Contains("install-autostart: DRY RUN, nothing is changed", lines);
        Assert.Contains($"  runs: \"{exe}\" --live \"--log={log}\"", lines);
    }

    [Fact]
    public void BOOT006_a_program_that_is_not_there_or_not_named_is_said_and_nothing_is_registered()
    {
        using var d = new TestDir("boot");
        string gone = d.File("MantleNative.exe");
        foreach (var (args, said) in new[] { (new[] { "-Exe", gone }, "install-autostart: no MantleNative.exe at " + gone), (Array.Empty<string>(), "install-autostart: -Exe <path to MantleNative.exe> is required") })
        {
            var r = DryRun("install-autostart.ps1", args);
            if (r == null) return;
            Assert.Equal(1, r.Value.Code);
            Assert.Contains(r.Value.Lines, l => l.StartsWith(said, StringComparison.Ordinal));
            Assert.DoesNotContain(r.Value.Lines, l => l.Contains("schtasks", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void BOOT008_the_installers_OnlyIfExe_says_what_LogonTask_OnlyIfExe_says()
    {
        const string exe = @"C:\Apps\Mantle Native\MantleNative.exe";
        string baseDir = Path.GetTempPath();
        string N = LogonTask.Name;
        (int, List<string>)? Run(string assume) => DryRun("install-autostart.ps1", "-Uninstall", "-OnlyIfExe", exe, "-AssumeTask", assume);

        var none = Run("<none>");
        if (none == null) return;
        Assert.Equal(0, none.Value.Item1);
        Assert.Contains(LogonTask.OnlyIfExe(N, null, exe, baseDir).Line, none.Value.Item2);

        var noExec = Run("<no-exec>")!.Value;
        Assert.Equal(0, noExec.Item1);
        Assert.Contains(LogonTask.OnlyIfExe(N, Array.Empty<string>(), exe, baseDir).Line, noExec.Item2);

        string[] other = { @"C:\Users\x\AppData\Local\Programs\Mantle\Mantle.exe", "MantleNative.exe" };
        var left = Run(string.Join("|", other))!.Value;
        Assert.Equal(0, left.Item1);
        Assert.Contains(LogonTask.OnlyIfExe(N, other, exe, baseDir).Line, left.Item2);
        Assert.DoesNotContain(left.Item2, l => l.Contains("schtasks", StringComparison.Ordinal));

        // case differs (quotes are the C# rule's test: PowerShell 5.1's -File argument parsing mangles embedded quotes)
        string[] mine = { @"C:\Other\tool.exe", exe.ToUpperInvariant() };
        Assert.True(LogonTask.OnlyIfExe(N, mine, exe, baseDir).Remove);
        var gone = Run(string.Join("|", mine))!.Value;
        Assert.Equal(0, gone.Item1);
        Assert.Contains("would run: schtasks.exe /Delete /TN \"Mantle Native\" /F", gone.Item2);
    }

    [Fact]
    public void BOOT007_the_uninstall_takes_the_task_away_then_puts_Windows_own_pop_ups_and_pieces_back()
    {
        var r = DryRun("install-autostart.ps1", "-Uninstall");
        if (r == null) return;
        Assert.True(r.Value.Code == 0, string.Join("\n", r.Value.Lines));
        InOrder(r.Value.Lines, "would run: schtasks.exe /Delete /TN \"Mantle Native\" /F", "restore-banners.ps1\"", "ramreclaim-undo.ps1\"", "would have removed the 'Mantle Native' logon task");
    }

    [Fact]
    public void One_shell_only_the_installer_registers_nothing_while_Electrons_task_is_on()
    {
        using var d = new TestDir("boot");
        string exe = d.Write("MantleNative.exe", "not a real exe");
        (int Code, List<string> Lines)? Run(string electron) => DryRun("install-autostart.ps1", "-Exe", exe, "-User", @"PC\someone", "-Log", d.File("n.log"), "-AssumeElectron", electron);
        var on = Run("on");
        if (on == null) return;
        Assert.Equal(1, on.Value.Code);
        Assert.Contains(on.Value.Lines, l => l.Contains("still starts at sign-in", StringComparison.Ordinal) && l.Contains("nothing was registered", StringComparison.Ordinal));
        Assert.DoesNotContain(on.Value.Lines, l => l.Contains("schtasks", StringComparison.Ordinal));
        foreach (string fine in new[] { "off", "none" }) {
            var ok = Run(fine)!.Value;
            Assert.Equal(0, ok.Code);
            Assert.Contains(ok.Lines, l => l.StartsWith("would run: schtasks.exe /Create /TN \"Mantle Native\"", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Switch_back_dry_run_prints_quit_wait_verified_restore_then_the_two_tasks_and_changes_nothing()
    {
        const string exe = @"X:\Apps\Mantle Native\MantleNative.exe";
        var r = DryRun("switch-back.ps1", "-Exe", exe, "-StartElectron");
        if (r == null) return;
        var (code, lines) = r.Value;
        Assert.True(code == 0, "exit " + code + ":\n" + string.Join("\n", lines));
        InOrder(lines,
            "switch-back: DRY RUN, nothing is changed",
            "step 1: ask native Mantle to put Windows back and quit",
            $"would run: \"{exe}\" --quit",
            "step 2: wait up to 30 s until no MantleNative.exe",
            "step 3: put Windows back and require 'verified'",
            @"-File ""X:\Apps\Mantle Native\tools\restore-windows.ps1"" -StateFile ",
            "require exit 0 and a line starting 'verified:'",
            "step 4: disable the native logon task 'Mantle Native'",
            "would run: schtasks.exe /Change /TN \"Mantle Native\" /DISABLE",
            "step 5: enable Electron's logon task 'Mantle'",
            "would run: schtasks.exe /Change /TN Mantle /ENABLE",
            "step 6: start Electron's task now",
            "would run: schtasks.exe /Run /TN Mantle",
            "switch-back: dry run done; nothing was changed");
        Assert.Contains(lines, l => l.StartsWith("step 2:", StringComparison.Ordinal) && l.Contains("(never killed here)", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("-NoKill", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("STOPPED", StringComparison.Ordinal));

        var noStart = DryRun("switch-back.ps1", "-Exe", exe)!.Value;
        Assert.Contains(noStart.Item2, l => l.StartsWith("step 6: skipped (no -StartElectron)", StringComparison.Ordinal));
        Assert.DoesNotContain(noStart.Item2, l => l.Contains("would run: schtasks.exe /Run", StringComparison.Ordinal));
    }

    [Fact]
    public void Switch_to_native_dry_run_quits_Electron_with_its_own_command_restores_verified_then_flips_the_tasks()
    {
        const string exe = @"X:\Apps\Mantle Native\MantleNative.exe";
        var r = DryRun("switch-to-native.ps1", "-Exe", exe, "-ElectronClone", @"X:\clone", "-StartNative");
        if (r == null) return;
        var (code, lines) = r.Value;
        Assert.True(code == 0, "exit " + code + ":\n" + string.Join("\n", lines));
        InOrder(lines,
            "switch-to-native: DRY RUN, nothing is changed",
            "step 1: ask Electron Mantle to put Windows back and quit, with its own command",
            @"would run: X:\clone\node_modules\electron\dist\electron.exe . --quit",
            "step 2: wait up to 30 s until Electron is gone",
            "step 3: put Windows back and require 'verified'",
            @"-File X:\clone\tools\restore-windows.ps1 -StateFile ",
            "step 4: disable Electron's logon task 'Mantle'",
            "would run: schtasks.exe /Change /TN Mantle /DISABLE",
            "step 5: register (or re-point) the native logon task 'Mantle Native'",
            $" -Exe \"{exe}\" -TaskName \"Mantle Native\"",   // after -File <tools>\install-autostart.ps1 (asserted below)
            "step 6: start the native task now",
            "would run: schtasks.exe /Run /TN \"Mantle Native\"",
            "switch-to-native: dry run done; nothing was changed");
        Assert.Contains(lines, l => l.StartsWith("step 2:", StringComparison.Ordinal) && l.Contains(@"mantle\lockfile not held", StringComparison.Ordinal) && l.Contains("(never killed here)", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("would run: powershell.exe ", StringComparison.Ordinal) && l.Contains("install-autostart.ps1", StringComparison.Ordinal) && l.Contains($" -Exe \"{exe}\"", StringComparison.Ordinal));

        // an installed Electron: its own Mantle.exe --quit and the restore script inside its app folder
        var inst = DryRun("switch-to-native.ps1", "-Exe", exe, "-ElectronExe", @"X:\P\Mantle\Mantle.exe")!.Value;
        Assert.Equal(0, inst.Item1);
        InOrder(inst.Item2, @"would run: X:\P\Mantle\Mantle.exe --quit", @"-File X:\P\Mantle\resources\app\tools\restore-windows.ps1", "step 6: skipped (no -StartNative)");
    }

    const string Began = "2026-01-02T03:04:05.1234560+00:00";

    /// `live` is what has the pid when its turn comes ("null" = nothing); without it the process is still the listed one.
    static string Proc(int pid, int parent, string path, string args = "", string? began = Began, string? live = null) =>
        "{\"ProcessId\":" + pid + ",\"ParentProcessId\":" + parent + ",\"Name\":\"" + Path.GetFileName(path) + "\",\"ExecutablePath\":\"" + path.Replace("\\", "\\\\")
        + "\",\"CommandLine\":\"" + ("\"" + path + "\" " + args).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
        + (began == null ? "" : ",\"CreationDate\":\"" + began + "\"") + (live == null ? "" : ",\"Live\":" + live) + "}";

    /// `looks`: what each look says while the script waits for a process it could not check (ended, running, unreadable).
    static string Live(string name, string? start, params string[] looks) => "{\"Name\":\"" + name + "\",\"StartTime\":" + (start == null ? "null" : "\"" + start + "\"")
        + (looks.Length == 0 ? "" : ",\"Looks\":[" + string.Join(",", looks.Select(l => "\"" + l + "\"")) + "]") + "}";

    // A MADE-UP process list: the script never reads this PC's in a dry run.
    [Fact]
    public void The_native_rescue_ends_native_its_supervisor_and_its_sidecar_in_that_order_and_nothing_else()
    {
        using var d = new TestDir("rescue");
        const string dir = @"X:\Apps\Mantle Native", exe = dir + @"\MantleNative.exe", side = dir + @"\Mantle.Sidecar.exe";
        const string other = @"X:\Other\MantleNative.exe", electron = @"X:\m\node_modules\electron\dist\electron.exe", eSide = @"X:\m\sidecar\bin\Mantle.Sidecar.exe";
        string list = d.Write("procs.json", "[" + string.Join(",\n",
            Proc(100, 4, exe, "--live"),
            Proc(101, 100, side),                                             // native's own sidecar
            Proc(102, 100, side, "--supervise=100 --supervise-dir=X:\\p"),    // its supervisor
            Proc(103, 9, side),                                               // left behind: its parent is gone
            Proc(200, 4, exe, "--test --profile-name=t"),                     // a test instance of the same exe
            Proc(201, 200, side),
            Proc(202, 200, side, "--supervise=200 --supervise-test --profile-name=t"),
            Proc(300, 4, other, "--live"),                                    // another copy, from another folder
            Proc(301, 300, @"X:\Other\Mantle.Sidecar.exe"),
            Proc(302, 300, @"X:\Other\Mantle.Sidecar.exe", "--supervise=300"),
            Proc(400, 4, electron, ". --live"),                               // Electron's Mantle and its two helpers
            Proc(401, 400, eSide),
            Proc(402, 400, eSide, "--supervise=400"),
            Proc(1000, 4, @"X:\Windows\explorer.exe")) + "]");
        var r = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\shell-state.json", "-ProcessList", list);
        if (r == null) return;
        var (code, lines) = r.Value;
        Assert.True(code == 0, "exit " + code + ":\n" + string.Join("\n", lines));
        Assert.Equal(new[] { "  would end supervisor pid 102", "  would end native Mantle pid 100", "  would end sidecar pid 101", "  would end sidecar pid 103" },
            lines.Where(l => l.StartsWith("  would end", StringComparison.Ordinal)).ToArray());
        InOrder(lines, "DRY RUN, nothing is changed", "step 1:", "pid 102", "step 2:", "pid 100", "step 3:", "pid 101", "step 4: put Windows back",
            "would run: powershell.exe ", "dry run done; nothing was changed");
        string run = Assert.Single(lines, l => l.Contains("would run: powershell.exe", StringComparison.Ordinal));
        Assert.Contains("restore-windows.ps1", run);
        Assert.EndsWith(@"-StateFile X:\p\shell-state.json -NoKill", run);
    }

    [Fact]
    public void The_native_rescue_finds_a_supervisor_waiting_beside_a_dead_native_and_a_dry_run_reads_no_process_of_this_PC()
    {
        using var d = new TestDir("rescue");
        const string exe = @"X:\Apps\Mantle Native\MantleNative.exe", side = @"X:\Apps\Mantle Native\Mantle.Sidecar.exe";
        string list = d.Write("procs.json", "[" + Proc(102, 9, side, "--supervise=100") + "]");
        var r = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", list, "-RestartExplorer");
        if (r == null) return;
        Assert.Contains("  would end supervisor pid 102", r.Value.Lines);
        Assert.Contains(r.Value.Lines, l => l.EndsWith("-NoKill -RestartExplorer", StringComparison.Ordinal));

        var bare = DryRun("restore-windows-native.ps1", "-Exe", exe)!.Value;
        Assert.Equal(0, bare.Code);
        Assert.DoesNotContain(bare.Lines, l => l.Contains(" pid ", StringComparison.Ordinal));
        Assert.Contains(bare.Lines, l => l.Contains("does not look at the running programs", StringComparison.Ordinal));

        // The real path, read as text only: it is never run here.
        string src = File.ReadAllText(Path.Combine(ToolsDir()!, "restore-windows-native.ps1"));
        Assert.Contains("if ($ProcessList -and -not $DryRun)", src);
        Assert.Contains("elseif (-not $DryRun) {", src);
        Assert.Equal(1, src.Split("Get-CimInstance").Length - 1);
        // one place ends anything: through the held process object, after the rule was asked, never by a bare pid
        Assert.DoesNotContain("Stop-Process", src);
        Assert.DoesNotContain("taskkill", src);
        Assert.Equal(1, src.Split(".Kill()").Length - 1);
        InOrder(src.Replace("\r\n", "\n").Split('\n').ToList(), "$live = Get-Process -Id $id", "$live.Handle) { $start = $live.StartTime }",
            "$verdict = StillTheListed $p $name $start", "if ($verdict -eq 'unknown' -and (EndsByItself $live $now $id))", "if ($verdict -ne 'same') { Problem", "$live.Kill()");
        Assert.Contains("if ($live.WaitForExit(250)) { return 'ended' } else { return 'running' }", src);   // "gone" is never a guess
        Assert.DoesNotContain("explorer.exe\"", src);
        string cmd = File.ReadAllText(Path.Combine(ToolsDir()!, "restore-windows-native.cmd"));
        Assert.Contains("\"%~dp0restore-windows-native.ps1\" %*", cmd);
    }

    [Fact]
    public void The_native_rescue_leaves_a_pid_alone_that_has_gone_to_another_program()
    {
        using var d = new TestDir("rescue");
        const string dir = @"X:\Apps\Mantle Native", exe = dir + @"\MantleNative.exe", side = dir + @"\Mantle.Sidecar.exe";
        string list = d.Write("procs.json", "[" + string.Join(",\n",
            Proc(100, 4, exe, "--live", live: Live("MantleNative", "2026-01-02T04:04:05.1230000+01:00")),    // the same moment, read the other way
            Proc(101, 100, side, live: Live("notepad", "2026-01-02T03:09:00Z")),                             // another program
            Proc(102, 100, side, "--supervise=100", live: "null"),                                           // ended by itself
            Proc(103, 100, side, live: Live("Mantle.Sidecar", "2026-01-02T03:04:06Z")),                      // the same name, started later
            Proc(104, 100, side, live: Live("notepad", null)),
            Proc(105, 100, side, live: Live("notepad", Began))) + "]");
        var r = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", list);
        if (r == null) return;
        Assert.Equal(new[] { "  would end native Mantle pid 100" }, r.Value.Lines.Where(l => l.StartsWith("  would end", StringComparison.Ordinal)).ToArray());
        Assert.Contains("  supervisor pid 102 is already gone", r.Value.Lines);
        foreach (int pid in new[] { 101, 103, 104, 105 })
            Assert.Contains(r.Value.Lines, l => l.StartsWith($"  sidecar pid {pid} is already gone (another program", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Value.Lines, l => l.Contains("PROBLEM", StringComparison.Ordinal) || l.Contains("NOT VERIFIED", StringComparison.Ordinal));
    }

    [Fact]
    public void The_native_rescue_does_not_end_what_it_cannot_check_and_says_so()
    {
        using var d = new TestDir("rescue");
        const string dir = @"X:\Apps\Mantle Native", exe = dir + @"\MantleNative.exe", side = dir + @"\Mantle.Sidecar.exe";
        string list = d.Write("procs.json", "[" + string.Join(",\n",
            Proc(100, 4, exe, "--live", live: Live("MantleNative", null)),
            Proc(101, 100, side, began: null, live: Live("Mantle.Sidecar", Began))) + "]");
        var r = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", list);
        if (r == null) return;
        Assert.DoesNotContain(r.Value.Lines, l => l.StartsWith("  would end", StringComparison.Ordinal));
        InOrder(r.Value.Lines, "PROBLEM  native Mantle pid 100 was not ended: Windows does not say when it started", "PROBLEM  sidecar pid 101 was not ended",
            "NOT VERIFIED", "  - native Mantle pid 100", "  - sidecar pid 101", "dry run done; nothing was changed");
    }

    // The installer trial of 12-29: the sidecar ended by itself once native was gone, Windows did not tell its start time
    // any more, and a rescue that had worked said NOT VERIFIED.
    [Fact]
    public void The_native_rescue_waits_for_a_sidecar_that_is_just_ending_and_still_reports_one_that_stays()
    {
        using var d = new TestDir("rescue");
        const string dir = @"X:\Apps\Mantle Native", exe = dir + @"\MantleNative.exe", side = dir + @"\Mantle.Sidecar.exe";
        string ending = Proc(101, 100, side, live: Live("Mantle.Sidecar", null, "ended"));
        string slower = Proc(102, 100, side, live: Live("Mantle.Sidecar", null, "unreadable", "running", "ended"));
        string stays = Proc(103, 100, side, live: Live("Mantle.Sidecar", null, "unreadable", "running"));
        string another = Proc(104, 100, side, live: Live("notepad", null, "running"));
        (int Code, List<string> Lines)? Run(string file, params string[] procs) =>
            DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", d.Write(file, "[" + Proc(100, 4, exe, "--live") + "," + string.Join(",", procs) + "]"));

        var gone = Run("ending.json", ending, slower, another);
        if (gone == null) return;
        Assert.Contains("  sidecar pid 101 is already gone", gone.Value.Lines);
        Assert.Contains("  sidecar pid 102 is already gone", gone.Value.Lines);
        Assert.Contains(gone.Value.Lines, l => l.StartsWith("  sidecar pid 104 is already gone (another program", StringComparison.Ordinal));
        Assert.DoesNotContain(gone.Value.Lines, l => l.Contains("PROBLEM", StringComparison.Ordinal) || l.Contains("NOT VERIFIED", StringComparison.Ordinal));

        var left = Run("stays.json", ending, stays)!.Value;
        InOrder(left.Lines, "sidecar pid 101 is already gone", "PROBLEM  sidecar pid 103 was not ended: Windows does not say when it started", "NOT VERIFIED", "  - sidecar pid 103");
        foreach (var lines in new[] { gone.Value.Lines, left.Lines })
            Assert.Equal(new[] { "  would end native Mantle pid 100" }, lines.Where(l => l.StartsWith("  would end", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public void The_native_rescue_says_a_native_whose_folder_cannot_be_read_and_never_calls_it_not_running()
    {
        using var d = new TestDir("rescue");
        const string exe = @"X:\Apps\Mantle Native\MantleNative.exe";
        static string NoPath(int pid, string cmd) => "{\"ProcessId\":" + pid + ",\"ParentProcessId\":4,\"Name\":\"MantleNative.exe\",\"ExecutablePath\":null,\"CommandLine\":" + cmd + ",\"CreationDate\":\"" + Began + "\"}";
        var r = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", d.Write("procs.json", "[" + NoPath(100, "null") + "," + NoPath(200, "\"MantleNative.exe --test\"") + "]"));
        if (r == null) return;
        Assert.DoesNotContain(r.Value.Lines, l => l.StartsWith("  would end", StringComparison.Ordinal) || l.Contains("not running", StringComparison.Ordinal) || l.Contains("pid 200", StringComparison.Ordinal));
        InOrder(r.Value.Lines, "PROBLEM  MantleNative.exe pid 100 was not ended: Windows does not say which folder", "step 4:", "NOT VERIFIED", "  - MantleNative.exe pid 100");

        var none = DryRun("restore-windows-native.ps1", "-Exe", exe, "-StateFile", @"X:\p\s.json", "-ProcessList", d.Write("none.json", "[]"))!.Value;
        Assert.Contains("  native Mantle is not running: nothing to end", none.Lines);
        Assert.DoesNotContain(none.Lines, l => l.Contains("NOT VERIFIED", StringComparison.Ordinal));
    }
}
