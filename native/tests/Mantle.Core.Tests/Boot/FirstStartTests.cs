using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mantle.Core.Boot;
using Mantle.Core.Data;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>lane n-install: the first start of an installed copy (Boot/FirstStart). No process, no task, no real folder.</summary>
public class FirstStartTests
{
    static LaunchArgs P(params string[] a) => LaunchArgs.Parse(a);
    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    static readonly DateTimeOffset At = new(2026, 12, 26, 9, 5, 4, 30, TimeSpan.Zero);

    [Fact]
    public void PKG001_an_installed_copy_is_one_with_its_uninstaller_beside_it_and_any_other_copy_still_refuses_a_bare_start()
    {
        using var d = new TestDir("first");
        Assert.False(FirstStart.IsInstalled(d.Path));
        d.Write("Uninstall Mantle.exe", "x");
        Assert.True(FirstStart.IsInstalled(d.Path));
        // a yes on record must not make a developer's build take the shell
        Assert.Equal(FirstStep.Refuse, FirstStart.Plan(P(), false, () => throw new Exception("must not be asked")).Step);
        Assert.Equal(FirstStep.Ask, FirstStart.Plan(P(), true, () => FirstStart.Read(null)).Step);
    }

    [Theory]
    [InlineData("--live")] [InlineData("--test")] [InlineData("--quit")] [InlineData("--open=settings")] [InlineData("--user-data=C:\\x")]
    public void PKG002_a_start_that_says_what_it_is_passes_through_without_reading_the_record(string flag)
        => Assert.Equal(FirstStep.AsFlagged, FirstStart.Plan(P(flag), true, () => throw new Exception("read")).Step);

    [Fact]
    public void PKG003_a_plain_start_is_live_with_a_yes_on_record_and_asks_without_one()
    {
        var yes = FirstStart.Plan(P(), true, () => FirstStart.Read(B("{\"accepted\":true,\"at\":\"2026-01-02T03:04:05.000Z\"}")));
        Assert.Equal(FirstStep.Live, yes.Step);
        Assert.Contains("2026-01-02", yes.Why);
        var live = P(FirstStart.LiveArgs(P("--theme=dark").Raw, @"C:\d\mantle-native.log").ToArray());
        Assert.Equal(RunKind.Live, live.Kind);
        Assert.Equal("dark", live.Theme);
        Assert.Equal(@"C:\d\mantle-native.log", live.LogPath);
        Assert.Equal(new[] { "--log=C:\\own.log", "--live" }, FirstStart.LiveArgs(new[] { "--log=C:\\own.log" }, @"C:\d\x.log"));

        foreach (var no in new[] { "{}", "{\"accepted\":false}", "{\"accepted\":\"true\"}", "{\"accepted\":1}", "[]", "null" })
            Assert.Equal(FirstStep.Ask, FirstStart.Plan(P(), true, () => FirstStart.Read(B(no))).Step);
    }

    [Fact]
    public void PKG003_a_record_that_cannot_be_read_asks_again_and_says_why()
    {
        foreach (var bad in new[] { "", "{", "not json" }) {
            var plan = FirstStart.Plan(P(), true, () => FirstStart.Read(B(bad)));
            Assert.Equal(FirstStep.Ask, plan.Step);
            Assert.Contains("damaged", plan.Note);
        }
        var locked = FirstStart.Plan(P(), true, () => FirstStart.ReadFile("C:\\d", _ => throw new UnauthorizedAccessException()));
        Assert.Equal(FirstStep.Ask, locked.Step);
        Assert.Contains("Windows did not allow it", locked.Note);
        Assert.Contains(locked.Note!, FirstStart.BoxText(locked.Note));
        var none = FirstStart.Plan(P(), true, () => FirstStart.ReadFile("C:\\d", _ => throw new DirectoryNotFoundException()));
        Assert.Equal((FirstStep.Ask, (string?)null), (none.Step, none.Note));
    }

    [Fact]
    public void DATA009_the_record_Electron_wrote_counts_byte_for_byte_with_or_without_a_mark_in_front()
    {
        // lib/packaged.js writeConsent: JSON.stringify(record, null, 2) + '\n'
        string electron = "{\n  \"accepted\": true,\n  \"at\": \"2026-12-26T09:05:04.030Z\",\n  \"version\": \"0.1.1\",\n  \"autostart\": false\n}\n";
        Assert.True(FirstStart.Read(B(electron)).Accepted);
        Assert.True(FirstStart.Read(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(B(electron)).ToArray()).Accepted);
        Assert.Equal(electron, Encoding.UTF8.GetString(FirstStart.Record(At, "0.1.1", false)));
    }

    [Fact]
    public void PKG004_the_answer_is_written_beside_and_renamed_and_nothing_else_is_written()
    {
        using var d = new TestDir("first");
        string root = d.File("data");
        Assert.Equal((null, null), FirstStart.Save(new SafeFile(WriteGate.Scratch(root)), root, At, "0.2.0", true));
        Assert.Equal(new[] { "installed-consent.json" }, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        var back = FirstStart.ReadFile(root);
        Assert.True(back.Accepted);
        Assert.Equal("2026-12-26T09:05:04.030Z", back.At);
    }

    [Fact]
    public void PKG004_an_answer_that_cannot_be_kept_does_not_start_Mantle_and_says_why()
    {
        using var d = new TestDir("first");
        string root = d.File("data");
        var (said, detail) = FirstStart.Save(new SafeFile(WriteGate.Never("another Mantle is running")), root, At, "0.2.0", true);
        Assert.Contains("another Mantle is running", said);
        Assert.Contains("did not start, and nothing was changed", said);
        Assert.NotNull(detail);
        Assert.False(Directory.Exists(root));
        Directory.CreateDirectory(d.File("data/installed-consent.json"));   // a folder where the file goes: the rename is refused
        (said, _) = FirstStart.Save(new SafeFile(WriteGate.Scratch(root)), root, At, "0.2.0", true);
        Assert.StartsWith("Mantle could not keep your answer, because ", said);
        Assert.Empty(Directory.GetFiles(root));

        var h = new Fake { NotKept = said };
        var o = FirstAnswer.Yes(h, true);
        Assert.Equal(new[] { "keep True" }, h.Did);
        Assert.Equal((false, ExitCodes.Failed, "Mantle did not start"), (o.Started, o.ExitCode, o.Title));
    }

    [Fact]
    public void PKG005_the_question_says_what_changes_and_every_way_back()
    {
        string all = FirstStart.BoxText(null);
        foreach (var w in new[] { "Start Mantle over your Windows taskbar?", "auto-hide", "bar, launcher and desktop", "Win key", "Alt+Tab", "notification pop-ups",
                     "Explorer keeps running", "at your own risk", "one Windows 11 PC", "Ctrl+Alt+Shift+Backspace", "Mantle > Restore Windows taskbar",
                     "Ctrl+Shift+Esc", "Windows Explorer", "Uninstalling Mantle puts Windows back", "Nothing has changed yet.",
                     "plain Windows box because", "will not be set to start when you sign in" })
            Assert.Contains(w, all);
        Assert.Equal("Also start Mantle when I sign in", FirstStart.Autostart);
        Assert.Equal(("Start Mantle", "Not now"), (FirstStart.Start, FirstStart.NotNow));
    }

    [Fact]
    public void PKG006_yes_keeps_the_answer_then_starts_and_no_does_nothing()
    {
        var h = new Fake();
        var words = new List<string>();
        Assert.Equal(new FirstOutcome(true, 0, null, null), FirstAnswer.Yes(h, false, words.Add));
        Assert.Equal(new[] { "keep False", "start" }, h.Did);
        Assert.Equal(new[] { FirstStart.Starting }, words);
        Assert.Equal(new FirstOutcome(false, 0, null, null), FirstAnswer.No);

        h = new Fake { NoStart = "Windows could not start its program." };
        var o = FirstAnswer.Yes(h, false);
        Assert.Equal((false, ExitCodes.Failed), (o.Started, o.ExitCode));
        Assert.StartsWith("Windows could not start its program. Your answer is kept", o.Text);
    }

    [Fact]
    public void BOOT009_ticked_registers_the_task_before_the_start_and_a_refusal_is_said_while_Mantle_still_starts()
    {
        var h = new Fake();
        Assert.Null(FirstAnswer.Yes(h, true).Text);
        Assert.Equal(new[] { "keep True", "autostart", "start" }, h.Did);

        h = new Fake { NoAuto = "install-autostart: the Task Scheduler said no" };
        var o = FirstAnswer.Yes(h, true);
        Assert.Equal(new[] { "keep True", "autostart", "start" }, h.Did);
        Assert.True(o.Started);
        Assert.Equal("Mantle will not start by itself", o.Title);
        Assert.Equal("The Task Scheduler said no. Mantle starts now anyway. Next time, start it from the Start menu.", o.Text);
    }

    [Fact]
    public void BOOT009_the_task_is_made_by_the_one_script_and_its_last_line_is_the_reason()
    {
        var a = FirstStart.AutostartArgs(@"C:\p\Mantle", @"C:\p\Mantle\MantleNative.exe", @"C:\d\m.log");
        Assert.Equal(new[] { "-File", @"C:\p\Mantle\tools\install-autostart.ps1", "-Exe", @"C:\p\Mantle\MantleNative.exe", "-Log", @"C:\d\m.log" }, a.Skip(4));
        Assert.Null(FirstStart.AutostartWhy(0, "whatever", null));
        Assert.Equal("the reason", FirstStart.AutostartWhy(1, "first\r\nthe reason\r\n\r\n", null));
        Assert.Contains("60 seconds", FirstStart.AutostartWhy(null, "", null));
        Assert.Equal("no PowerShell", FirstStart.AutostartWhy(null, "", "no PowerShell"));
        Assert.NotNull(FirstStart.AutostartWhy(5, " ", null));
    }

    [Fact]
    public void PKG007_the_question_has_its_own_folder_and_Main_asks_before_it_makes_anything()
    {
        string app = AppDir();
        string main = File.ReadAllText(Path.Combine(app, "Program.cs"));
        int hook = main.IndexOf("FirstStartRun.Before(", StringComparison.Ordinal);
        Assert.True(hook > 0);
        foreach (var later in new[] { "DataPaths.Resolve(", "TwoShells.Gate(", "SingleInstance.TryClaim(", "Application.Start(" })
            Assert.True(main.IndexOf(later, StringComparison.Ordinal) > hook, later + " comes before the question");
        // the question's process starts one of two programs (the task's script, the live Mantle), and only after a yes
        string run = File.ReadAllText(Path.Combine(app, "Surfaces", "FirstStart", "FirstStartRun.cs"));
        foreach (var never in new[] { "SidecarClient", "MantleHost", "StartWatching", "SurfaceHost", "taskkill", "Kill(true" }) Assert.DoesNotContain(never, run);
        Assert.Equal(2, run.Split("Process.Start(").Length - 1);
        Assert.Equal("mantle-first-start", FirstStart.AskFolder);
    }

    static string AppDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            foreach (var c in new[] { Path.Combine(d.FullName, "src", "Mantle.App"), Path.Combine(d.FullName, "native", "src", "Mantle.App") })
                if (File.Exists(Path.Combine(c, "Program.cs"))) return c;
        throw new DirectoryNotFoundException("Mantle.App was not found above the tests");
    }

    sealed class Fake : IFirstStartHost
    {
        public readonly List<string> Did = new();
        public string? NotKept, NoAuto, NoStart;
        public string? Keep(bool autostart) { Did.Add("keep " + autostart); return NotKept; }
        public string? RegisterAutostart() { Did.Add("autostart"); return NoAuto; }
        public string? StartLive() { Did.Add("start"); return NoStart; }
    }
}
