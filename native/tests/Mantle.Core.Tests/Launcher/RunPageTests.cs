using System.Linq;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.Run;
using Mantle.Core.Features.Search;
using Xunit;

namespace Mantle.Core.Tests.Launcher;

/// The launcher's Run mode (ui/launcher/launcher.page.test.js, "Run"; LAU-101..107).
public class RunPageTests
{
    static RunPage With(params string[] history) { var p = new RunPage(); p.Open(""); p.History(history, ""); return p; }
    static string Show(LauncherGroups.Result r) => string.Join(" / ", r.Groups.Select(g => g.Label + ": " + string.Join(", ", g.Rows.Select(x => x.Item.Name))));

    [Fact]
    public void TheLastLineStartsInTheBoxAndDoesNotFilterTheHistory()
    {
        var p = new RunPage();
        Assert.Equal(("", null), p.Open(""));
        Assert.Empty(p.Rows("").Flat);
        Assert.Equal("notepad", p.History(["notepad", "cmd /k ver", "calc"], ""));
        Assert.True(p.Prefilled);
        Assert.Equal("Run: notepad / Recent: cmd /k ver, calc", Show(p.Rows("notepad")));
        Assert.Equal(("notepad", null), p.Open(""));                     // the next open has it at once
        Assert.Equal(("cal", null), p.Open("cal"));                      // over an open launcher, what is typed stays
        Assert.False(p.Prefilled);
        Assert.Equal("ca", With().History(["notepad"], "ca"));           // typed before the history came
        Assert.Equal("", With("notepad").History(["notepad"], ""));      // cleared by hand: it is not put back
        Assert.False(p.Typed("n"));
        Assert.Equal("Run: n / Recent: notepad", Show(p.Rows("n")));
    }

    [Fact]
    public void RecentLinesStartWithTheTextFirstThenHoldIt()
    {
        var p = With("my notes", "Notepad", "calc", "NOTE.txt");
        p.Typed("not");
        Assert.Equal("Run: not / Recent: Notepad, NOTE.txt, my notes", Show(p.Rows(" not ")));
        p.Typed("notepad");
        Assert.Equal("Run: notepad", Show(p.Rows("notepad")));           // the same line in other case is not listed twice
        p.Typed("");
        Assert.Equal(8, With("a", "b", "c", "d", "e", "f", "g", "h", "i").Rows("").Flat.Count);
        Assert.Equal("Recent: my notes, Notepad, calc, NOTE.txt", Show(p.Rows("")));
    }

    [Fact]
    public void AFoldersEntriesShowWhileTheyFitWhatIsTyped()
    {
        var p = With(@"C:\Work\");
        Assert.True(p.Typed(@"C:\W"));
        p.Paths([new RunPath(@"C:\Work\", true), new RunPath(@"C:\Windows\", true), new RunPath(@"C:\way.txt", false), new RunPath(@"C:\zoo", false)]);
        var r = p.Rows(@"C:\W");
        Assert.Equal(@"Run: C:\W / Recent: C:\Work\ / In this folder: C:\Windows\, C:\way.txt", Show(r));
        Assert.Equal(["", "", "Folder", "File"], r.Flat.Select(x => x.Item.Subtitle));
        Assert.Equal(["run:line", @"run:h:c:\work\", @"run:p:c:\windows\", @"run:p:c:\way.txt"], r.Flat.Select(x => x.Item.Id));
        Assert.False(p.Typed("way"));                                     // no backslash, no folder
        Assert.Equal("Run: way", Show(p.Rows("way")));
    }

    [Fact]
    public void TheFooterSaysWhatTheKeysDo()
    {
        var p = With("calc");
        p.Typed("c\\"); p.Paths([new RunPath("c\\d", true)]);
        string Keys(int i, string typed) => string.Join(" | ", RunPage.Hint(p.Rows(typed).Flat.ElementAtOrDefault(i)?.Item).Select(k => k.Key + " " + k.Word));
        Assert.Equal("Enter Run | Ctrl+Shift+Enter As administrator | Esc Close", Keys(0, "c"));
        Assert.Equal("Enter Run | Ctrl+Shift+Enter As administrator | Tab Complete | Esc Close", Keys(1, "c"));
        Assert.Equal("Enter Open | Ctrl+Shift+Enter As administrator | Tab Complete | Esc Close", Keys(1, "c\\"));
        Assert.Equal("Esc Close", Keys(9, ""));
    }

    [Fact]
    public void ALineThatRanGoesToTheFrontOnce()
    {
        var p = With("notepad", "calc");
        p.Ran("CALC");
        Assert.Equal(("CALC", null), p.Open(""));
        Assert.Equal("Run: CALC / Recent: notepad", Show(p.Rows("CALC")));
    }

    [Fact]
    public void AFailureAfterTheCloseComesBackOnceWithItsLine()
    {
        var p = With("calc");
        p.Keep("regedit", "You said no to Windows' administrator prompt.");
        Assert.Equal(("regedit", "You said no to Windows' administrator prompt."), p.Open(""));
        Assert.False(p.Prefilled);
        Assert.Equal(("calc", null), p.Open(""));
    }

    [Fact]
    public void WhatWentWrongIsSaid()
    {
        var p = With();
        p.NoHistory("the store is gone");
        Assert.Equal("Your Run history could not be read, so only what you type can run. (the store is gone)", p.Problem);
        p.History([], "");
        Assert.Null(p.Problem);
        Assert.Equal("It didn't run, and no reason came back.", RunPage.Failed(" ", false));
        Assert.Equal("The run request failed: gone", RunPage.Failed("gone", true));
        Assert.Equal("Windows said no.", RunPage.Failed("Windows said no.", false));
    }
}
