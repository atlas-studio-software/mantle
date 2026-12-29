using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Player;
using Xunit;

namespace Mantle.Core.Tests.Installer;

/// <summary>
/// lane n-installrun: native/installer/take-out-player.ps1, what the uninstaller does with Mantle Player's entries in
/// Windows' lists of apps. Run ONLY with -DryRun on a made-up registry: no real one is read or changed here.
/// </summary>
public class TakeOutPlayerTests
{
    const string Here = @"C:\made-up\Programs\Mantle";

    /// What Settings writes for the copy at this path, one "key|name|data" line per value.
    static IEnumerable<string> Entries(string exe) => new PlayerDefaults(exe).Plan().Select(w => $"{w.Key}|{w.Name}|{w.Data}");

    static (int Code, List<string> Lines)? Play(IEnumerable<string> registry, params string[] more)
    {
        using var d = new TestDir("takeout");
        return InstallerFiles.Run(Path.Combine(InstallerFiles.Dir(), "take-out-player.ps1"), null, ["-InstallDir", Here, "-DryRun", "-Assume", d.Write("reg.txt", string.Join("\r\n", registry)), .. more]);
    }

    static List<string> Steps(List<string> lines) => lines.Where(l => l.StartsWith("would take out ")).Select(l => l["would take out ".Length..]).ToList();

    [Fact]
    public void Everything_Settings_wrote_for_this_copy_goes_and_only_by_the_apps_own_rules()
    {
        if (Play(Entries(Here + @"\MantleNative.exe")) is not { } r) return;
        Assert.True(r.Code == 0 && r.Lines[^1] == "Mantle Player was taken out of Windows' lists of apps", string.Join("\n", r.Lines));
        var steps = Steps(r.Lines);
        foreach (string type in PlayerDefaults.Types) {
            string id = PlayerDefaults.Video.Contains(type) ? PlayerDefaults.VideoId : PlayerDefaults.AudioId;
            Assert.Contains($@"the value {id} in Software\Classes\{type}\OpenWithProgids", steps);
            Assert.Contains($@"the empty key Software\Classes\{type}", steps);   // nothing else was in it
        }
        foreach (string key in new[] { @"Software\Classes\MantlePlayer.Video", @"Software\Classes\MantlePlayer.Audio", @"Software\Mantle\Player" }) Assert.Contains($"the key {key} and all in it", steps);
        Assert.Contains($"the value Mantle Player in {PlayerDefaults.Registered}", steps);
        Assert.Contains(@"the empty key Software\Mantle", steps);
        // each step is one PlayerDefaults allows
        foreach (string step in steps) {
            if (Regex.Match(step, @"^the value (.+) in (Software\\.+)$") is { Success: true } v) Assert.True(PlayerDefaults.MayWrite(v.Groups[2].Value, v.Groups[1].Value), step);
            else if (Regex.Match(step, @"^the empty key (.+)$") is { Success: true } e) Assert.True(PlayerDefaults.MayRemoveKey(e.Groups[1].Value, true), step);
            else Assert.True(PlayerDefaults.MayRemoveKey(Regex.Match(step, @"^the key (.+) and all in it$").Groups[1].Value, false), step);
        }
    }

    [Fact]
    public void What_other_apps_put_beside_them_stays()
    {
        string[] others = [@"Software\Classes\.mp4\OpenWithProgids|Other.Video|", @"Software\Classes\.mkv||Other.File", @"Software\RegisteredApplications|Other|x", @"Software\Mantle\Else|a|b"];
        if (Play(Entries(Here + @"\MantleNative.exe").Concat(others)) is not { } r) return;
        Assert.Equal(0, r.Code);
        var steps = Steps(r.Lines);
        Assert.DoesNotContain(steps, s => s.Contains("Other"));
        Assert.Contains(@"the value MantlePlayer.Video in Software\Classes\.mp4\OpenWithProgids", steps);
        foreach (string key in new[] { @"Software\Classes\.mp4\OpenWithProgids", @"Software\Classes\.mp4", @"Software\Classes\.mkv", @"Software\RegisteredApplications", @"Software\Mantle" }) Assert.DoesNotContain($"the empty key {key}", steps);
        Assert.Contains(@"the empty key Software\Classes\.mkv\OpenWithProgids", steps);
    }

    [Theory]
    [InlineData(@"C:\made-up\clone\MantleNative.exe")]
    [InlineData(@"C:\made-up\Programs\Mantle2\MantleNative.exe")]           // a longer name that starts the same
    [InlineData(@"C:\made-up\Programs\Mantle\..\Other\MantleNative.exe")]
    public void Entries_that_start_another_copy_are_left_alone(string exe)
    {
        if (Play(Entries(exe)) is not { } r) return;
        Assert.True(r.Code == 0 && Assert.Single(r.Lines).Contains("another copy of Mantle, so it was left alone"), string.Join("\n", r.Lines));
    }

    [Fact]
    public void What_the_two_kinds_share_stays_while_another_copy_needs_it()
    {
        var mixed = Entries(Here + @"\MantleNative.exe").Where(l => !l.Contains(@"\MantlePlayer.Audio\")).Concat(Entries(@"C:\made-up\clone\MantleNative.exe").Where(l => l.Contains(@"\MantlePlayer.Audio\")));
        if (Play(mixed) is not { } r) return;
        var steps = Steps(r.Lines);
        Assert.Equal(0, r.Code);
        Assert.Contains(@"the key Software\Classes\MantlePlayer.Video and all in it", steps);
        Assert.DoesNotContain(steps, s => s.Contains("MantlePlayer.Audio") || s.Contains("RegisteredApplications") || s.Contains(@"Software\Mantle"));
    }

    [Fact]
    public void Nothing_there_is_no_failure_and_a_refusal_is_said_while_the_rest_goes_on()
    {
        if (Play([@"Software\Classes\.mp4\OpenWithProgids|Other.Video|"]) is not { } none) return;
        Assert.True(none.Code == 0 && Assert.Single(none.Lines) == "Mantle Player was not in Windows' lists of apps", string.Join("\n", none.Lines));

        var r = Play(Entries(Here + @"\MantleNative.exe"), "-AssumeRefused", @"Software\Classes\MantlePlayer.Video")!.Value;
        Assert.Equal(1, r.Code);
        Assert.Contains("1 of its registry entries stayed (a made-up reason)", r.Lines[^1]);
        Assert.Contains(@"the key Software\Mantle\Player and all in it", Steps(r.Lines));
    }

    [Fact]
    public void Only_the_uninstaller_runs_it_after_nothing_can_be_refused_any_more_and_its_failure_stops_nothing()
    {
        string nsi = Regex.Replace(InstallerFiles.Read("native", "installer", "mantle.nsi"), @"(?m)^\s*;.*\n", "");
        int uninstall = nsi.IndexOf("Section \"Uninstall\"", StringComparison.Ordinal), first = nsi.IndexOf("take-out-player.ps1", StringComparison.Ordinal);
        Assert.True(uninstall > 0 && first > uninstall);   // so an update keeps the entries
        string after = nsi[first..];
        Assert.True(first > nsi.IndexOf("${If} $Renamed = 0", uninstall, StringComparison.Ordinal));
        Assert.DoesNotContain("Quit", after[..after.IndexOf("SectionEnd", StringComparison.Ordinal)]);
        Assert.Contains("Call un.sayLeft", after);
        string script = Regex.Replace(InstallerFiles.Read("native", "installer", "take-out-player.ps1"), @"(?m)^\s*#.*$", "");
        Assert.DoesNotMatch(new Regex("UserChoice|LocalMachine|HKLM", RegexOptions.IgnoreCase), script);
    }
}
