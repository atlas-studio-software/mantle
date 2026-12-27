using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Tests.Search;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>What Enter does with each kind of row (LAU-187, 188, 190..200). Every process start and every Mantle window is a fake: nothing opens.</summary>
public sealed class LauncherActionsTests
{
    const string Dir = @"C:\Users\tester\browser", Dist = Dir + @"\node_modules\electron\dist";

    sealed class W
    {
        public readonly List<ProcessStartInfo> Started = new();
        public readonly List<string> Settings = new(), Windows = new();
        public string? StartError, SettingsWhy, Wt = @"C:\wt\wt.exe";
        public WindowReply Window = new(WindowState.Opened);
        public UserBrowser Browser = new(Dir, Dist + @"\Quartz.exe", true);
        public readonly HashSet<string> Missing = new();
        public LaunchSeams Seams => new()
        {
            Exists = p => !Missing.Contains(p),
            OnPath = exe => exe == "wt.exe" ? Wt : null,
            Browser = () => Browser,
            Start = p => { Started.Add(p); return (StartError == null ? 42 : null, StartError); },
            OpenSettings = (to, via) => { Settings.Add((to == null ? "front" : to.Section + "/" + to.Page) + "|" + via); return SettingsWhy; },
            OpenWindow = (target, via) => { Windows.Add(target + "|" + via); return Window; },
        };
        public LaunchResult Go(LauncherItem i, bool dry = false) => LauncherLaunch.Launch(i, dry, Seams);
        public ProcessStartInfo Only => Assert.Single(Started);
    }

    static LauncherItem Item(string kind, string name, string path) => new() { Id = Js.StableId(kind, path), Kind = kind, Name = name, Path = path };
    static LauncherItem Mantle(string app, string? windows) => new() { Id = "app:" + app, Kind = "app", Name = app, Path = "mantle:" + app, MantleApp = app, WindowsPath = windows };

    [Fact]
    public void AShortcutOpensThroughTheShell()      // LAU-187
    {
        var w = new W();
        var r = w.Go(Item("app", "Paint", @"C:\menu\Paint.lnk"));
        Assert.Equal(new LaunchResult(true, "", false, 42), r);
        Assert.True(w.Only.UseShellExecute);
        Assert.Equal(@"C:\menu\Paint.lnk", w.Only.FileName);
        w.Missing.Add(@"C:\menu\Gone.lnk");
        Assert.Equal(new LaunchResult(false, @"the shortcut is gone from disk: C:\menu\Gone.lnk"), w.Go(Item("app", "Gone", @"C:\menu\Gone.lnk")));
        w.StartError = "Access is denied";
        Assert.Equal(new LaunchResult(false, "Windows refused to open it: Access is denied"), w.Go(Item("app", "Paint", @"C:\menu\Paint.lnk")));
    }

    [Fact]
    public void AStoreAppOpensThroughExplorerAndABadIdNever()      // LAU-188
    {
        var w = new W();
        const string id = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";
        var calc = Item("app", "Calculator", @"shell:AppsFolder\" + id) with { Aumid = id };
        Assert.True(w.Go(calc).Ok);
        Assert.EndsWith(@"\explorer.exe", w.Only.FileName);
        Assert.Equal([@"shell:AppsFolder\" + id], w.Only.ArgumentList);
        foreach (bool dry in new[] { true, false })
            Assert.Equal(new LaunchResult(false, "that Store app has an id Mantle does not trust, so it was not opened"), w.Go(calc with { Aumid = id + "\" & calc" }, dry));
        Assert.Single(w.Started);
    }

    [Fact]
    public void ACommandOpensATerminalTabOrAPlainWindow()      // LAU-190
    {
        var w = new W();
        Assert.Equal("", w.Go(Item("command", "go-home", "go-home")).Reason);
        Assert.Equal(@"C:\wt\wt.exe", w.Only.FileName);
        Assert.Equal(["-w", "0", "nt", "powershell", "-NoExit", "-Command", "go-home"], w.Only.ArgumentList);
        w.Started.Clear(); w.Wt = null;
        var r = w.Go(Item("command", "go-home", "go-home"));
        Assert.True(r.Ok);
        Assert.Equal("opened in a plain PowerShell window: wt.exe not found", r.Reason);
        Assert.Equal("cmd", w.Only.FileName);
        Assert.True(w.Only.CreateNoWindow);
        Assert.Equal(["/c", "start", "", "powershell", "-NoExit", "-Command", "go-home"], w.Only.ArgumentList);
        w.StartError = "not found";
        Assert.Equal("could not start it: not found", w.Go(Item("command", "go-home", "go-home")).Reason);
    }

    [Fact]
    public void AnAddressOpensInTheUsersOwnBrowser()      // LAU-191
    {
        // found again for every launch: Quartz.exe, else the bare electron.exe beside it, else neither
        string? Env(string k) => k == "USERPROFILE" ? @"C:\Users\tester" : null;
        Assert.Equal(new UserBrowser(Dir, Dist + @"\Quartz.exe", true), UserBrowser.Resolve(Env, _ => true));
        Assert.Equal(new UserBrowser(Dir, Dist + @"\electron.exe", true), UserBrowser.Resolve(Env, p => p.EndsWith("electron.exe", StringComparison.Ordinal)));
        Assert.Equal(new UserBrowser(Dir, Dist + @"\Quartz.exe", false), UserBrowser.Resolve(Env, _ => false));
        Assert.Equal(@"D:\b\node_modules\electron\dist\Quartz.exe", UserBrowser.Resolve(k => k == UserBrowser.DirEnv ? @"D:\b" : null, _ => true).Exe);

        var w = new W();
        Assert.True(w.Go(Item("url", "example.com", "https://example.com/")).Ok);
        Assert.Equal(Dist + @"\Quartz.exe", w.Only.FileName);
        Assert.Equal([Dir, "https://example.com/"], w.Only.ArgumentList);
        Assert.False(w.Only.Environment.ContainsKey("ELECTRON_RUN_AS_NODE"));
        foreach (var bad in new[] { "file:///C:/x", "javascript:alert(1)", "nonsense" })
            Assert.Equal("Mantle only opens http and https addresses", w.Go(Item("url", "x", bad)).Reason);
        w.Browser = w.Browser with { Found = false };
        Assert.Equal(new LaunchResult(false, "your browser is not installed at " + Dist + @"\Quartz.exe"), w.Go(Item("url", "example.com", "https://example.com/")));
        Assert.EndsWith(" (but the browser is missing)", w.Go(Item("url", "example.com", "https://example.com/"), dry: true).Reason);
        Assert.Single(w.Started);
    }

    [Fact]
    public void ACoveredPageOpensMantleSettingsAtItsPlace()      // LAU-192
    {
        var w = new W();
        Assert.Equal(new LaunchResult(true), w.Go(Item("setting", "Camera", "ms-settings:privacy-webcam")));
        Assert.Equal(new LaunchResult(true), w.Go(Item("setting", "Mantle Settings", "mantle:settings")));
        Assert.Equal(["privacy/camera|the launcher", "front|the launcher"], w.Settings);
        Assert.Empty(w.Started);
        // a page Mantle has no copy of is Windows' own
        Assert.True(w.Go(Item("setting", "Phone Link", "ms-settings:mobile-devices")).Ok);
        Assert.Equal("ms-settings:mobile-devices", w.Only.FileName);
        Assert.True(w.Only.UseShellExecute);
        // every page Mantle claims says its section, and names Windows' page only as the way back
        foreach (var page in SettingsTable.Pages.Where(p => SettingsTable.CoverOf(p[1]) != null))
        {
            var c = SettingsTable.CoverOf(page[1])!;
            Assert.StartsWith("dry run: would open Mantle Settings at " + c.Section, w.Go(Item("setting", page[0], page[1]), dry: true).Reason);
        }
    }

    [Fact]
    public async Task DuringAGameAPressedRowAsksTheFeatureHostAndItsAnswerIsTheRows()
    {
        var w = new W();
        using var fx = new LauncherGoldenTests.Fixture();
        var svc = new LauncherService(fx.Inputs, test: false, new ListLog()) { Seams = w.Seams };
        var items = (await svc.IndexAsync()).Items;
        string game = items.First(i => i.Path == "mantle:taskmgr:game").Id, tm = items.First(i => i.Path == "mantle:taskmgr").Id, st = items.First(i => i.Path == "mantle:settings").Id;
        var asked = new List<string>();
        CommandResult answer = CommandResult.Success();
        bool rest = true;
        svc.OpenForPress = (f, a, caller) =>
        {
            if (!rest) return null;
            asked.Add(f + "|" + a["via"] + "|" + caller + (a["view"] is { } v ? "|" + v : ""));
            return new ValueTask<CommandResult>(answer);
        };
        Assert.Equal(new LaunchResult(true), await svc.LaunchAsync(tm, null, "launcher"));
        Assert.Equal(new LaunchResult(true), await svc.LaunchAsync(st, null, "launcher"));
        Assert.Equal(new LaunchResult(true), await svc.LaunchAsync(game, null, "launcher"));   // the same window, on the game page
        Assert.Equal(["taskmgr|the launcher|launcher", "settings|the launcher|launcher", "taskmgr|the launcher|launcher|game"], asked);
        Assert.Empty(w.Windows); Assert.Empty(w.Settings); Assert.Empty(w.Started);
        // it could not wake: Windows' own, with the reason
        answer = CommandResult.Fail("the window broke");
        var r = await svc.LaunchAsync(tm, null, "launcher");
        Assert.Contains("the window broke", r.Reason);
        Assert.Single(w.Started);
        Assert.Equal(new LaunchResult(false, "the window broke"), await svc.LaunchAsync(game, null, "launcher"));   // Windows has nothing like it
        Assert.Single(w.Started);
        Assert.Equal("opened Windows Settings: the window broke", (await svc.LaunchAsync(st, null, "launcher")).Reason);
        // a dry run asks nobody, and with no rest the row opens the usual way
        asked.Clear();
        Assert.True((await svc.LaunchAsync(tm, true, "launcher")).DryRun);
        Assert.Empty(asked);
        rest = false;
        Assert.True((await svc.LaunchAsync(tm, null, "launcher")).Ok);
        Assert.True((await svc.LaunchAsync(game, null, "launcher")).Ok);
        Assert.Equal(["taskmgr|the launcher", "taskmgr:game|the launcher"], w.Windows);
    }

    [Fact]
    public async Task TheWallpapersRowAsksForTheWindowAndSaysWhyItDidNotOpen()
    {
        var w = new W();
        using var fx = new LauncherGoldenTests.Fixture();
        var bus = new CommandBus();
        var svc = new LauncherService(fx.Inputs, test: false, new ListLog()) { Seams = w.Seams, Bus = bus };
        string id = (await svc.IndexAsync()).Items.First(i => i.Path == "mantle:wallpapers").Id;
        var asked = new List<string>();
        CommandResult answer = CommandResult.Success();
        using var on = bus.Register(new CommandRegistration("wallpaper.open", "test", c => { asked.Add(c.Args.GetProperty("via").GetString() + "|" + c.Caller); return new(answer); }));
        Assert.Equal(new LaunchResult(true), await svc.LaunchAsync(id));
        Assert.Equal(["the launcher|launcher"], asked);
        answer = CommandResult.Fail("Mantle rests while a game runs");
        Assert.Equal(new LaunchResult(false, "Mantle rests while a game runs"), await svc.LaunchAsync(id));
        Assert.True((await svc.LaunchAsync(id, true)).DryRun);
        Assert.Equal(2, asked.Count);
        Assert.Empty(w.Windows); Assert.Empty(w.Started);
    }

    [Fact]
    public void ARowForACoveredWindowsPageAsksForItsPlace()
    {
        var p = LauncherLaunch.PressedOf(Item("setting", "Camera", "ms-settings:privacy-webcam"))!.Value;
        Assert.Equal(("settings", "privacy", "camera"), (p.Feature, (string?)p.Args["section"], (string?)p.Args["page"]));
        Assert.Null(LauncherLaunch.PressedOf(Item("setting", "Phone Link", "ms-settings:mobile-devices")));
        Assert.Null(LauncherLaunch.PressedOf(Item("app", "Paint", @"C:\menu\Paint.lnk")));
        Assert.Null(LauncherLaunch.PressedOf(Mantle("files", null)));
    }

    [Fact]
    public void WhenMantleSettingsIsOffWindowsPageOpensAndSaysWhy()      // LAU-193
    {
        var w = new W { SettingsWhy = "Mantle Settings is not running" };
        var r = w.Go(Item("setting", "Display", "ms-settings:display"));
        Assert.True(r.Ok);
        Assert.Equal("opened Windows Settings: Mantle Settings is not running", r.Reason);
        Assert.Equal("ms-settings:display", w.Only.FileName);
        Assert.Equal("opened Windows Settings: Mantle Settings is not running", w.Go(Mantle("settings", @"C:\menu\Settings.lnk")).Reason);
        Assert.Equal("ms-settings:", w.Started[1].FileName);
    }

    [Fact]
    public void AMantleWindowOpensOrSaysItIsNotThere()      // LAU-194
    {
        var w = new W();
        Assert.Equal(new LaunchResult(true), w.Go(Item("setting", "Wallpapers", "mantle:wallpapers")));
        Assert.Equal(["wallpapers|the launcher"], w.Windows);
        w.Window = new(WindowState.NotBuilt);
        Assert.Equal(new LaunchResult(false, "Mantle's wallpapers window is not in the native build yet"), w.Go(Item("setting", "Wallpapers", "mantle:wallpapers")));
        Assert.Equal(new LaunchResult(true, "dry run: would open Mantle's wallpapers window", true), w.Go(Item("setting", "Wallpapers", "mantle:wallpapers"), dry: true));
        Assert.Equal(2, w.Windows.Count);
        Assert.Empty(w.Started);
    }

    [Fact]
    public void TheTaskManagerRowAlwaysOpensOne()      // LAU-195
    {
        var w = new W();
        const string lnk = @"C:\menu\Task Manager.lnk", said = "opened Windows Task Manager: Mantle's task manager is off or resting while a game runs";
        Assert.Equal("", w.Go(Mantle("taskmgr", lnk)).Reason);
        Assert.Empty(w.Started);
        w.Window = new(WindowState.Off);
        Assert.Equal(said, w.Go(Mantle("taskmgr", lnk)).Reason);
        Assert.Equal(lnk, w.Started[0].FileName);
        w.Missing.Add(lnk);
        Assert.Equal(said, w.Go(Mantle("taskmgr", lnk)).Reason);
        Assert.EndsWith(@"\System32\Taskmgr.exe", w.Started[1].FileName);
        // "Get ready to game" has nothing like it in Windows
        Assert.Equal(new LaunchResult(false, "Mantle's task manager is off or resting while a game runs"), w.Go(Item("setting", "Get ready to game", "mantle:taskmgr:game")));
        w.Window = new(WindowState.Failed);
        Assert.Equal(new LaunchResult(false, "Mantle's task manager did not open, and gave no reason"), w.Go(Item("setting", "Get ready to game", "mantle:taskmgr:game")));
        w.Window = new(WindowState.Off);
        w.StartError = "Access is denied";
        var r = w.Go(Mantle("taskmgr", lnk));
        Assert.False(r.Ok);
        Assert.StartsWith("Mantle's task manager is off or resting while a game runs, and Windows Task Manager did not open either: Windows refused to open ", r.Reason);
    }

    [Fact]
    public void FilesFallsBackToExplorerAtTheSameFolder()      // LAU-196
    {
        var w = new W { Window = new(WindowState.Off) };
        const string said = "opened File Explorer: Mantle Files is off or resting while a game runs";
        Assert.Equal(said, w.Go(Mantle("files", @"C:\menu\File Explorer.lnk")).Reason);
        Assert.Equal(@"C:\menu\File Explorer.lnk", w.Started[0].FileName);
        Assert.Equal(said, w.Go(Item("setting", "Downloads", @"mantle:files:C:\Users\tester\Downloads")).Reason);
        Assert.Equal(@"C:\Users\tester\Downloads", w.Started[1].FileName);
        // Files was there and refused: its own reason, and nothing else opens unasked
        w.Window = new(WindowState.Failed, "that folder is gone");
        Assert.Equal(new LaunchResult(false, "that folder is gone"), w.Go(Mantle("files", null)));
        w.Window = new(WindowState.Failed);
        Assert.Equal(new LaunchResult(false, "Mantle Files did not open, and gave no reason"), w.Go(Mantle("files", null)));
        Assert.Equal(2, w.Started.Count);
    }

    [Fact]
    public void ThePlayerFallsBackToWindowsMediaPlayer()      // LAU-197
    {
        var w = new W { Window = new(WindowState.Off) };
        const string win = @"shell:AppsFolder\Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic";
        Assert.Equal("opened Media Player: Mantle Player is switched off (Settings > Mantle)", w.Go(Mantle("player", win)).Reason);
        Assert.Equal(win, w.Only.FileName);
        Assert.Equal(new LaunchResult(false, "that Store app has an id Mantle does not trust, so it was not opened"), w.Go(Mantle("player", @"shell:AppsFolder\x y")));
        w.Window = new(WindowState.Failed, "no file to play");
        Assert.Equal(new LaunchResult(false, "no file to play"), w.Go(Mantle("player", win)));
        Assert.Single(w.Started);
    }

    [Fact]
    public void ClipsHasNothingToFallBackTo()      // LAU-198
    {
        var w = new W();
        Assert.Equal(new LaunchResult(true), w.Go(Item("setting", "Clips", "mantle:clips")));
        w.Window = new(WindowState.Off);
        Assert.Equal(new LaunchResult(false, "Mantle Clips is off (Settings > Mantle)"), w.Go(Item("setting", "Clips", "mantle:clips")));
        Assert.Empty(w.Started);
    }

    [Fact]
    public void RowsThatMustNotOpenAreRefusedInWords()      // LAU-199
    {
        var w = new W();
        foreach (bool dry in new[] { true, false })
        {
            Assert.Equal(new LaunchResult(false, "Restart runs through launcher.power (which asks first), not apps.launch"), w.Go(Item("power", "Restart", "restart"), dry));
            Assert.Equal(new LaunchResult(false, "the launcher does not know how to open a \"widget\""), w.Go(Item("widget", "x", "x"), dry));
            Assert.Equal(new LaunchResult(false, "that row has no item attached (a bug in the launcher)"), w.Go(Item("", "x", "x"), dry));
            Assert.Equal(new LaunchResult(false, "that row has no item attached (a bug in the launcher)"), LauncherLaunch.Launch(null, dry, w.Seams));
        }
        Assert.Empty(w.Started);
    }

    [Fact]
    public async Task ADryRunNamesTheExactCommandAndStartsNothing()      // LAU-200
    {
        var w = new W();
        Assert.Equal("dry run: would run wt.exe -w 0 nt powershell -NoExit -Command \"go-home\"", w.Go(Item("command", "go-home", "go-home"), true).Reason);
        w.Wt = null;
        Assert.Equal("dry run: would run cmd /c start \"\" powershell -NoExit -Command \"go-home\" — opened in a plain PowerShell window: wt.exe not found", w.Go(Item("command", "go-home", "go-home"), true).Reason);
        Assert.Equal("dry run: would run \"" + Dist + "\\Quartz.exe\" \"" + Dir + "\" \"https://example.com/\"", w.Go(Item("url", "x", "https://example.com/"), true).Reason);
        Assert.Equal(@"dry run: would run ShellExecute(""C:\menu\Paint.lnk"")", w.Go(Item("app", "Paint", @"C:\menu\Paint.lnk"), true).Reason);
        // a --test service is dry for every row it holds, power included, and logs kinds only
        using var fx = new LauncherGoldenTests.Fixture();
        var log = new ListLog();
        var svc = new LauncherService(fx.Inputs, test: true, log) { Seams = w.Seams };
        var snap = await svc.IndexAsync();
        foreach (var i in snap.Items.Where(i => i.Kind != "power"))
        {
            var r = svc.Launch(i.Id);
            Assert.True(!r.Ok || r.DryRun, i.Kind + ": " + r.Reason);
        }
        foreach (var i in snap.Items.Where(i => i.Kind == "power"))
        {
            var r = await svc.PowerAsync(null, i.Id, confirmed: true);
            Assert.True(!r.Ok || r.DryRun, r.Reason);
        }
        Assert.Empty(w.Started); Assert.Empty(w.Windows); Assert.Empty(w.Settings);
        Assert.Contains("launcher: launch app: ok (dry run)", log.Lines);
        Assert.DoesNotContain("Calculator", log.All);
    }
}
