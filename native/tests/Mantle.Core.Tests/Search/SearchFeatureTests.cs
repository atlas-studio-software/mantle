using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Run;
using Mantle.Core.Features.Search;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.Search;

/// <summary>[Feature("search")] through a real FeatureHost: its commands and Win+S (LAU-216..220, 228..231). Nothing opens and the clipboard is a list.</summary>
[Collection("SearchOpenLauncher")]
public sealed class SearchFeatureTests
{
    sealed class W
    {
        public Rig R = null!;
        public readonly List<string> Copied = new();
        public readonly List<ProcessStartInfo> Started = new();
        public string? CopyError, StartError;
        public bool BrowserThere = true;
        public async Task<JsonElement> Call(string verb, JsonObject args)
        {
            var r = await R.Bus.CallAsync("search." + verb, args);
            Assert.True(r.Ok, r.Error);
            return r.Result;
        }
    }

    const string Dir = @"C:\Users\tester\browser", Exe = Dir + @"\node_modules\electron\dist\Quartz.exe";
    static string? Reason(JsonElement r) => r.TryGetProperty("reason", out var v) ? v.GetString() : null;
    static bool Ok(JsonElement r) => r.GetProperty("ok").GetBoolean();
    static bool Dry(JsonElement r) => r.TryGetProperty("dryRun", out var v) && v.GetBoolean();
    static JsonObject Q(string q) => new() { ["q"] = q };
    static JsonObject X(string expr) => new() { ["expr"] = expr };

    static void T(bool test, Func<W, Task> body, Action<W>? before = null) => HostLoop.Run(async (_, time) =>
    {
        var w = new W { R = new Rig(time, test) };
        w.R.HookTakesAll();
        before?.Invoke(w);
        w.R.Platform.Start();
        var a = typeof(SearchFeature).GetCustomAttribute<FeatureAttribute>()!;
        w.R.Host.Load(new[]
        {
            FeatureDescriptor.Of(a, () => new SearchFeature
            {
                Home = @"C:\Users\tester",
                Files = d => d with { Recent = null, Exists = _ => true, Open = _ => "a test opens nothing", Reveal = _ => "a test opens nothing" },
                Copy = t => { w.Copied.Add(t); return w.CopyError; },
                Seams = new LaunchSeams
                {
                    Browser = () => new UserBrowser(Dir, Exe, w.BrowserThere),
                    Start = p => { w.Started.Add(p); return (1, w.StartError); },
                },
            }),
        });
        await w.R.Host.Installed;
        await body(w);
    });

    // ---------------------------------------------------------------- the web row

    [Fact]
    public void TheWebRowOpensGoogleWithTheTextEncoded() => T(false, async w =>      // LAU-216
    {
        var r = await w.Call("web", Q("  best & worst = a#b (it's 50% + ünï)! "));
        Assert.True(Ok(r));
        const string url = "https://www.google.com/search?q=best+%26+worst+%3D+a%23b+(it's+50%25+%2B+%C3%BCn%C3%AF)!";
        Assert.Equal(url, r.GetProperty("url").GetString());
        var p = Assert.Single(w.Started);
        Assert.Equal(Exe, p.FileName);
        Assert.Equal([Dir, url], p.ArgumentList);       // exactly two arguments, no switches
        Assert.False(p.UseShellExecute);
    });

    [Fact]
    public void WithoutTheUsersBrowserWindowsDefaultOneOpensAndSaysSo() => T(false, async w =>      // LAU-217
    {
        w.BrowserThere = false;
        var r = await w.Call("web", Q("quokka"));
        Assert.True(Ok(r));
        Assert.Equal("Opened in your default browser.", Reason(r));
        var p = Assert.Single(w.Started);
        Assert.True(p.UseShellExecute);
        Assert.Equal("https://www.google.com/search?q=quokka", p.FileName);
    });

    [Fact]
    public void AWebSearchThatCannotRunSaysWhy() => T(false, async w =>      // LAU-228
    {
        Assert.Equal("There's nothing typed to search the web for.", Reason(await w.Call("web", Q("   "))));
        Assert.Equal("There's nothing typed to search the web for.", Reason(await w.Call("web", new JsonObject { ["q"] = 7 })));
        Assert.Equal("That's too long to search the web for (over 500 characters).", Reason(await w.Call("web", Q(new string('a', 501)))));
        Assert.Empty(w.Started);
        w.StartError = "Access is denied";
        foreach (bool there in new[] { true, false })
        {
            w.BrowserThere = there;
            var r = await w.Call("web", Q("secret words"));
            Assert.False(Ok(r));
            Assert.Equal("Your browser didn't open. Try again.", Reason(r));
        }
        Assert.True(w.R.Logged("web search did not open"));
        Assert.DoesNotContain(w.R.Lines, l => l.Contains("secret", StringComparison.Ordinal));
    });

    [Fact]
    public void ATestRunOnlySaysWhatTheWebRowWouldOpen() => T(true, async w =>      // LAU-228
    {
        var r = await w.Call("web", Q("quokka"));
        Assert.True(Ok(r) && Dry(r));
        Assert.Equal("dry run: would run \"" + Exe + "\" \"" + Dir + "\" \"https://www.google.com/search?q=quokka\"", Reason(r));
        w.BrowserThere = false;
        r = await w.Call("web", Q("quokka"));
        Assert.True(Dry(r));
        Assert.Equal("dry run: would open https://www.google.com/search?q=quokka in the Windows default browser (your browser is not installed at " + Exe + ")", Reason(r));
        Assert.Empty(w.Started);
    });

    // ---------------------------------------------------------------- the calculator row

    [Fact]
    public void CopyWorksTheAnswerOutAgainAndCopiesOnlyThat() => T(false, async w =>      // LAU-218
    {
        var r = await w.Call("copy", X("1000*(3+4)"));
        Assert.True(Ok(r));
        Assert.Equal("7000", r.GetProperty("copied").GetString());
        Assert.Equal(["7000"], w.Copied);       // no thousands separators on the clipboard
        r = await w.Call("copy", X("5/0"));
        Assert.False(Ok(r));
        Assert.Equal(LauncherCalc.Evaluate("5/0")!.Error, Reason(r));
        Assert.Single(w.Copied);
    });

    [Fact]
    public void CopyRefusesWhatIsNotACalculation() => T(false, async w =>      // LAU-229
    {
        Assert.Equal("\"hello\" is not a calculation, so there is no answer to copy", Reason(await w.Call("copy", X("hello"))));
        Assert.Equal("There's no calculation to copy.", Reason(await w.Call("copy", X("  "))));
        Assert.Equal("There's no calculation to copy.", Reason(await w.Call("copy", new JsonObject())));
        Assert.Equal("That calculation is too long to copy.", Reason(await w.Call("copy", X("1+" + new string('1', 200)))));
        Assert.Empty(w.Copied);
        w.CopyError = "HRESULT 0x800401D0";
        var r = await w.Call("copy", X("2+2"));
        Assert.False(Ok(r));
        Assert.Equal("Mantle couldn't copy the answer.", Reason(r));
        Assert.True(w.R.Logged("the answer was not copied"));
    });

    [Fact]
    public void ATestRunCopiesNothing() => T(true, async w =>      // LAU-229
    {
        var r = await w.Call("copy", X("2+2"));
        Assert.True(Ok(r) && Dry(r));
        Assert.Equal("dry run: would copy 4", Reason(r));
        Assert.Equal("4", r.GetProperty("copied").GetString());
        Assert.Empty(w.Copied);
    });

    // ---------------------------------------------------------------- files through the bus, and the index's state

    [Fact]
    public void FilesAndOpenFileAnswerOnTheBus() => T(true, async w =>      // LAU-221, LAU-224
    {
        w.R.Platform.Answer("search.files", """{"ok":true,"items":[{"path":"C:\\Users\\tester\\Desktop\\a plan.txt","name":"a plan.txt","folder":"C:\\Users\\tester\\Desktop"}]}""");
        var r = await w.Call("files", Q("plan"));
        Assert.True(Ok(r));
        var row = r.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(@"~\Desktop", row.GetProperty("subtitle").GetString());
        Assert.Equal("Type the name of a file to search for it.", Reason(await w.Call("files", new JsonObject { ["q"] = 5 })));
        string p = row.GetProperty("path").GetString()!;
        Assert.Equal("dry run: would open " + p, Reason(await w.Call("openFile", new JsonObject { ["path"] = p })));
        Assert.Equal("dry run: would run explorer.exe /select,\"" + p + "\"", Reason(await w.Call("openFile", new JsonObject { ["path"] = p, ["reveal"] = true })));
        Assert.False(Ok(await w.Call("openFile", new JsonObject { ["path"] = @"C:\Users\tester\Desktop\never offered.txt" })));
    });

    [Fact]
    public void StatusPassesThePlainReasonOnAndHidesTheRest() => T(true, async w =>      // LAU-230
    {
        w.R.Platform.Answer("search.status", """{"ok":true,"service":"running","scopeIndexed":false,"reason":"Your folder isn't in the Windows Search index."}""");
        var r = await w.Call("status", new JsonObject { ["fresh"] = true });
        Assert.Equal("running", r.GetProperty("service").GetString());
        Assert.Equal("Your folder isn't in the Windows Search index.", Reason(r));
        var call = w.R.Platform.Calls.Last(c => c.Verb == "search.status");
        Assert.Contains("\"fresh\":true", call.ArgsJson);
        Assert.Equal(TimeSpan.FromSeconds(4), call.Timeout);
        w.R.Platform.Answer("search.status", """{"ok":false,"reason":"OLE DB 0x80040E14"}""");
        Assert.Equal("Mantle couldn't check Windows Search right now.", Reason(await w.Call("status", new JsonObject())));
        await w.R.Platform.StopAsync("gone");
        r = await w.Call("status", new JsonObject());
        Assert.False(Ok(r));
        Assert.Equal("Mantle couldn't check Windows Search right now.", Reason(r));
    });

    [Fact]
    public void EachHelperStartLogsTheIndexStateOnce() => T(true, async w =>      // LAU-231
    {
        await Task.Yield();
        Assert.Single(w.R.Lines, l => l == "search: Windows Search: service running, profile indexed true");
        Assert.DoesNotContain(w.R.Lines, l => l.Contains("tester", StringComparison.Ordinal));
        w.R.Platform.Handle("search.status", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: search.status"));
        await w.R.Platform.StopAsync("gone");
        w.R.Platform.Start();
        await Task.Yield();
        Assert.Single(w.R.Lines, l => l == "search: Windows Search status unavailable");
    }, w => w.R.Platform.Answer("search.status", """{"ok":true,"service":"running","scopeIndexed":true,"reason":"C:\\Users\\tester is indexed"}"""));

    // ---------------------------------------------------------------- Win+S

    [Fact]
    public void WinSOpensTheLauncherInSearchMode() => T(true, w =>      // LAU-219
    {
        var a = typeof(SearchFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal("Search (Win+S)", a.Label);
        Assert.True(a.DefaultOn && a.Rest);
        Assert.Equal(["Win+S"], a.Chords);
        var asked = new List<string>();
        try
        {
            SearchFeature.OpenLauncher = (mode, why) => { asked.Add(mode + "|" + why); return null; };
            w.R.Host.FireChord("Win+S");
        }
        finally { SearchFeature.OpenLauncher = null; }
        Assert.Equal(["search|Win+S"], asked);
        Assert.True(w.R.Hub.Piece("search").Ok);
        return Task.CompletedTask;
    });

    [Fact]
    public void ALauncherThatCannotOpenIsUnhealthyAStoppedIndexIsNot() => T(true, async w =>      // LAU-220
    {
        Assert.True(w.R.Hub.Piece("search").Ok);        // the index said it is stopped
        Assert.Equal("Win+S opens the launcher in search mode", w.R.Hub.Piece("search").Reason);
        try
        {
            SearchFeature.OpenLauncher = (_, _) => "its window did not load";
            w.R.Host.FireChord("Win+S");
            Assert.False(w.R.Hub.Piece("search").Ok);
            Assert.Equal("Win+S cannot open the launcher: its window did not load", w.R.Hub.Piece("search").Reason);
        }
        finally { SearchFeature.OpenLauncher = null; }
        await Task.CompletedTask;
    }, w => w.R.Platform.Answer("search.status", """{"ok":false,"service":"stopped","scopeIndexed":false,"reason":"Windows Search is turned off."}"""));

    [Fact]
    public void WithNoLauncherWinSSaysSo() => T(true, w =>      // LAU-220
    {
        SearchFeature.OpenLauncher = null;
        w.R.Host.FireChord("Win+S");
        Assert.Equal("Win+S cannot open the launcher: there is no launcher to open", w.R.Hub.Piece("search").Reason);
        return Task.CompletedTask;
    });
}
