using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Mantle.Core.Tests.Boot;

/// <summary>
/// lane r12-app-wiring: the Mantle.App side of lane r12-boot, pinned from the sources (Mantle.App is not referenced by the
/// unit tests, and the live start cannot run here). (1) Program.cs takes the live-shell lock in the --live branch, after the
/// two-shells refusal and before the live lines, and lets it go in Main's finally before the single-instance claim.
/// (2) The way back without Mantle: every script restore-windows.ps1 calls is copied next to MantleNative.exe
/// (Mantle.App.csproj MantleRestoreScript) and checked by publish.ps1, the same list in all three places.
/// </summary>
public class AppWiringTests
{
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string RepoDir => Path.GetFullPath(Path.Combine(NativeDir(), ".."));
    static string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts));

    // ------------------------------------------------------------------ the live-shell lock

    [Fact]
    public void Program_takes_the_live_lock_after_the_two_shells_refusal_and_before_the_live_lines()
    {
        string src = Read(NativeDir(), "src", "Mantle.App", "Program.cs");
        int liveBranch = src.IndexOf("if (args.Kind == RunKind.Live) {", StringComparison.Ordinal);
        int twoShells = src.IndexOf("TwoShells.Verdict(", StringComparison.Ordinal);
        int take = src.IndexOf("Mantle.Core.Safety.LiveLock.TryTake(", StringComparison.Ordinal);
        int held = src.IndexOf("Host.LiveLock = live;", StringComparison.Ordinal);
        int lines = src.IndexOf("StartLines.LiveLines(", StringComparison.Ordinal);
        Assert.True(liveBranch > 0 && twoShells > liveBranch, "the --live branch and its two-shells refusal");
        Assert.True(take > twoShells, "LiveLock.TryTake comes after the two-shells refusal");
        Assert.True(held > take && lines > held, "the holder is kept in Host.LiveLock before the live lines are printed");
        Assert.Equal(1, Regex.Matches(src, @"LiveLock\.TryTake\(").Count);   // one take, in the live branch only

        // LAU-274: how to get Windows back is said before the app starts, so before anything touches the shell
        int start = src.IndexOf("Microsoft.UI.Xaml.Application.Start(", StringComparison.Ordinal);
        Assert.True(start > lines, "the recovery lines are printed before the app starts");

        // a refusal exits Failed and lets the claim and the log go, like the two-shells refusal
        string refusal = src.Substring(take, held - take);
        Assert.Contains("if (live == null)", refusal);
        Assert.Contains("claim.Dispose();", refusal);
        Assert.Contains("return ExitCodes.Failed;", refusal);

        // Host holds it; Main's finally (the same thread) disposes it before the claim
        Assert.Contains("public static IDisposable? LiveLock;", src);
        int fin = src.LastIndexOf("} finally {", StringComparison.Ordinal);
        Assert.True(fin > held, "Main's finally");
        string tail = src.Substring(fin);
        int release = tail.IndexOf("Host.LiveLock?.Dispose();", StringComparison.Ordinal);
        int claim = tail.IndexOf("claim.Dispose();", StringComparison.Ordinal);
        Assert.True(release > 0 && claim > release, "Host.LiveLock?.Dispose() runs in the finally before claim.Dispose()");
    }

    /// DATA-043: one identity in Electron and native, set for the process before the first window can exist.
    [Fact]
    public void Program_takes_Electrons_app_identity_before_any_window()
    {
        const string id = "com.owensilva.mantle";
        Assert.Equal(id, Mantle.Core.Features.WindowList.RunningWindows.MantleAumid);
        Assert.Contains($"app.setAppUserModelId('{id}')", Read(RepoDir, "main.js"));
        string src = Read(NativeDir(), "src", "Mantle.App", "Program.cs");
        int set = src.IndexOf("= SetCurrentProcessExplicitAppUserModelID(Mantle.Core.Features.WindowList.RunningWindows.MantleAumid);", StringComparison.Ordinal);
        int start = src.IndexOf("Microsoft.UI.Xaml.Application.Start(", StringComparison.Ordinal);
        Assert.True(set > 0 && start > set, "the identity is set, and before the app starts");
    }

    // ------------------------------------------------------------------ the restore scripts next to the exe

    /// What restore-windows.ps1 runs from its own folder: <c>Join-Path $PSScriptRoot 'x.ps1'</c>.
    static string[] CalledByRestore()
    {
        string src = Read(RepoDir, "tools", "restore-windows.ps1");
        return Regex.Matches(src, @"Join-Path \$PSScriptRoot '([A-Za-z0-9._-]+)'").Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    static string[] CopiedByCsproj()
    {
        var doc = XDocument.Load(Path.Combine(NativeDir(), "src", "Mantle.App", "Mantle.App.csproj"));
        var items = doc.Descendants("MantleRestoreScript").ToArray();
        Assert.Single(items);
        string inc = items[0].Attribute("Include")!.Value;
        // the copy itself: a None item over the list, linked into tools\, copied on build AND publish
        var none = doc.Descendants("None").Single(n => (string?)n.Attribute("Include") == "@(MantleRestoreScript)");
        Assert.Equal(@"tools\%(Filename)%(Extension)", (string?)none.Attribute("Link"));
        Assert.Equal("PreserveNewest", (string?)none.Attribute("CopyToOutputDirectory"));
        Assert.Equal("PreserveNewest", (string?)none.Attribute("CopyToPublishDirectory"));
        return inc.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => {
            Assert.StartsWith(@"..\..\..\tools\", p);   // the repo's one copy, never a second one
            Assert.True(File.Exists(Path.Combine(NativeDir(), "src", "Mantle.App", p.Replace('\\', Path.DirectorySeparatorChar))), p + " exists");
            return Path.GetFileName(p.Replace('\\', '/'));
        }).ToArray();
    }

    static readonly string[] NativeRescue = { "restore-windows-native.ps1", "restore-windows-native.cmd" };

    static string[] CheckedByPublish()
    {
        string src = Read(NativeDir(), "tools", "publish.ps1");
        var m = Regex.Match(src, @"\$restoreSet = @\(([^)]*)\)");
        Assert.True(m.Success, "publish.ps1 has $restoreSet");
        return Regex.Matches(m.Groups[1].Value, @"'([^']+)'").Select(x => x.Groups[1].Value).ToArray();
    }

    [Fact]
    public void Every_script_restore_windows_calls_is_copied_next_to_the_exe_and_checked_by_publish()
    {
        var called = CalledByRestore();
        Assert.Contains("ramreclaim-undo.ps1", called);    // what the read on 2026-11-25 found; more may come
        Assert.Contains("restore-banners.ps1", called);
        Assert.Contains("restore-osd.ps1", called);
        var copied = CopiedByCsproj();
        var checkedSet = CheckedByPublish();
        var need = called.Concat(new[] { "restore-windows.ps1", "restore-windows.cmd" }).ToArray();
        foreach (var n in need) {
            Assert.Contains(n, copied, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(n, checkedSet, StringComparer.OrdinalIgnoreCase);
        }
        // native's own two (native/tools), copied the same way
        string csproj = Read(NativeDir(), "src", "Mantle.App", "Mantle.App.csproj");
        foreach (var n in NativeRescue) {
            Assert.True(File.Exists(Path.Combine(NativeDir(), "tools", n)), n);
            Assert.Contains(@"..\..\tools\" + n, csproj);
        }
        copied = copied.Concat(NativeRescue).ToArray();
        Assert.Equal(copied.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), checkedSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_unpacked_zip_has_the_ping_list_beside_the_sidecar()
    {
        // sidecar/TopbarPing.cs looks for ping-targets.json beside its exe or one folder above; the zip has the exe at its top
        Assert.True(File.Exists(Path.Combine(RepoDir, "sidecar", "ping-targets.json")));
        string src = Read(NativeDir(), "tools", "publish.ps1");
        Assert.Contains("Join-Path $Out 'Mantle.Sidecar.exe'", src);
        Assert.Contains("'sidecar\\ping-targets.json') -Destination (Join-Path $Out 'ping-targets.json')", src);
        string csproj = Read(NativeDir(), "src", "Mantle.App", "Mantle.App.csproj");
        foreach (var shipped in new[] { @"assets\backgrounds\**\*", @"assets\icons\mantle-files.ico", @"assets\icons\mantle-taskmgr.ico", @"assets\icons\mantle-settings.ico", @"assets\icons\mantle-player.ico" })
            Assert.Contains(@"Include=""..\..\..\" + shipped, csproj);
    }

    /// A window whose icon file is missing shows Windows' blank one and only the log says so.
    [Fact]
    public void Every_icon_a_window_asks_for_is_there_in_every_size_and_is_copied_beside_the_exe()
    {
        string app = Path.Combine(NativeDir(), "src", "Mantle.App"), csproj = Read(app, "Mantle.App.csproj");
        var asked = Directory.EnumerateFiles(Path.Combine(app, "Surfaces"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(mantle-[a-z]+\\.ico)\"").Select(m => m.Groups[1].Value)).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "mantle-files.ico", "mantle-player.ico", "mantle-settings.ico", "mantle-taskmgr.ico", "mantle-wallpapers.ico" }, asked);
        foreach (string n in asked)
        {
            Assert.Contains(@"Include=""..\..\..\assets\icons\" + n, csproj);
            byte[] b = File.ReadAllBytes(Path.Combine(RepoDir, "assets", "icons", n));
            Assert.Equal(1, BitConverter.ToUInt16(b, 2));                    // an icon, not a cursor
            var sizes = Enumerable.Range(0, BitConverter.ToUInt16(b, 4)).Select(i => b[6 + 16 * i] is 0 ? 256 : (int)b[6 + 16 * i]).Order().ToArray();
            Assert.Equal((n, "16 20 24 32 40 48 64 256"), (n, string.Join(' ', sizes)));
        }
    }

    /// Something asked for from outside Mantle has no window to say in why it did not open, so the tray says it.
    [Fact]
    public void What_did_not_open_is_said_by_the_tray_and_the_player_is_waited_for_at_most_20_seconds()
    {
        string app = Read(NativeDir(), "src", "Mantle.App", "App.xaml.cs");
        Assert.Contains("if (no != null) _tray?.Notice(req.Label + \" did not open\", no);", app);
        Assert.Contains("WallpapersSurface.DidNotOpen = why => _hostLoop?.Post(() => _tray?.Notice(\"Wallpapers did not open\", why));", app);
        Assert.Contains("const int PlayerWaitMs = 20000;", app);
        int wait = app.IndexOf("async Task<string?> PlayerFromSecondAsync", StringComparison.Ordinal);
        int closing = app.IndexOf("if (_shutdown.Started) return \"Mantle is closing\";", wait, StringComparison.Ordinal),
            ready = app.IndexOf("PlayerFeature.Current is { } player && (!player.Ready ||", wait, StringComparison.Ordinal),
            late = app.IndexOf("took.ElapsedMilliseconds > PlayerWaitMs) return \"Mantle Player did not start.", wait, StringComparison.Ordinal);
        // a switched-off player answers at once with its own words; only one that is not there yet is waited for
        Assert.True(wait > 0 && wait < closing && closing < ready && ready < late, $"{wait} {closing} {ready} {late}");
        string walls = string.Concat(Directory.EnumerateFiles(Path.Combine(NativeDir(), "src", "Mantle.App", "Surfaces", "Wallpapers"), "*.cs").Select(File.ReadAllText));
        Assert.Contains("DidNotOpen?.Invoke(", walls);
    }

    [Fact]
    public void The_app_says_a_crash_once_reports_real_problems_and_logs_no_file_he_opened()
    {
        string app = Read(NativeDir(), "src", "Mantle.App", "App.xaml.cs"), host = Read(NativeDir(), "src", "Mantle.App", "Program.cs");
        Assert.Contains("_supervisor.TakeNotice(rec.At, rec.Restarted, Clock, rec.Words)", app);
        Assert.Contains("_look?.Say(crashed.Title, crashed.Words, () => _tray?.Notice(crashed.Title, crashed.Words))", app);   // the tray only when no pop-up drew it
        Assert.Contains("_recent.Problems(ShellStateHub.Problems(s)", app);
        Assert.Contains("_recent.List());", app);
        Assert.Contains("TrayReport.Build(snap, Mantle.Core.Logging.LogScrubber.ForThisMachine().Scrub)", app);
        Assert.DoesNotContain("string.Join(' ', argv)", app);
        Assert.DoesNotContain("string.Join(' ', args.Raw)", host);
        Assert.Equal("--live --open=player --play=(a file) (a file)", Mantle.Core.OpenRequest.ForLog(new[] { "--live", "--open=player", @"--play=C:\x\a song.mp3", @"C:\x\b.mp3" }));
    }

    [Fact]
    public void Whether_this_copy_is_an_installed_one_is_asked_once_and_the_welcome_and_the_first_start_get_that_answer()
    {
        string app = Path.Combine(NativeDir(), "src", "Mantle.App");
        var code = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(app, f).Replace('\\', '/').Split('/').Any(p => p is "bin" or "obj"))
            .ToDictionary(f => Path.GetRelativePath(app, f).Replace('\\', '/'), File.ReadAllText);
        Assert.Equal("Program.cs", Assert.Single(code, f => f.Value.Contains("IsInstalled(", StringComparison.Ordinal)).Key);
        Assert.Contains("static readonly bool Installed = Mantle.Core.Boot.FirstStart.IsInstalled(AppContext.BaseDirectory);", code["Program.cs"]);
        Assert.Contains("packaged: Host.Installed, WelLog)", code["Program.cs"]);
        Assert.Contains("_flow.State(_ctx.Test, Mantle.App.Host.Installed)", code["Surfaces/Welcome/WelcomeSurface.cs"]);
        Assert.Contains("bool installed = Host.Installed;", code["Surfaces/FirstStart/FirstStartRun.cs"]);
        Assert.DoesNotContain(code, f => f.Value.Contains("packaged: false", StringComparison.Ordinal) || f.Value.Contains("packaged: true", StringComparison.Ordinal));
    }

    [Fact]
    public void The_exe_finds_its_restore_script_where_the_build_puts_it()
    {
        string host = Read(NativeDir(), "src", "Mantle.App", "Program.cs");
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"tools\", \"restore-windows.ps1\")", host);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"tools\", \"restore-windows-native.ps1\")", host);
        Assert.Contains("RecoveryCommand => StartLines.RecoveryCommand(RescueScript)", host);   // what a person is told to run
        Assert.Contains("StartLines.LiveLines(Host.RescueScript,", host);
        // the published folder from this run's build stage (ci.ps1 -Out native/out), when there is one
        string bin = Path.Combine(NativeDir(), "out", "bin", "MantleNative");
        if (!File.Exists(Path.Combine(bin, "MantleNative.exe"))) return;
        foreach (var n in CopiedByCsproj())
            Assert.True(File.Exists(Path.Combine(bin, "tools", n)), $"native/out/bin/MantleNative/tools/{n} is next to the published exe");
    }
}
