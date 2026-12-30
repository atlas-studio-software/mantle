// FilesMenuTests.cs - other programs' menu commands (FILES-202, FILES-203) with a helper that is played: slow, silent,
// crashed, talkative, hostile. No real helper is started and Windows' menu is never asked for.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files.Menu;
using Mantle.Core.Features.Files.Model;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.Files.FilesRig;

namespace Mantle.Core.Tests.Files;

/// <summary>Every helper that was started, and what was said to it. It says only what the test makes it say.</summary>
public sealed class FakeMenus
{
    public sealed class Child : IMenuChild
    {
        public required Action<string> Say; public required Action<string> End;
        public readonly List<string> Asked = new();
        public bool Bye, Killed;
        public void Send(string line) => Asked.Add(line);
        public void Goodbye() => Bye = true;
        public void Kill() => Killed = true;
    }
    public readonly List<Child> All = new();
    public Child Last => All[^1];
    /// Its answer to the question for a menu; null = it says nothing.
    public string? Menu = OneRow;
    public Exception? NoStart;
    /// Holds the start itself.
    public TaskCompletionSource? Gate;
    public const string OneRow = """{"say":"menu","commands":[{"cmd":7,"label":"Pack it","verb":"pack","sub":[]}]}""";

    public async Task<IMenuChild> Start(Action<string> line, Action<string> end)
    {
        if (Gate != null) await Gate.Task;
        if (NoStart != null) throw NoStart;
        var c = new Child { Say = line, End = end };
        All.Add(c);
        if (Menu != null) line(Menu);
        return c;
    }
}

[Collection("files feature")]
public sealed class FilesMenuTests
{
    const string One = """{"paths":["C:\\Work\\a.txt"]}""";
    static Task<CommandResult> Ask(FilesRig k, string w, string paths = One) => k.From(w, "verbs", O(paths));
    static async Task<string> Token(FilesRig k, string w) { var r = await Ask(k, w); Assert.True(r.Ok, r.Error); return r.Result.GetProperty("token").GetString()!; }
    static Task<CommandResult> Run(FilesRig k, string w, string token, int cmd = 7) => k.From(w, "verb", new JsonObject { ["token"] = token, ["cmd"] = cmd });
    static JsonElement Q(string line) => JsonDocument.Parse(line).RootElement.Clone();
    static string Labels(JsonElement a) => string.Join(",", a.EnumerateArray().Select(e => e.GetProperty("label").GetString() + (e.GetProperty("sub").GetArrayLength() > 0 ? "(" + Labels(e.GetProperty("sub")) + ")" : "")));

    [Fact]
    public void Opening_more_starts_one_helper_and_lists_what_mantle_does_not_have_itself() => Play(async k =>
    {
        string w = await k.Window();
        Assert.Empty(k.Menus.All);                              // nothing runs before anyone asked
        k.Menus.Menu = """
            {"say":"menu","commands":[{"cmd":1,"label":"Open","verb":"Open","sub":[]},{"cmd":2,"label":"Cut","verb":"cut","sub":[]},{"cmd":3,"label":"Copy","verb":"copy","sub":[]},
            {"cmd":4,"label":"Paste","verb":"PASTE","sub":[]},{"cmd":5,"label":"Delete","verb":"delete","sub":[]},{"cmd":6,"label":"Rename","verb":"rename","sub":[]},
            {"cmd":8,"label":"Properties","verb":"properties","sub":[]},{"cmd":9,"label":"Create shortcut","verb":"link","sub":[]},{"cmd":10,"label":"Copy as path","verb":"copyaspath","sub":[]},
            {"cmd":11,"label":"Pin to Quick access","verb":"pintohome","sub":[]},{"cmd":7,"label":"Pack it","verb":"pack","sub":[]},
            {"cmd":0,"label":"Tools","verb":"","sub":[{"cmd":20,"label":"Delete","verb":"delete","sub":[]},{"cmd":21,"label":"Turn left","verb":"","sub":[]}]},
            {"cmd":0,"label":"Only ours","verb":"","sub":[{"cmd":22,"label":"Rename","verb":"rename","sub":[]}]}]}
            """.ReplaceLineEndings("");
        var r = await Ask(k, w, """{"paths":["C:\\Work\\a.txt","C:\\Work\\b.txt"]}""");
        Assert.True(r.Ok, r.Error);
        Assert.Equal("Pack it,Tools(Turn left)", Labels(r.Result.GetProperty("verbs")));
        var q = Q(Assert.Single(k.Menus.Last.Asked));
        Assert.Equal("menu", q.GetProperty("ask").GetString()); Assert.Equal(2, q.GetProperty("paths").GetArrayLength());
        Assert.Equal(0, k.Sent("files.verbs"));                 // never Mantle's own sidecar
        // a hidden one cannot be run by its number either
        string t = r.Result.GetProperty("token").GetString()!;
        foreach (int hidden in new[] { 5, 20, 22, 0, 999, -1 }) Assert.Equal(FilesMenu.Stale, (await Run(k, w, t, hidden)).Error);
        Assert.Single(k.Menus.Last.Asked);
    });

    [Fact]
    public void A_menu_with_only_mantles_own_rows_is_empty_and_its_helper_goes() => Play(async k =>
    {
        string w = await k.Window();
        k.Menus.Menu = """{"say":"menu","commands":[{"cmd":1,"label":"Open","verb":"open","sub":[]}]}""";
        var r = await Ask(k, w);
        Assert.True(r.Ok, r.Error); Assert.Equal(0, r.Result.GetProperty("verbs").GetArrayLength());
        Assert.True(k.Menus.Last.Bye);
    });

    [Fact]
    public void A_command_runs_and_its_helper_is_let_go() => Play(async k =>
    {
        string w = await k.Window();
        string t = await Token(k, w);
        var run = Run(k, w, t);
        await Until(() => k.Menus.Last.Asked.Count == 2, "never asked to run");
        var q = Q(k.Menus.Last.Asked[1]);
        Assert.Equal(("run", 7), (q.GetProperty("ask").GetString(), q.GetProperty("pick").GetInt32()));
        Assert.False(run.IsCompleted);
        k.Menus.Last.Say(FilesMenu.SayDone());
        Assert.True((await run).Ok); Assert.True(k.Menus.Last.Bye); Assert.False(k.Menus.Last.Killed);
        k.Menus.Last.End("ended");
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);      // one menu, one choice
        // refused by the other app
        t = await Token(k, w); run = Run(k, w, t);
        k.Menus.Last.Say(FilesMenu.SayNo("failed"));
        Assert.Equal(FilesMenu.RunRefused, (await run).Error); Assert.True(k.Menus.Last.Bye);
    });

    [Fact]
    public void A_wrong_an_expired_or_a_closed_menu_says_right_click_again() => Play(async k =>
    {
        string w = await k.Window();
        foreach (string bad in new[] { """{"cmd":7}""", """{"token":"","cmd":7}""", """{"token":"m9","cmd":7}""", """{"token":"m1"}""", """{"token":"m1","cmd":"7"}""", """{"token":"m1","cmd":7.5}""", """{"token":5,"cmd":7}""" })
            Assert.Equal(FilesMenu.Stale, (await k.From(w, "verb", O(bad))).Error);
        string t = await Token(k, w);
        k.Time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(k.Menus.Last.Bye);
        k.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(k.Menus.Last.Bye); Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);
        k.Time.Advance(TimeSpan.FromSeconds(4));
        Assert.True(k.Menus.Last.Killed);                       // it did not go by itself

        t = await Token(k, w);
        Assert.True((await k.From(w, "verbsclosed", new JsonObject { ["token"] = t })).Ok);
        Assert.True(k.Menus.Last.Bye); Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);

        // the next menu ends the one before it
        t = await Token(k, w); var first = k.Menus.Last;
        string t2 = await Token(k, w);
        Assert.NotEqual(t, t2); Assert.True(first.Killed); Assert.False(k.Menus.Last.Killed);
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);
    });

    [Fact]
    public void A_silent_helper_is_ended_and_the_menu_says_so() => Play(async k =>
    {
        string w = await k.Window();
        k.Menus.Menu = null;
        var ask = Ask(k, w);
        await Until(() => k.Menus.All.Count == 1, "not started");
        k.Time.Advance(TimeSpan.FromSeconds(9)); Assert.False(ask.IsCompleted);
        k.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(FilesMenu.Late, (await ask).Error); Assert.True(k.Menus.Last.Killed);
        k.Menus.Last.Say(FakeMenus.OneRow); k.Menus.Last.End("ended");      // too late, and nobody minds

        // the start itself hangs: the same words, and it is ended when it does come
        k.Menus.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ask = Ask(k, w);
        k.Time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(FilesMenu.Late, (await ask).Error); Assert.Single(k.Menus.All);
        k.Menus.Gate.SetResult();
        await Until(() => k.Menus.All.Count == 2 && k.Menus.Last.Killed, "the late one stayed");
    });

    [Fact]
    public void A_crash_reaches_the_window_as_a_plain_sentence() => Play(async k =>
    {
        string w = await k.Window();
        k.Menus.Menu = null;
        var ask = Ask(k, w);
        await Until(() => k.Menus.All.Count == 1, "not started");
        k.Menus.Last.End("ended");
        Assert.Equal(FilesMenu.Crashed, (await ask).Error);

        k.Menus.Menu = FakeMenus.OneRow;
        string t = await Token(k, w);
        var run = Run(k, w, t);
        k.Menus.Last.End("ended");
        Assert.Equal(FilesMenu.RunCrashed, (await run).Error);

        t = await Token(k, w); k.Menus.Last.End("ended");       // between the list and the click
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);

        k.Menus.NoStart = new InvalidOperationException("CreateProcess failed: made up (error 5)");
        Assert.Equal(FilesMenu.NoStart, (await Ask(k, w)).Error);
        k.Menus.NoStart = null;
        Assert.True((await Ask(k, w)).Ok);                      // the next one starts fresh
    });

    [Fact]
    public void A_command_that_does_not_answer_is_ended_but_not_while_its_box_is_open() => Play(async k =>
    {
        string w = await k.Window();
        var run = Run(k, w, await Token(k, w));
        k.Time.Advance(TimeSpan.FromSeconds(16));
        Assert.Equal(FilesMenu.RunLate, (await run).Error); Assert.True(k.Menus.Last.Killed);

        run = Run(k, w, await Token(k, w)); var c = k.Menus.Last;
        c.Say(FilesMenu.SayBox(true));
        k.Time.Advance(TimeSpan.FromHours(2));                  // the person is reading it
        Assert.False(run.IsCompleted); Assert.False(c.Killed);
        // another menu opens beside it and does not end it
        string t = await Token(k, w);
        Assert.NotSame(c, k.Menus.Last); Assert.False(c.Killed);
        c.Say(FilesMenu.SayBox(false)); c.Say(FilesMenu.SayDone());
        Assert.True((await run).Ok); Assert.True(c.Bye); Assert.False(c.Killed);
        k.Time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(c.Killed);                                  // done, nothing open, and still there

        // the box went away but the command never ended
        run = Run(k, w, await Token(k, w)); c = k.Menus.Last;
        c.Say(FilesMenu.SayBox(true)); k.Time.Advance(TimeSpan.FromMinutes(5)); c.Say(FilesMenu.SayBox(false));
        k.Time.Advance(TimeSpan.FromSeconds(16));
        Assert.Equal(FilesMenu.RunLate, (await run).Error); Assert.True(c.Killed);

        // a box that opens after the command answered keeps its helper too
        run = Run(k, w, await Token(k, w)); c = k.Menus.Last;
        c.Say(FilesMenu.SayDone()); Assert.True((await run).Ok);
        c.Say(FilesMenu.SayBox(true)); k.Time.Advance(TimeSpan.FromHours(1)); Assert.False(c.Killed);
        c.Say(FilesMenu.SayBox(false)); k.Time.Advance(TimeSpan.FromSeconds(61)); Assert.True(c.Killed);
    });

    [Fact]
    public void Four_open_boxes_are_the_most() => Play(async k =>
    {
        string w = await k.Window();
        var runs = new List<Task<CommandResult>>();
        for (int i = 0; i < FilesMenu.MaxBusy; i++) { runs.Add(Run(k, w, await Token(k, w))); k.Menus.Last.Say(FilesMenu.SayBox(true)); }
        Assert.Equal(FilesMenu.Busy, (await Run(k, w, await Token(k, w))).Error);
        k.Menus.All[0].Say(FilesMenu.SayDone()); k.Menus.All[0].End("ended");
        Assert.True((await runs[0]).Ok);
        var again = Run(k, w, await Token(k, w)); k.Menus.Last.Say(FilesMenu.SayDone());
        Assert.True((await again).Ok);
    });

    [Fact]
    public void Stopping_ends_every_helper_at_once_even_with_a_box_open() => Play(async k =>
    {
        string w = await k.Window();
        var run = Run(k, w, await Token(k, w)); k.Menus.Last.Say(FilesMenu.SayBox(true));
        await Token(k, w);
        await k.R.Host.StopAllAsync("test");
        Assert.All(k.Menus.All, c => Assert.True(c.Killed));
        Assert.False((await run).Ok);
        Assert.Equal(2, k.Menus.All.Count);
    });

    [Fact]
    public void An_answer_that_cannot_be_used_ends_the_helper()
    {
        string deep = """{"cmd":7,"label":"x","verb":"","sub":[]}""";
        for (int i = 0; i < 6; i++) deep = """{"cmd":0,"label":"x","verb":"","sub":[""" + deep + "]}";
        string many = string.Join(",", Enumerable.Repeat("""{"cmd":7,"label":"x","verb":"","sub":[]}""", FilesMenu.MaxCommands + 1));
        string[] bad = { "", "hello", "[]", "null", "{", """{"say":"menu"}""", """{"say":"menu","commands":{}}""", """{"say":"menu","commands":[1]}""", """{"say":5}""", """{"say":"dance"}""",
            """{"say":"menu","commands":[{"cmd":"7","label":"x","verb":"","sub":[]}]}""", """{"say":"menu","commands":[{"cmd":7,"label":null,"verb":"","sub":[]}]}""",
            """{"say":"menu","commands":[{"cmd":32768,"label":"x","verb":"","sub":[]}]}""", """{"say":"menu","commands":[{"cmd":0,"label":"x","verb":"","sub":[]}]}""", """{"say":"menu","commands":[{"cmd":1e99,"label":"x","verb":"","sub":[]}]}""",
            """{"say":"menu","commands":[""" + deep + "]}", """{"say":"menu","commands":[""" + many + "]}", """{"say":"menu","commands":[{"cmd":7,"label":"\ud800","verb":"","sub":[]}]}""",
            """{"say":"box","open":"yes"}""", new string('[', 100000), """{"say":"done","x":" """ + new string('a', FilesMenu.MaxAnswer) + "\"}" };
        foreach (string b in bad) Assert.True(FilesMenu.Read(b) == null, b[..Math.Min(80, b.Length)]);
        Play(async k =>
        {
            string w = await k.Window();
            // a wrong line, and right lines at the wrong moment
            foreach (string b in new[] { "hello", bad[11], """{"say":"done"}""", """{"say":"box","open":true}""" })
            {
                k.Menus.Menu = b;
                Assert.Equal(FilesMenu.Unreadable, (await Ask(k, w)).Error);
                await Until(() => k.Menus.Last.Killed, "not ended: " + b);
            }
            k.Menus.Menu = null;
            var ask = Ask(k, w); await Until(() => k.Menus.All.Count == 5, "not started");
            k.Menus.Last.End("too much");
            Assert.Equal(FilesMenu.Unreadable, (await ask).Error);
            k.Menus.Menu = FakeMenus.OneRow;
            var run = Run(k, w, await Token(k, w)); k.Menus.Last.Say(FakeMenus.OneRow);     // a second menu instead of an answer
            Assert.Equal(FilesMenu.RunCrashed, (await run).Error); Assert.True(k.Menus.Last.Killed);
        });
    }

    [Fact]
    public void Other_apps_words_are_plain_short_text()
    {
        Assert.Equal("Open", FilesMenu.Unmark("&Open\tCtrl+O")); Assert.Equal("A & B", FilesMenu.Unmark("A && &B"));
        Assert.Equal("a b", FilesMenu.Label("  a\r\n\u0000 \tb\u001b ")); Assert.Equal("gpj.exe", FilesMenu.Label("\u202Egpj\u2066.exe\u200B"));
        Assert.Equal(FilesMenu.MaxLabel, FilesMenu.Label(new string('x', 5000)).Length); Assert.EndsWith("x…", FilesMenu.Label(new string('x', 5000)));
        Assert.Equal(new string('x', 100), FilesMenu.Label(new string('x', 100)));
        var r = FilesMenu.Read("""{"say":"menu","commands":[{"cmd":7,"label":"\u202e\n","verb":"v","sub":[]},{"cmd":8,"label":"<b>Hi</b>","verb":"v","sub":[]}]}""");
        Assert.Equal("<b>Hi</b>", Assert.Single(FilesMenu.Shown(r!.Commands!)).Label);      // words with nothing in them are not a row
        var there = FilesMenu.Read(FilesMenu.SayMenu(new MenuCommand[] { new(0, "Tools", "", new MenuCommand[] { new(3, "Turn \"left\"", "turn", Array.Empty<MenuCommand>()) }) }))!.Commands!;
        Assert.Equal((3, "Turn \"left\"", "turn"), (there[0].Sub[0].Cmd, there[0].Sub[0].Label, there[0].Sub[0].Verb));
    }

    [Fact]
    public void As_administrator_items_apart_and_too_many_start_nothing() => Play(async k =>
    {
        string w = await k.Window();
        k.Admin = true;
        Assert.Equal(FilesMenu.AsAdmin, (await Ask(k, w)).Error);
        k.Admin = false;
        Assert.Equal(FilesMenu.OneFolder, (await Ask(k, w, """{"paths":["C:\\Work\\a.txt","C:\\Work\\in\\a.txt"]}""")).Error);
        var l = new JsonArray(); for (int i = 0; i < 1000; i++) l.Add((JsonNode?)JsonValue.Create(@"C:\Work\" + i + new string('x', 5000)));
        Assert.Equal(FilesMenu.TooLong, (await k.From(w, "verbs", new JsonObject { ["paths"] = l })).Error);
        Assert.Empty(k.Menus.All);
        foreach (var (say, words) in new[] { ("missing", FilesMenu.Missing), ("folder", FilesMenu.OneFolder), ("menu", FilesMenu.NoMenu), ("<made up>", FilesMenu.NoMenu) })
        { k.Menus.Menu = FilesMenu.SayNo(say); Assert.Equal(words, (await Ask(k, w)).Error); }
        k.Menus.Menu = FakeMenus.OneRow;
        string t = await Token(k, w); k.Admin = true;
        Assert.Equal(FilesMenu.AsAdmin, (await Run(k, w, t)).Error);
    });

    [Fact]
    public void A_test_run_lists_but_never_runs() => Play(async k =>
    {
        string w = await k.Window();
        var r = await Run(k, w, await Token(k, w));
        Assert.True(r.Ok); Assert.True(r.Result.GetProperty("dryRun").GetBoolean()); Assert.Contains("would run", r.Result.GetProperty("reason").GetString());
        Assert.Single(k.Menus.Last.Asked); Assert.True(k.Menus.Last.Bye);
        // and it refuses what a real run refuses, so a test copy can show the words a person gets: made up, never listed, too old
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, "m99")).Error);
        string t = await Token(k, w);
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, t, 8)).Error);
        k.Time.Advance(FilesMenu.Life + TimeSpan.FromSeconds(1));
        Assert.Equal(FilesMenu.Stale, (await Run(k, w, t)).Error);
        Assert.Contains("right-click the item again", FilesModel.PlainReason(FilesMenu.Stale));
    }, test: true);

    [Fact]
    public void The_log_names_no_item_and_no_other_app() => Play(async k =>
    {
        string w = await k.Window();
        var run = Run(k, w, await Token(k, w)); k.Menus.Last.Say(FilesMenu.SayDone()); await run;
        k.Menus.NoStart = new IOException(@"C:\Work\a.txt Pack it"); await Ask(k, w);
        var said = k.R.Lines.Where(l => l.Contains("menu helper")).ToArray();
        Assert.True(said.Length >= 3, string.Join("\n", k.R.Lines.TakeLast(10)));
        Assert.All(said, l => { Assert.DoesNotContain("Pack", l); Assert.DoesNotContain("a.txt", l); Assert.DoesNotContain("Work", l); });
    });
}

/// <summary>The process side, with Windows' own small text tools in the helper's place: they load nobody's code.</summary>
public sealed class FilesMenuChildTests
{
    static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);
    sealed class Heard { public readonly List<string> Lines = new(); public readonly TaskCompletionSource<string> End = new(TaskCreationOptions.RunContinuationsAsynchronously); public void Say(string s) { lock (Lines) Lines.Add(s); } public void Ends(string s) => End.TrySetResult(s); }

    [Fact]
    public async Task What_is_sent_arrives_and_goodbye_ends_it()
    {
        var h = new Heard();
        var c = FilesMenuChild.Start(Sys("findstr.exe"), new[] { "^" }, h.Say, h.Ends);     // repeats every line it reads
        c.Send("""{"say":"one"}"""); c.Send("""{"say":"two"}"""); c.Goodbye(); c.Goodbye();
        Assert.Equal("ended", await h.End.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(new[] { """{"say":"one"}""", """{"say":"two"}""" }, h.Lines);
        c.Kill(); c.Send("late");                               // after its end: nothing happens
    }

    [Fact]
    public async Task One_that_stays_is_ended_and_one_that_never_stops_talking_too()
    {
        var h = new Heard();
        var c = FilesMenuChild.Start(Sys("findstr.exe"), new[] { "^" }, h.Say, h.Ends);
        using var p = System.Diagnostics.Process.GetProcessById(c.Pid);
        Assert.False(p.WaitForExit(300));
        c.Kill();
        Assert.Equal("ended", await h.End.Task.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.True(p.WaitForExit(5000));

        // a line without an end
        string dir = Directory.CreateTempSubdirectory("mantle-menu-").FullName;
        try
        {
            string file = Path.Combine(dir, "long.txt");
            File.WriteAllText(file, new string('x', FilesMenu.MaxAnswer + 5000));
            h = new Heard();
            c = FilesMenuChild.Start(Sys("cmd.exe"), new[] { "/d", "/c", "type", file }, h.Say, h.Ends);
            Assert.Equal("too much", await h.End.Task.WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Empty(h.Lines);
            c.Kill();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_program_that_is_not_there_throws_and_leaves_nothing() =>
        Assert.Throws<Mantle.Core.Platform.SaidException>(() => FilesMenuChild.Start(Sys("mantle-not-there.exe"), new[] { "x" }, _ => { }, _ => { }));
}

/// <summary>The helper asks Windows for the windows of its own process, and here that is the test run's: no other test may
/// have one open meanwhile.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FilesMenuAlone { public const string Name = "files menu alone"; }

/// <summary>Windows' own menu, read by the helper's side in this process, for a made-up kind of file in a made-up folder.
/// It loads the shell's menu code, so it runs on the cloud machine only.</summary>
[Collection(FilesMenuAlone.Name)]
public sealed class FilesMenuHostTests
{
    const string Ext = ".mantlemadeup", Prog = "Mantle.MadeUp.Test";

    [CiFact]
    public async Task A_made_up_command_is_listed_and_runs_and_mantles_own_are_refused()
    {
        string dir = Directory.CreateTempSubdirectory("mantle-menu-").FullName, file = Path.Combine(dir, "a b" + Ext), proof = Path.Combine(dir, "proof.txt");
        File.WriteAllText(file, "x"); File.WriteAllText(Path.Combine(dir, "c" + Ext), "x");
        using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true)!;
        try
        {
            using (var e = root.CreateSubKey(Ext)) e.SetValue("", Prog);
            using (var v = root.CreateSubKey(Prog + @"\shell\madeupverb")) { v.SetValue("", "Pack && && made up"); using var c = v.CreateSubKey("command"); c.SetValue("", $"cmd.exe /d /c echo done> \"{proof}\""); }
            Notify(0x08000000, 0, 0, 0);

            using var toHost = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
            using var fromHost = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
            using var hostIn = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, toHost.ClientSafePipeHandle);
            using var hostOut = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, fromHost.ClientSafePipeHandle);
            bool stuck = false;
            var probe = new FilesMenuHost.MenuProbe();
            var life = Task.Run(() => FilesMenuHost.Serve(hostIn, hostOut, () => stuck = true, probe));
            using var say = new StreamWriter(toHost) { AutoFlush = true, NewLine = "\n" };
            using var hear = new StreamReader(fromHost);
            async Task<MenuAnswer> Next()
            {
                while (true)
                {
                    string? l = null;
                    try { l = await hear.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
                    catch (TimeoutException) { Assert.Fail($"no answer in 30 s: stuck {stuck}, {probe.Say()}"); }
                    var a = FilesMenu.Read(l ?? ""); Assert.True(a != null, $"{l ?? "(ended)"}: stuck {stuck}, {probe.Say()}");
                    if (a!.Kind != "box") return a;
                }
            }
            say.WriteLine(FilesMenu.AskMenu(new[] { Path.Combine(dir, "gone" + Ext) }));
            Assert.Equal(("no", "missing"), ((await Next()) is var g) ? (g.Kind, g.Why) : default);
            say.WriteLine(FilesMenu.AskMenu(new[] { file }));
            var menu = await Next();
            Assert.Equal("menu", menu.Kind);
            var all = Flat(menu.Commands!).ToArray();
            string seen = string.Join(" | ", all.Select(c => $"{c.Cmd} {c.Label} [{c.Verb}]"));
            var own = all.FirstOrDefault(c => c.Verb == "delete");
            Assert.True(own != null, seen);
            var mine = all.SingleOrDefault(c => c.Verb == "madeupverb");
            Assert.True(mine != null, seen); Assert.Equal("Pack & & made up", mine!.Label);
            Assert.DoesNotContain(Flat(FilesMenu.Shown(menu.Commands!)), c => FilesMenu.IsOwn(c.Verb));
            say.WriteLine(FilesMenu.AskRun(own!.Cmd, 0));
            Assert.Equal("stale", (await Next()).Why); Assert.True(File.Exists(file));
            say.WriteLine(FilesMenu.AskRun(mine.Cmd, 0));
            Assert.Equal("done", (await Next()).Kind);
            for (int i = 0; i < 200 && !File.Exists(proof); i++) await Task.Delay(50);
            Assert.True(File.Exists(proof), "the made-up command did not run");
            say.Dispose();   // ends the questions: the writer closes its pipe (closing the pipe under it makes the writer's own end throw)
            try { await life.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (TimeoutException) { Assert.Fail($"the helper did not end within 20 s of the last question: stuck {stuck}, {probe.Say()}"); }
            Assert.False(stuck, probe.Say());
        }
        finally
        {
            root.DeleteSubKeyTree(Ext, false); root.DeleteSubKeyTree(Prog, false);
            // a folder that stays behind must not hide why the test failed
            for (int i = 0; i < 20 && Directory.Exists(dir); i++)
                try { Directory.Delete(dir, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }

    /// What may keep a helper, and when it ends whatever holds it. Mantle's own limit for one with nothing open is the same.
    [Fact]
    public void Nothing_a_command_leaves_keeps_the_helper_for_good()
    {
        long hold = FilesMenuHost.HoldMs, day = FilesMenuHost.BoxMs;
        Assert.Equal((long)FilesMenu.AfterLimit.TotalMilliseconds, hold);
        Assert.True(FilesMenuHost.Stays(window: true, held: false, quietMs: 0));             // an open box keeps it
        Assert.True(FilesMenuHost.Stays(window: true, held: true, quietMs: hold * 10));
        Assert.True(FilesMenuHost.Stays(window: false, held: true, quietMs: hold - 1));      // work in the background, for a while
        Assert.False(FilesMenuHost.Stays(window: false, held: true, quietMs: hold));
        Assert.False(FilesMenuHost.Stays(window: false, held: false, quietMs: 0));

        bool Ends(bool eof = true, bool ran = true, long age = 0, long idle = 0, long unseen = 0) => FilesMenuHost.MustEnd(eof, ran, age, idle, unseen);
        Assert.False(Ends(age: day * 3));                                                    // a box in use, or work that goes on: idle stays 0
        Assert.False(Ends(unseen: day));
        Assert.True(Ends(unseen: day + 1));
        Assert.True(Ends(eof: false, unseen: day + 1));
        Assert.False(Ends(idle: FilesMenuHost.StuckMs));
        Assert.True(Ends(idle: FilesMenuHost.StuckMs + 1));                                  // over, and its thread does not come back
        Assert.False(Ends(eof: false, idle: day));                                           // Mantle may still ask
        Assert.False(Ends(eof: false, ran: false, age: FilesMenuHost.NoRunMs));
        Assert.True(Ends(eof: false, ran: false, age: FilesMenuHost.NoRunMs + 1));           // no command was picked
    }

    static IEnumerable<MenuCommand> Flat(IEnumerable<MenuCommand> l) => l.SelectMany(c => c.Sub.Count > 0 ? Flat(c.Sub) : new[] { c });
    [System.Runtime.InteropServices.DllImport("shell32.dll", EntryPoint = "SHChangeNotify")] static extern void Notify(int what, uint flags, nint a, nint b);

    /// Questions that are no questions end it before anything is loaded; nothing here asks Windows for a menu.
    [Fact]
    public async Task Questions_it_does_not_know_end_it()
    {
        foreach (string q in new[] { "", "hello\n", "{}\n", "{\"ask\":\"dance\"}\n", "{\"ask\":\"run\",\"pick\":\"x\",\"near\":0}\n" })
        {
            var said = new MemoryStream(); bool stuck = false;
            await Task.Run(() => FilesMenuHost.Serve(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(q)), said, () => stuck = true)).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(0, said.Length); Assert.False(stuck);
        }
        var no = new MemoryStream();
        await Task.Run(() => FilesMenuHost.Serve(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
            FilesMenu.AskRun(3, 0) + "\n" + FilesMenu.AskMenu(new[] { "a.txt" }) + "\n" + FilesMenu.AskMenu(new[] { @"Q:\a\b.txt", @"Q:\c\b.txt" }) + "\n" + FilesMenu.AskMenu(Array.Empty<string>()) + "\n")), no, () => { })).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(new[] { "stale", "missing", "folder", "menu" }, System.Text.Encoding.UTF8.GetString(no.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => FilesMenu.Read(l)!.Why));
    }
}
