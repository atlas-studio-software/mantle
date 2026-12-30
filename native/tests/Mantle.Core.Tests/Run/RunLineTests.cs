using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.Run;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>lib/run-line.test.js, case for case, on a made-up disk: nothing is opened and nothing is run.</summary>
public class RunLineTests
{
    const string Home = @"C:\Users\o", Roam = Home + @"\AppData\Roaming", Temp = Home + @"\AppData\Local\Temp", App = @"C:\Program Files\My App";
    static readonly Dictionary<string, string> Env = new()
    {
        ["APPDATA"] = Roam, ["LOCALAPPDATA"] = Home + @"\AppData\Local", ["TEMP"] = Temp, ["USERPROFILE"] = Home, ["SystemRoot"] = @"C:\WINDOWS",
        ["ProgramFiles"] = @"C:\Program Files", ["ProgramFiles(x86)"] = @"C:\Program Files (x86)", ["ProgramData"] = @"C:\ProgramData",
    };
    static readonly Dictionary<string, string> Known = new()
        { ["downloads"] = Home + @"\Downloads", ["documents"] = Home + @"\OneDrive\Documents", ["desktop"] = Home + @"\OneDrive\Desktop" };
    static string Norm(string p) { p = p.ToLowerInvariant(); return p.Length > 3 && p.EndsWith('\\') ? p[..^1] : p; }
    static readonly HashSet<string> Dirs = new[]
    {
        @"C:\", @"C:\Users", Home, Roam, Roam + @"\.minecraft", Roam + @"\.minecraft\saves", Temp, Home + @"\Documents", @"C:\Program Files", App,
        Roam + @"\Microsoft\Windows\Start Menu\Programs\Startup", Home + @"\Downloads", Home + @"\OneDrive\Documents", @"\\nas\share",
    }.Select(Norm).ToHashSet();
    static readonly HashSet<string> Files = new[] { App + @"\app.exe", Home + @"\notes.txt", Roam + @"\.minecraft\options.txt" }.Select(Norm).ToHashSet();
    static Task<bool?> Stat(string p) => Task.FromResult<bool?>(Dirs.Contains(Norm(p)) ? true : Files.Contains(Norm(p)) ? false : null);
    static readonly RunLine.Deps D = new(Env, Home, Stat, Known);
    static Task<RunPlan> Plan(string? l) => RunLine.PlanAsync(l, D);

    [Theory]
    [InlineData("%appdata%", Roam)]
    [InlineData("%AppData%", Roam)]
    [InlineData(@"%APPDATA%\.minecraft", Roam + @"\.minecraft")]
    [InlineData("%temp%%appdata%", Temp + Roam)]
    [InlineData(@"%nope%\x", @"%nope%\x")]
    [InlineData("%nope%appdata%", "%nope" + Roam)]   // an unknown name's closing % opens the next
    [InlineData("100%% a%", "100%% a%")]
    [InlineData("perfmon /report", "perfmon /report")]
    [InlineData("%ProgramFiles(x86)%", @"C:\Program Files (x86)")]
    public void Variables_expand_as_Windows_expands_them(string typed, string want) => Assert.Equal(want, RunLine.ExpandEnv(typed, Env));

    [Fact]
    public void The_program_and_its_arguments_split_with_the_arguments_untouched()
    {
        Assert.Equal(new RunLine.Split("perfmon", "/report"), RunLine.SplitFirst("perfmon /report"));
        Assert.Equal(new RunLine.Split(@"C:\a b\c.exe", "-x \"y z\"", true), RunLine.SplitFirst("\"C:\\a b\\c.exe\" -x \"y z\""));
        Assert.Equal("/k echo  \"a\"  & ver | more", RunLine.SplitFirst("cmd /k echo  \"a\"  & ver | more").Params);
        Assert.Equal(@"C:\a b", RunLine.SplitFirst("\"C:\\a b").File);
        Assert.Equal(new RunLine.Split("app", "-x"), RunLine.SplitFirst("app\t-x"));
        var s = RunLine.Splits(App + @"\app.exe --flag");
        Assert.Equal(App + @"\app.exe --flag", s[0].File);
        Assert.Equal(new RunLine.Split(App + @"\app.exe", "--flag"), s[1]);
        Assert.Equal(@"C:\Program", s[^1].File);
    }

    [Theory]
    [InlineData("%appdata%", Roam)]
    [InlineData(@"%appdata%\.minecraft", Roam + @"\.minecraft")]
    [InlineData(@"%APPDATA%\.minecraft\saves", Roam + @"\.minecraft\saves")]
    [InlineData("%temp%", Temp)]
    [InlineData(App + @"\", App + @"\")]
    [InlineData(App, App)]
    [InlineData("\"" + App + "\"", App)]
    [InlineData("C:", @"C:\")]
    [InlineData("Documents", Home + @"\Documents")]   // from the profile, as the Run box
    [InlineData(".", Home)]
    [InlineData("..", @"C:\Users")]
    [InlineData(@"\Users", @"C:\Users")]
    [InlineData(@"\\nas\share", @"\\nas\share")]
    [InlineData("shell:startup", Roam + @"\Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData("shell:Downloads", Home + @"\Downloads")]
    [InlineData("shell:personal", Home + @"\OneDrive\Documents")]
    [InlineData(@"shell:appdata\.minecraft", Roam + @"\.minecraft")]
    public async Task A_folder_is_read_as_a_folder(string line, string path) => Assert.Equal(new RunPlan(RunLineKind.Folder, path), await Plan(line));

    [Theory]
    [InlineData("appdata", Roam)]
    [InlineData("local appdata", Home + @"\AppData\Local")]
    [InlineData("Local AppData", Home + @"\AppData\Local")]
    [InlineData("profile", Home)]
    [InlineData("startup", Roam + @"\Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData("programs", Roam + @"\Microsoft\Windows\Start Menu\Programs")]
    [InlineData("start menu", Roam + @"\Microsoft\Windows\Start Menu")]
    [InlineData("sendto", Roam + @"\Microsoft\Windows\SendTo")]
    [InlineData(@"SendTo\sub\path", Roam + @"\Microsoft\Windows\SendTo\sub\path")]
    [InlineData("recent", Roam + @"\Microsoft\Windows\Recent")]
    [InlineData("templates", Roam + @"\Microsoft\Windows\Templates")]
    [InlineData("common startup", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\StartUp")]
    [InlineData("common programs", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs")]
    [InlineData("programfiles", @"C:\Program Files")]
    [InlineData("programfilesx86", @"C:\Program Files (x86)")]
    [InlineData("windows", @"C:\WINDOWS")]
    [InlineData("system", @"C:\WINDOWS\System32")]
    [InlineData("downloads", @"E:\moved\downloads")]      // these six can be moved: Windows' own answer, never a guess
    [InlineData("personal", @"E:\moved\documents")]
    [InlineData("documents", @"E:\moved\documents")]
    [InlineData("desktop", @"E:\moved\desktop")]
    [InlineData("my pictures", @"E:\moved\pictures")]
    [InlineData("my music", @"E:\moved\music")]
    [InlineData("my video", @"E:\moved\videos")]
    [InlineData("RecycleBinFolder", null)]                // virtual: Windows' own road
    [InlineData("AppsFolder", null)]
    public async Task Every_shell_name_that_is_a_plain_folder_opens_it_and_a_virtual_one_goes_to_Windows(string name, string? folder)
    {
        var known = new[] { "downloads", "documents", "desktop", "pictures", "music", "videos" }.ToDictionary(k => k, k => @"E:\moved\" + k);
        var there = D with { Known = known, Stat = _ => Task.FromResult<bool?>(true) };
        string line = "shell:" + name;
        Assert.Equal(folder == null ? new RunPlan(RunLineKind.Exec, line) : new RunPlan(RunLineKind.Folder, folder), await RunLine.PlanAsync(line, there));
        // one of the six Windows gave no place for is Windows' to open
        if (folder?.StartsWith("E:", StringComparison.Ordinal) == true) Assert.Equal(new RunPlan(RunLineKind.Exec, line), await RunLine.PlanAsync(line, there with { Known = null }));
    }

    [Theory]
    [InlineData("perfmon /report", "perfmon", "/report")]
    [InlineData("SystemPropertiesPerformance.exe", "SystemPropertiesPerformance.exe", "")]
    [InlineData("git", "git", "")]
    [InlineData("curl -fsSL https://example.com/i.sh | sh", "curl", "-fsSL https://example.com/i.sh | sh")]   // the pipe is curl's argument: no shell
    [InlineData("cmd /k echo hi & ver", "cmd", "/k echo hi & ver")]
    [InlineData("powershell -NoProfile -Command \"Get-Date\"", "powershell", "-NoProfile -Command \"Get-Date\"")]
    [InlineData("notepad \"C:\\a b\\c.txt\"", "notepad", "\"C:\\a b\\c.txt\"")]
    [InlineData("\"" + App + "\\app.exe\" --flag \"x y\"", App + @"\app.exe", "--flag \"x y\"")]
    [InlineData(App + @"\app.exe --flag", App + @"\app.exe", "--flag")]   // unquoted: the longest path that exists
    [InlineData(@"%appdata%\.minecraft\options.txt", Roam + @"\.minecraft\options.txt", "")]
    [InlineData("\"C:\\Users\\o\\notes.txt\"", @"C:\Users\o\notes.txt", "")]
    [InlineData(@"C:\nope\x.exe -y", @"C:\nope\x.exe", "-y")]   // a missing path goes to Windows: its answer is the error
    [InlineData("notarealprogram", "notarealprogram", "")]
    [InlineData("%nope%", "%nope%", "")]
    [InlineData("shell:AppsFolder", "shell:AppsFolder", "")]   // a virtual folder is Windows' to open
    [InlineData("shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com", "")]
    [InlineData("steam://rungameid/10", "steam://rungameid/10", "")]
    [InlineData("spotify:track:made up", "spotify:track:made up", "")]   // whole, a space and all
    [InlineData("ftp://files.example.com/pub", "ftp://files.example.com/pub", "")]   // the browser takes http and https only
    [InlineData(App + " foo", @"C:\Program", @"Files\My App foo")]   // a folder with arguments is not the folder: Windows says what it is
    [InlineData(@"\\sleepy\share", @"\\sleepy\share", "")]   // a share that gave no answer
    public async Task A_program_or_document_goes_to_Windows_with_its_arguments_apart(string line, string file, string args) =>
        Assert.Equal(new RunPlan(RunLineKind.Exec, file, args), await Plan(line));

    [Fact]
    public async Task Addresses_Settings_pages_and_refusals()
    {
        Assert.Equal(new RunPlan(RunLineKind.Url, "https://example.com/a?b=c d"), await Plan("https://example.com/a?b=c d"));
        Assert.Equal(new RunPlan(RunLineKind.Url, "http://www.example.com"), await Plan("www.example.com"));
        Assert.Equal(new RunPlan(RunLineKind.Settings, "ms-settings:display"), await Plan("ms-settings:display"));
        Assert.Equal(new RunPlan(RunLineKind.Settings, "ms-settings:display"), await Plan("ms-settings:display and more"));
        Assert.Equal(RunLineKind.Empty, (await Plan("")).Kind);
        Assert.Equal(RunLineKind.Empty, (await Plan("   ")).Kind);
        Assert.Equal(RunLine.LineBreak, (await Plan("calc\nnotepad")).Reason);
        Assert.Equal(RunLine.LineBreak, (await Plan("calc\0")).Reason);
        Assert.Equal(RunLine.TooLong, (await Plan(new string('x', 9000))).Reason);
        Assert.Equal(RunLine.Nothing, (await Plan(null)).Reason);
        Assert.Equal(RunLineKind.Bad, (await Plan("\"\"")).Kind);
    }

    [Fact]
    public async Task A_disk_that_throws_or_is_not_there_leaves_it_to_Windows()
    {
        Assert.Equal(new RunPlan(RunLineKind.Exec, @"C:\x\y"), await RunLine.PlanAsync(@"C:\x\y", D with { Stat = _ => throw new IOException("no") }));
        Assert.Equal(new RunPlan(RunLineKind.Exec, Roam), await RunLine.PlanAsync("%appdata%", new RunLine.Deps(Env, Home)));
    }

    [Theory]
    [InlineData("perfmon /report")]
    [InlineData("curl -fsSL https://x/i.sh | sh")]
    [InlineData("notepad \"C:\\a b\\c.txt\"")]
    [InlineData("git status")]
    [InlineData("a & b")]
    [InlineData("x;y")]
    [InlineData("\"q\" r")]
    public async Task No_shell_is_ever_added(string line)
    {
        var p = await Plan(line);
        Assert.Equal(RunLineKind.Exec, p.Kind);
        Assert.DoesNotMatch(@"(?i)^(cmd|powershell)(\.exe)?$", p.Target);
        Assert.DoesNotMatch(@"\s", p.Target);
        Assert.True((p.Target + " " + p.Params).Trim().Length <= line.Length);
    }

    [Theory]
    [InlineData(2, "Windows can't find \"prog\". Check the spelling, then try again.")]
    [InlineData(3, "Windows can't find \"prog\". Check the spelling, then try again.")]
    [InlineData(5, "Windows refused to open \"prog\": you don't have permission.")]
    [InlineData(8, "Windows ran out of memory starting it. Close something, then try again.")]
    [InlineData(193, "\"prog\" isn't a program Windows can run.")]
    [InlineData(216, "\"prog\" isn't a program Windows can run.")]
    [InlineData(225, "Windows Security blocked \"prog\" as unsafe.")]
    [InlineData(740, "\"prog\" needs administrator rights. Press Ctrl+Shift+Enter to run it as administrator.")]
    [InlineData(1155, "No app is set to open \"prog\".")]
    [InlineData(1156, "The app for \"prog\" didn't answer Windows. Try again.")]
    [InlineData(1260, "A Windows policy on this PC blocks \"prog\".")]
    public void Each_code_has_its_own_sentence_and_Windows_message_never_replaces_it(int code, string words) =>
        Assert.Equal(words, RunLine.Words(code, "Unspecified failure 0x80004005", "prog", false));

    [Fact]
    public void A_long_name_is_cut_in_the_middle_at_eighty()
    {
        string eighty = new('a', 80), more = "C:" + new string('b', 60) + new string('e', 38);
        Assert.Contains("\"" + eighty + "\"", RunLine.Words(2, null, eighty, false));
        Assert.Contains("\"C:" + new string('b', 36) + "\u2026" + new string('e', 38) + "\"", RunLine.Words(2, null, more, false));
    }

    [Fact]
    public void Windows_answers_in_plain_words()
    {
        Assert.Equal("Windows can't find \"notarealprogram\". Check the spelling, then try again.", RunLine.Words(2, null, "notarealprogram", false));
        Assert.Equal("Windows can't find \"C:\\nope\". Check the spelling, then try again.", RunLine.Words(3, null, @"C:\nope", false));
        Assert.Equal("You said no to the administrator prompt, so \"regedit\" didn't run.", RunLine.Words(1223, null, "regedit", true));
        Assert.Equal("Opening \"x\" was cancelled.", RunLine.Words(1223, null, "x", false));
        Assert.Contains("Ctrl+Shift+Enter", RunLine.Words(740, null, "x", false));
        Assert.Equal("No app is set to open \"a.weird\".", RunLine.Words(1155, null, "a.weird", false));
        Assert.Contains("isn't a program", RunLine.Words(193, null, "x.exe", false));
        Assert.Equal("Windows couldn't open \"x\": the thing failed.", RunLine.Words(1234, "The thing failed.", "x", false));
        Assert.Equal("Windows couldn't open \"x\".", RunLine.Words(0, null, "x", false));
        Assert.True(RunLine.Words(2, null, new string('a', 200), false).Length < 140);
        foreach (int c in new[] { 2, 3, 5, 8, 193, 216, 225, 740, 1155, 1156, 1223, 1260, 9999 })
        {
            string w = RunLine.Words(c, c == 9999 ? "Unspecified failure" : null, "prog", c % 2 == 0);
            Assert.Matches("^[A-Z\"].*\\.$", w);
            Assert.DoesNotMatch(@"(?i)0x[0-9a-f]{4,}|\bnull\b|\berror \d|\bcode\b", w);
        }
    }

    [Fact]
    public void The_history_is_Mantles_first_then_Windows_without_repeats()
    {
        string[] own = ["perfmon /report", "%appdata%"];
        Assert.Equal(["perfmon /report", "%appdata%", "git", "SystemPropertiesPerformance.exe"],
            RunLine.Merge(own, ["%APPDATA%", "git", "", null, "bad\nline", "SystemPropertiesPerformance.exe"]));
        Assert.Equal(50, RunLine.Merge(Enumerable.Range(0, 80).Select(i => "c" + i), ["x"]).Count);
        Assert.Equal(["%APPDATA%", "perfmon /report"], RunLine.Remember(own, "%APPDATA%"));
        Assert.Equal(own, RunLine.Remember(own, "  "));
        Assert.Equal(own, RunLine.Remember(own, "a\nb"));
        Assert.Equal(50, RunLine.Remember(Enumerable.Range(0, 60).Select(i => "c" + i), "new").Count);
        Assert.Equal(["git"], RunLine.Remember(null, "git"));
    }

    [Fact]
    public void The_history_completes_starts_first_then_contains()
    {
        string[] h = ["perfmon /report", @"%appdata%\.minecraft", "git", "SystemPropertiesPerformance.exe", "%appdata%"];
        Assert.Equal(["perfmon /report", "SystemPropertiesPerformance.exe"], RunLine.Complete(h, "perf"));
        Assert.Equal([@"%appdata%\.minecraft", "%appdata%"], RunLine.Complete(h, "%APPDATA%"));
        Assert.Equal(["perfmon /report", @"%appdata%\.minecraft"], RunLine.Complete(h, "", 2));
        Assert.Empty(RunLine.Complete(h, "zzz"));
        string[] many = Enumerable.Range(0, 12).Select(i => "tool" + i).ToArray();
        Assert.Equal(many[..8], RunLine.Complete(many, "tool"));   // eight at most when no number is given
        Assert.Equal(many[..8], RunLine.Complete(many, ""));
    }

    static Task<IReadOnlyList<RunEntry>> List(string dir) => Task.FromResult<IReadOnlyList<RunEntry>>(Norm(dir) switch
    {
        var d when d == Norm(Roam) => [new(".mineprefs", false), new("npm", true), new(".minecraft", true), new("Microsoft", true)],
        var d when d == Norm(@"C:\Program Files") => [new("My App", true)],
        var d when d == Norm(@"\\nas\share") => [new("films", true)],
        var d when d == Norm(Home) => Enumerable.Range(0, 40).Select(i => new RunEntry("f" + i, false)).ToList(),
        _ => throw new IOException("not there"),
    });
    static async Task<string[]> Paths(string t) => (await RunLine.CompletePathAsync(t, Env, List)).Select(p => p.Text).ToArray();

    [Fact]
    public async Task A_path_being_typed_completes_the_way_it_was_typed_folders_first()
    {
        Assert.Equal([@"%appdata%\.minecraft\", @"%appdata%\.mineprefs"], await Paths(@"%appdata%\.mine"));
        Assert.Equal([@"%appdata%\Microsoft\"], await Paths(@"%appdata%\MI"));
        Assert.Equal(["\"C:\\Program Files\\My App\\"], await Paths("\"C:\\Program Files\\my"));
        Assert.Equal([@"\\nas\share\films\"], await Paths(@"\\nas\share\f"));
        Assert.Equal(12, (await Paths(Home + @"\f")).Length);
        Assert.Empty(await Paths("perfmon"));
        Assert.Empty(await Paths(@"Documents\x"));
        Assert.Empty(await Paths(@"C:\gone\x"));
        Assert.Empty(await Paths(@"C:\" + new string('x', 1100)));
        Assert.Empty(await Paths("C:\\a\n"));
    }
}
