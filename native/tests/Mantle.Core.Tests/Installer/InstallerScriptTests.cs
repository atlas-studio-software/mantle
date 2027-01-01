using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Installer;

/// <summary>
/// lane n-install: what the TEXT of native/installer/mantle.nsi can prove (nothing here compiles or runs it: that is the
/// cloud workflow's job), and take-over-autostart.ps1 played on made-up tasks (-DryRun).
/// </summary>
public class InstallerScriptTests
{
    /// The script without its comments (a comment line starts with ; in this file).
    static string Nsi() => Regex.Replace(InstallerFiles.Read("native", "installer", "mantle.nsi"), @"(?m)^\s*;.*\n", "");

    static string Between(string text, string from, string to)
    {
        int a = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, "not found: " + from);
        int b = text.IndexOf(to, a, StringComparison.Ordinal);
        Assert.True(b > a, to + " not found after " + from);
        return text[a..b];
    }

    static string Setup(string nsi) => Between(nsi, "Section \"Mantle\"", "SectionEnd");
    static string Uninstall(string nsi) => Between(nsi, "Section \"Uninstall\"", "SectionEnd");

    /// Anything that changes a file, a shortcut or the registry outside the installer's own temp folder.
    static readonly Regex Touches = new(@"(?m)^\s*(?:RMDir|Delete|Rename|DeleteRegKey|WriteReg\w+|WriteUninstaller|CreateShortCut|CreateDirectory|File /r|File ""\$|Call (?:un\.)?renameFolder)\b.*$");

    [Fact]
    public void INST010_in_both_programs_Windows_is_confirmed_back_before_the_first_file_is_touched()
    {
        string nsi = Nsi();
        foreach (var (section, call) in new[] { (Setup(nsi), "Call mantleBack"), (Uninstall(nsi), "Call un.mantleBack") }) {
            int back = section.IndexOf(call, StringComparison.Ordinal), touched = Touches.Match(section).Index;
            Assert.True(back > 0 && touched > back, "a file is touched before " + call + ": " + Touches.Match(section).Value.Trim());
            // and once more right before the installed folder itself is moved, because Mantle can have started again
            int last = section.LastIndexOf(call, StringComparison.Ordinal);
            int moved = Regex.Match(section, @"StrCpy \$R1 ""\$INSTDIR""\s+StrCpy \$R2 ""\$INSTDIR\.old""").Index;
            Assert.True(last > back && moved > last, "the folder is not moved right after a second " + call);
        }
        // what runs before the section: nothing of the kind
        foreach (var init in new[] { "Function .onInit\n", "Function un.onInit\n", "Function ${UN}begin\n" })
            Assert.DoesNotMatch(Touches, Between(nsi, init, "FunctionEnd"));
    }

    [Fact]
    public void INST011_only_a_zero_from_the_check_goes_on_and_every_stop_ends_a_silent_run_with_3()
    {
        string nsi = Nsi();
        string back = Between(nsi, "Function ${UN}mantleBack", "FunctionEnd");
        Assert.Single(Regex.Matches(back, @"\$\{ExitDo\}"));
        Assert.Matches(@"\$\{If\} \$R8 == ""0""\s+\$\{ExitDo\}\s+\$\{EndIf\}", back);
        Assert.Contains("put-windows-back-native.ps1\" -InstallDir \"$INSTDIR\"", back);
        Assert.Matches(@"/SD IDCANCEL IDRETRY again\s+RMDir /r ""\$LOCALAPPDATA\\Programs\\Mantle\.new""\s+SetErrorLevel 3\s+Quit", back);

        string[] lines = nsi.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        // the one box that does wait, silent or not: an update left the PC with no Mantle at all, and somebody has to be told
        string[] waits = lines.Where(l => l.StartsWith("MessageBox ", StringComparison.Ordinal) && !l.Contains(" /SD ", StringComparison.Ordinal)).ToArray();
        if (nsi.Contains("Function broken", StringComparison.Ordinal)) {
            string broken = Between(nsi, "Function broken", "FunctionEnd");
            Assert.Contains(Assert.Single(waits), broken);
            Assert.Matches(@"Call writeResult\s+SetErrorLevel 5\s+MessageBox ", broken);   // the result is written before anybody has to press OK
        } else Assert.Empty(waits);
        // the one box a silent setup by hand answers with Yes: Smart App Control is on, install anyway? A person's No ends with 3
        int smart = Array.FindIndex(lines, l => l.StartsWith("MessageBox ", StringComparison.Ordinal) && l.EndsWith(" /SD IDYES IDYES smartGoesOn", StringComparison.Ordinal));
        Assert.True(smart > 0, "the Smart App Control box was not found");
        Assert.Contains("\"Smart App Control is on in Windows.", lines[smart]);
        Assert.Equal(["SetErrorLevel 3", "Quit", "smartGoesOn:"], lines[(smart + 1)..(smart + 4)]);
        for (int i = 0; i < lines.Length; i++) {
            if (lines[i].StartsWith("MessageBox ", StringComparison.Ordinal) && i != smart && !waits.Contains(lines[i])) Assert.Matches(@" /SD ID(OK|CANCEL)\b", lines[i]);   // a silent run never waits for a person
            // the one Quit that is not a failure: the person's own Cancel on "Remove Mantle?"
            if (lines[i] == "Quit") Assert.True(lines[i - 1] == "SetErrorLevel 3" || lines[i - 1].Contains("Remove Mantle?"), "a Quit with no code after: " + lines[i - 1]);
        }
    }

    [Fact]
    public void INST012_the_installer_ends_no_process_and_asks_for_no_administrator()
    {
        foreach (var file in new[] { "mantle.nsi", "put-windows-back-native.ps1", "take-over-autostart.ps1", "take-out-player.ps1" }) {
            string code = Regex.Replace(InstallerFiles.Read("native", "installer", file), @"(?m)^\s*[;#].*$", "");
            Assert.DoesNotMatch(new Regex(@"taskkill|Stop-Process|TerminateProcess|KillProc|\.Kill\(|RunAs|ExecShell", RegexOptions.IgnoreCase), code);
        }
        string nsi = Nsi();
        Assert.Equal("RequestExecutionLevel user", Assert.Single(Regex.Matches(nsi, @"RequestExecutionLevel \w+")).Value);
        // the machine's registry is never written; one line reads it: is Smart App Control on?
        const string smart = "  ReadRegDWORD $R0 HKLM \"SYSTEM\\CurrentControlSet\\Control\\CI\\Policy\" \"VerifiedAndReputablePolicyState\"\n";
        Assert.Equal(2, nsi.Split(smart).Length);
        nsi = nsi.Replace(smart, "");
        Assert.DoesNotMatch(@"\bHKLM\b|\bSHCTX\b|SetShellVarContext", nsi);
    }

    [Fact]
    public void INST016_the_settings_folder_is_never_named_and_the_only_folder_installed_or_removed_is_Mantles_own()
    {
        string nsi = Nsi();
        Assert.DoesNotMatch(new Regex(@"(?<!LOCAL)\$?\bAPPDATA\b", RegexOptions.IgnoreCase), nsi.Replace("LOCALAPPDATA", ""));
        Assert.Contains("InstallDir \"$LOCALAPPDATA\\Programs\\Mantle\"", nsi);
        Assert.Contains("StrCpy $INSTDIR \"$LOCALAPPDATA\\Programs\\Mantle\"", Between(nsi, "Function .onInit\n", "FunctionEnd"));   // /D= changes nothing
        Assert.Matches(@"GetFullPathName /SHORT \$2 ""\$LOCALAPPDATA\\Programs\\Mantle""\s+\$\{If\} \$1 != \$2", Between(nsi, "Function un.onInit\n", "FunctionEnd"));
        var whole = Regex.Matches(nsi, @"RMDir /r ""([^""]+)""").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(["$INSTDIR.new", "$INSTDIR.old", "$LOCALAPPDATA\\Programs\\Mantle.new"], whole);
    }

    [Fact]
    public void INST002_every_file_the_installer_names_is_in_the_published_folder()
    {
        string nsi = Nsi();
        // what publish.ps1 and Mantle.App.csproj put there, by the lists they carry themselves
        string publish = InstallerFiles.Read("native", "tools", "publish.ps1"), csproj = InstallerFiles.Read("native", "src", "Mantle.App", "Mantle.App.csproj");
        string restore = Regex.Match(publish, @"\$restoreSet = @\(([^)]*)\)").Groups[1].Value;
        string zipped = Regex.Match(publish, @"foreach \(\$s in @\(([^)]*)\)\)").Groups[1].Value;
        var there = Regex.Matches(restore + zipped, @"'([^']+)'").Select(m => "tools\\" + m.Groups[1].Value).Append("MantleNative.exe").ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("tools\\install-autostart.ps1", there);
        var named = Regex.Matches(nsi, @"\$INSTDIR(?:\.new)?\\([\w\\.-]+\.\w+)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("tools\\restore-windows-native.cmd", named);
        foreach (var n in named.Where(n => n != "Mantle.exe"))   // Mantle.exe is the Electron copy's, looked for and never installed
            Assert.True(there.Contains(n), n + " is named by mantle.nsi, and publish.ps1 -Zip does not put it in the folder");
        Assert.Equal("MantleNative.exe", Regex.Match(nsi, @"!define EXE ""([^""]+)""").Groups[1].Value);
        Assert.Contains("restore-windows-native.cmd", csproj);
        Assert.Matches(@"& \$publish .*-Zip", InstallerFiles.Read("native", "installer", "build-installer.ps1"));
        // the scripts it carries for itself are beside it
        foreach (Match m in Regex.Matches(nsi, @"File ""/oname=\$PLUGINSDIR\\([\w.-]+)"" ""([\w.-]+)"""))
            Assert.True(m.Groups[1].Value == m.Groups[2].Value && File.Exists(Path.Combine(InstallerFiles.Dir(), m.Groups[2].Value)), m.Value);
    }

    [Fact]
    public void INST004_the_Apps_entry_has_the_key_the_Electron_installer_writes()
    {
        // electron-builder: UUID v5 of the appId in its own namespace (docs/lanes/install.md says where that is written)
        string appId = Regex.Match(InstallerFiles.Read("installer", "electron-builder.yml"), @"(?m)^appId:\s*(\S+)").Groups[1].Value;
        byte[] ns = Convert.FromHexString("50e065bc313411e69bab38c9862bdaf3");
        byte[] h = SHA1.HashData([.. ns, .. Encoding.UTF8.GetBytes(appId)])[..16];
        h[6] = (byte)((h[6] & 0x0f) | 0x50); h[8] = (byte)((h[8] & 0x3f) | 0x80);
        string hex = Convert.ToHexString(h).ToLowerInvariant();
        string key = $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
        string nsi = Nsi();
        Assert.Equal(key, Regex.Match(nsi, @"!define APP_KEY ""([^""]+)""").Groups[1].Value);
        foreach (var v in new[] { "DisplayName", "DisplayVersion", "Publisher", "DisplayIcon", "UninstallString", "QuietUninstallString", "EstimatedSize" })
            Assert.Contains("\"${APPS_ENTRY}\" \"" + v + "\"", Setup(nsi));
        Assert.Contains("DeleteRegKey HKCU \"${APPS_ENTRY}\"", Uninstall(nsi));
        Assert.Contains("DeleteRegKey HKCU \"${INSTALL_ENTRY}\"", Uninstall(nsi));
    }

    [Fact]
    public void INST015_a_silent_install_starts_nothing_and_the_uninstaller_takes_only_its_own_task()
    {
        string nsi = Nsi();
        Assert.Matches(@"\$\{IfNot\} \$\{Silent\}\s+Exec '""\$INSTDIR\\\$\{EXE\}""'\s+\$\{EndIf\}", Setup(nsi));
        // the only other start is the one of an update, which had closed Mantle; it is reached with an update's id only
        int updates = 0;
        if (nsi.Contains("Function startMantle", StringComparison.Ordinal)) {
            Assert.Equal(@"Exec '""$INSTDIR\${EXE}""'", Assert.Single(Regex.Matches(Between(nsi, "Function startMantle", "FunctionEnd"), @"(?m)^\s*Exec\w* .*$")).Value.Trim());
            Assert.DoesNotContain("Call startMantle", Setup(nsi));
            updates = 1;
        }
        Assert.Equal(1 + updates, Regex.Matches(nsi, @"(?m)^\s*Exec\w* ").Count);
        Assert.Contains("-Uninstall -OnlyIfExe \"$INSTDIR\\${EXE}\"", Uninstall(nsi));
    }

    [Fact]
    public void INST001_the_setup_wears_the_icon_the_Electron_installer_draws_in_nine_sizes()
    {
        string nsi = Nsi(), build = InstallerFiles.Read("native", "installer", "build-installer.ps1");
        Assert.Contains("Icon \"${ICON}\"\nUninstallIcon \"${ICON}\"\n", nsi);
        Assert.Contains("& node (Join-Path $repo 'installer\\make-icon.js') $icon", build);
        Assert.Contains("\"/DICON=$icon\"", build);
        Assert.Contains("const SIZES = Object.freeze([16, 20, 24, 32, 40, 48, 64, 128, 256]);", InstallerFiles.Read("installer", "make-icon.js"));
    }

    [Fact]
    public void INST006_the_Start_menu_starts_Mantle_with_no_flag_the_restore_entry_says_what_it_does_and_the_desktop_stays_clean()
    {
        string nsi = Nsi();
        var made = Regex.Matches(nsi, @"(?m)^\s*CreateShortCut .+$").Select(m => m.Value.Trim()).ToArray();
        Assert.Equal(new[] {
            @"CreateShortCut ""${MENU}\Mantle.lnk"" ""$INSTDIR\${EXE}"" """" ""$INSTDIR\${EXE}"" 0",
            @"CreateShortCut ""${MENU}\Restore Windows taskbar.lnk"" ""$INSTDIR\tools\restore-windows-native.cmd"" """" ""$INSTDIR\${EXE}"" 0 SW_SHOWNORMAL """" ""Puts the Windows taskbar back the way it was before Mantle, with no Mantle running""",
        }, made);
        Assert.Matches(@"!define MENU ""\$SMPROGRAMS\\Mantle""", nsi);
        Assert.DoesNotContain("$DESKTOP", nsi);
    }

    [Fact]
    public void INST007_the_restore_entry_goes_past_the_script_policy_says_how_it_ended_and_waits_for_a_key()
    {
        string cmd = Regex.Replace(InstallerFiles.Read("native", "tools", "restore-windows-native.cmd"), @"(?m)^rem .*\n", "");
        Assert.Matches(@"(?s)powershell\.exe"" -NoProfile -ExecutionPolicy Bypass -File ""%~dp0restore-windows-native\.ps1"" %\*\nset ""MANTLE_RESTORE_CODE=%ERRORLEVEL%""\n" +
            @".*if ""%MANTLE_RESTORE_CODE%""==""0"" \(\n  echo Windows is back the way it was\. You can close this window\.\n\) else \(\n" +
            @"  echo The taskbar is not confirmed back yet\. Run this again, or press Ctrl\+Shift\+Esc,\n  echo select Windows Explorer, then Restart\.\n\)\n" +
            @".*\npause\nexit /b %MANTLE_RESTORE_CODE%\n$", cmd);
    }

    [Fact]
    public void INST013_the_box_says_the_reason_and_the_way_back_and_Retry_checks_again()
    {
        string back = Between(Nsi(), "Function ${UN}mantleBack", "FunctionEnd");
        Assert.Matches(@"(?s)\$\{Do\}.*put-windows-back-native\.ps1.*MessageBox MB_RETRYCANCEL\|MB_ICONEXCLAMATION ""Mantle could not confirm that Windows is back the way it was, so none of Mantle's files were touched\." +
            @"[^""]*\$R9[^""]*Start menu > Mantle > Restore Windows taskbar[^""]*Ctrl\+Shift\+Esc, select Windows Explorer, then Restart\."" /SD IDCANCEL IDRETRY again\s.*Quit\s+again:\s+\$\{Loop\}", back);
    }

    [Fact]
    public void INST015_a_start_at_sign_in_that_stays_is_said_with_its_reason_and_the_removal_goes_on()
    {
        string part = Between(Uninstall(Nsi()), "-Uninstall -OnlyIfExe", "Call un.mantleBack");
        Assert.Contains("Mantle's start at sign-in could not be taken away ($R9). Mantle is still being removed: delete the task named Mantle Native in Task Scheduler.", part);
        Assert.DoesNotMatch(@"\b(Quit|Abort)\b", part);
    }

    // ---- the one version number (docs/lanes/install.md "The version")

    [Fact]
    public void One_file_gives_the_version_to_the_program_the_installer_and_its_Apps_entry()
    {
        string version = InstallerFiles.Read("native", "VERSION").Trim();
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        // Both apps are released from this repository: a native version at or below the Electron one would be offered
        // the Electron installer as an update.
        string electron = Regex.Match(InstallerFiles.Read("package.json"), @"""version"":\s*""([^""]+)""").Groups[1].Value;
        Assert.True(Version.Parse(version) > Version.Parse(electron), $"native/VERSION {version} is not above package.json's {electron}");

        string nsi = Nsi();
        Assert.Contains("\"DisplayVersion\" \"${VERSION}\"", nsi);
        Assert.Contains("VIProductVersion \"${VERSION}.0\"", nsi);
        Assert.Contains("\"ProductVersion\" \"${VERSION}\"", nsi);
        Assert.DoesNotMatch(@"!define VERSION|\d+\.\d+\.\d+", nsi);   // no number of its own

        string publish = InstallerFiles.Read("native", "tools", "publish.ps1"), build = InstallerFiles.Read("native", "installer", "build-installer.ps1");
        Assert.Contains("\"-p:Version=$Version\"", publish);
        Assert.Contains("Join-Path $native 'VERSION'", build);
        Assert.DoesNotMatch(@"(?m)^\s*\[string\]\$Version", build);   // nobody types it
        Assert.Matches(@"& \$publish .*-Version \$version ", build);
        Assert.Contains("\"/DVERSION=$version\"", build);

        if (InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "build-installer.ps1"), null, "-DryRun", "-Out", Path.Combine(Path.GetTempPath(), "made-up")) is not { } r) return;
        Assert.Equal(0, r.Code);
        Assert.Contains(r.Lines, l => l.Contains("the release tag is v" + version));
        Assert.Contains(r.Lines, l => l.Contains("publish.ps1") && l.Contains("-Version " + version + " "));
        Assert.Contains(r.Lines, l => l.Contains("makensis") && l.Contains("/DVERSION=" + version + " "));
    }

    [Fact]
    public void A_build_that_was_given_no_version_says_it_is_a_development_build()
    {
        string props = InstallerFiles.Read("native", "Directory.Build.props");
        Assert.Matches(@"(?s)<PropertyGroup Condition=""'\$\(Version\)' == ''"">.*<InformationalVersion>development build</InformationalVersion>", props);
        foreach (var p in Directory.EnumerateFiles(Path.Combine(InstallerFiles.Repo(), "native", "src"), "*.csproj", SearchOption.AllDirectories))
            Assert.DoesNotMatch(@"<(Version|InformationalVersion|AssemblyVersion|FileVersion|VersionPrefix)>", File.ReadAllText(p));
        // and this very build is one
        string? carried = typeof(Mantle.Core.Boot.FirstStart).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.StartsWith("development build", carried);
    }

    // ---- the cloud run

    /// A cloud test run of a snapshot carries no workflow files (they are taken out so that they do not start), so there the
    /// test that reads the workflow is skipped and says why. On a PC a missing workflow stays a failure.
    sealed class WorkflowFactAttribute : FactAttribute
    {
        public WorkflowFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) return;
            if (!File.Exists(Path.Combine(InstallerFiles.Repo(), ".github", "workflows", "native-installer.yml")))
                Skip = "this cloud run's snapshot carries no workflow files, so native-installer.yml is not here to read; it is checked on a PC";
        }
    }

    static string Workflow() => Regex.Replace(InstallerFiles.Read(".github", "workflows", "native-installer.yml"), @"(?m)^\s*#.*\n", "");

    [WorkflowFact]
    public void INST030_the_workflow_is_started_by_hand_and_can_change_no_release()
    {
        string yml = Workflow();
        Assert.Equal("workflow_dispatch:", Between(yml, "on:\n", "concurrency:")["on:\n".Length..].Trim());
        Assert.Equal("contents: read", Assert.Single(Regex.Matches(yml, @"(?m)^\s*permissions:\s*\n\s*(.+)$")).Groups[1].Value);
        Assert.DoesNotMatch(new Regex(@"\bwrite\b|\bgh \w|git (tag|push)|action-gh-release|secrets\.|GITHUB_TOKEN|github\.token", RegexOptions.IgnoreCase), yml);
        // it runs the one script, so what a hand-started run and a cloud run prove is the same
        Assert.Equal("run: pwsh -NoProfile -File native/installer/ci-installer.ps1", Assert.Single(Regex.Matches(yml, @"\brun:.*")).Value.Trim());
    }

    /// The script without its comments (a line of its own starting with #).
    static string CiInstaller() => Regex.Replace(InstallerFiles.Read("native", "installer", "ci-installer.ps1"), @"(?m)^\s*#.*\n", "");

    [Fact]
    public void A_program_from_elsewhere_is_checked_against_its_pin_before_it_is_started()
    {
        string s = CiInstaller();
        Assert.Equal(2, Regex.Matches(s, @"(?m)^\$\w+Sha256 = '[0-9a-f]{64}'$").Count);
        Assert.Contains("if ($got -ne $sha256) { throw", Between(s, "function Get-Checked", "\n}\n"));
        // the only download there is, called twice, each time with a pin
        Assert.Single(Regex.Matches(s, @"curl\.exe|Invoke-WebRequest|Invoke-RestMethod|DownloadFile"));
        Assert.Equal(new[] { "$NsisSha256", "$ElectronSha256" }, Regex.Matches(s, @"(?m)^\s*Get-Checked "".+"" \S+ (\S+)$").Select(m => m.Groups[1].Value).ToArray());
        string nsis = Between(s, "Invoke-Step 'nsis'", "Invoke-Step 'electron'");
        Assert.True(nsis.IndexOf("Get-Checked", StringComparison.Ordinal) is var check && check > 0 && check < nsis.IndexOf("Start-Process -FilePath $exe", StringComparison.Ordinal));
        Assert.DoesNotMatch(new Regex(@"\bgh \w|git (tag|push)|GITHUB_TOKEN", RegexOptions.IgnoreCase), s);
    }

    [Fact]
    public void The_workflow_builds_with_the_script_that_reads_the_one_version_and_types_none()
    {
        string s = CiInstaller();
        Assert.Contains("'build-installer.ps1'), '-MakeNsis'", s);
        Assert.DoesNotMatch(@"-Version\b|/DVERSION|-p:Version", s);
        Assert.DoesNotContain("'" + InstallerFiles.Read("native", "VERSION").Trim() + "'", s);
        // and the test compares what was installed with the same file
        Assert.Contains("Join-Path $native 'VERSION'", InstallerFiles.Read("native", "installer", "ci-install-test.ps1"));
    }

    [Fact]
    public void The_whole_run_refuses_at_once_on_a_PC_and_makes_nothing()
    {
        // only the parameter stands before the refusal
        Assert.Matches(@"^param\(\[string\]\$Out = ''\)\s+if \(\$env:GITHUB_ACTIONS -ne 'true'\) \{\n  Write-Output 'INSTALLER-CI: refused: [^']+'\n  exit 2\n\}\n", CiInstaller().TrimStart());
        using var d = new TestDir("refusal");
        string to = Path.Combine(d.Path, "never-made");
        var env = new Dictionary<string, string?> { ["GITHUB_ACTIONS"] = null, ["RUNNER_ENVIRONMENT"] = null, ["CI"] = null };
        if (InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "ci-installer.ps1"), env, "-Out", to) is not { } r) return;
        Assert.Equal(2, r.Code);
        Assert.StartsWith("INSTALLER-CI: refused: ", Assert.Single(r.Lines));
        Assert.False(Directory.Exists(to));
    }

    [Fact]
    public void INST033_the_installed_copy_is_started_in_test_mode_and_must_have_its_helper()
    {
        string step = Between(InstallerFiles.Read("native", "installer", "ci-install-test.ps1"), "Step 'the installed copy starts in test mode, and quits'", "Wait-Baseline 'after the test-mode start'");
        foreach (string want in new[] { "Start-Process -FilePath $exe", "--test ", "'ready.json'", "mantle: the start job finished", "parts that failed", " sidecar ok: ", "'Mantle.Sidecar.exe'", "--quit", "Check-NoneRuns" })
            Assert.Contains(want, step);
        Assert.DoesNotContain("--live", step);
    }

    [Fact]
    public void INST037_the_install_test_refuses_at_once_on_a_PC_and_says_why()
    {
        string script = InstallerFiles.Read("native", "installer", "ci-install-test.ps1");
        // the refusal is the first statement: only comments and the parameters (plain text, nothing worked out) before it
        string first = Regex.Replace(script, @"(?m)^#.*\n", "").TrimStart();
        Assert.Matches(@"^param\(\n(?:  \[string\]\$\w+ = '[^'$]*',?\n)+\)\nif \(\$env:GITHUB_ACTIONS -ne 'true' -or \$env:RUNNER_ENVIRONMENT -ne 'github-hosted'\) \{\n  Write-Output 'INSTALL TEST: REFUSED \([^']+'\n  exit 3\n\}\n", first);

        // Played here with both names taken OUT of its environment, so it refuses on a build runner too.
        using var d = new TestDir("refusal");
        string to = Path.Combine(d.Path, "never-made");
        var env = new Dictionary<string, string?> { ["GITHUB_ACTIONS"] = null, ["RUNNER_ENVIRONMENT"] = null, ["CI"] = null };
        if (InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "ci-install-test.ps1"), env, "-Setup", Path.Combine(d.Path, "none.exe"), "-Out", to) is not { } r) return;
        Assert.Equal(3, r.Code);
        Assert.StartsWith("INSTALL TEST: REFUSED (this is not a throwaway GitHub runner", Assert.Single(r.Lines));
        Assert.False(Directory.Exists(to));
    }

    [Fact]
    public void The_install_test_goes_back_to_the_pinned_Electron_release_last_and_starts_it_once_there()
    {
        string script = InstallerFiles.Read("native", "installer", "ci-install-test.ps1");
        Match tag = Regex.Match(CiInstaller(), @"(?m)^\$ElectronTag = 'v([\d.]+)'");
        Assert.True(tag.Success);
        Assert.Contains("$electronWant = '" + tag.Groups[1].Value + "'", script);
        string step = Between(script, "Step 'going back: ", "\n} catch {");
        Assert.InRange(script.IndexOf("Remove-Mantle 'removed after electron'", StringComparison.Ordinal), 1, script.IndexOf(step, StringComparison.Ordinal));
        foreach (string want in new[] { "Run-Program $ElectronSetup '/S'", "$electronExe -PathType Leaf", "-not (Test-Path -LiteralPath $exe)", "-eq $electronWant", "Get-LogonTask 'Mantle Native'", "(Text-From $electronLog $from) -match 'features: (started|none started)'", "'Start Mantle'", "(Answer-Hash) -eq $given" })
            Assert.Contains(want, step);
        // opened once, after the old setup, from where the log ended then; the removal finds it running, so it must be asked to quit
        Assert.Equal("Open-Mantle $electronExe", Assert.Single(Regex.Matches(step, @"Open-Mantle \S+").Select(m => m.Value)));
        int[] order = new[] { "Run-Program $ElectronSetup", "$from = Length-Of $electronLog", "Open-Mantle $electronExe", "Remove-Mantle 'going back, removed'" }.Select(s => step.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.True(order[0] >= 0 && order.SequenceEqual(order.Order()), string.Join(", ", order));
        Assert.DoesNotContain("-notStarted", script);
        Assert.DoesNotMatch(@"Go-Live|\bStep '(?!going back)", step);
    }

    // ---- the start at sign-in, taken over from an Electron copy

    static (int Code, List<string> Lines)? TakeOver(string assume, bool autostart = true, params string[] more)
    {
        using var d = new TestDir("takeover");
        string dir = Path.GetDirectoryName(d.Write(Path.Combine("app", "MantleNative.exe"), "not a real exe"))!;
        if (autostart) d.Write(Path.Combine("app", "tools", "install-autostart.ps1"), InstallerFiles.Read("native", "tools", "install-autostart.ps1"));
        return InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "take-over-autostart.ps1"), null, ["-InstallDir", dir, "-DryRun", "-Assume", assume, .. more]);
    }

    [Fact]
    public void INST014_the_old_start_at_sign_in_goes_and_the_choice_is_kept()
    {
        if (TakeOver("on") is not { } on) return;
        Assert.True(on.Code == 0 && on.Lines[^1] == "the new Mantle starts at sign-in, as the old one did", string.Join("\n", on.Lines));
        Assert.Contains(on.Lines, l => l.StartsWith("would have removed the 'Mantle' logon task"));

        var off = TakeOver("off")!.Value;
        Assert.True(off.Code == 0 && off.Lines[^1].StartsWith("it was turned off"), string.Join("\n", off.Lines));
        Assert.Equal("the old Mantle did not start at sign-in", TakeOver("none")!.Value.Lines[^1]);
    }

    [Fact]
    public void INST014_a_task_that_starts_another_Mantle_is_left_alone_and_nothing_is_added_beside_it()
    {
        if (TakeOver("other") is not { } r) return;
        Assert.True(r.Code == 0 && r.Lines[^1].StartsWith("left the 'Mantle' logon task alone"), string.Join("\n", r.Lines));
        Assert.DoesNotContain(r.Lines, l => l.Contains("the new Mantle starts"));
    }

    [Fact]
    public void INST014_what_could_not_be_done_is_said_with_its_reason_and_what_to_do()
    {
        if (TakeOver("on", more: ["-AssumeRemoveCode", "1"]) is not { } r) return;
        Assert.Equal(1, r.Code);
        Assert.Contains("could not be taken away (a made-up reason). Delete the task named Mantle", r.Lines[^1]);

        r = TakeOver("on", more: ["-AssumeRegisterCode", "1"])!.Value;
        Assert.Equal(1, r.Code);
        Assert.Contains("will not start by itself: that could not be set up (a made-up reason)", r.Lines[^1]);

        r = TakeOver("on", autostart: false)!.Value;
        Assert.Equal(1, r.Code);
        Assert.Contains("install-autostart.ps1 is missing from the new copy", r.Lines[^1]);
    }
}
