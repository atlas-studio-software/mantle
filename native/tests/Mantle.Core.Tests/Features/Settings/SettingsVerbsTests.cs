using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Tests.Features.Wallpapers;
using Mantle.UiTests.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// What the pages of System, Network and Devices ask the helper: only names it has, never one of its own test commands, and
/// each with the time Electron gives it.
public class SettingsVerbsTests
{
    public static TheoryData<string> Sections => SettingsMadeUpPcTests.Sections;
    static readonly string Root = WallKit.RepoRoot();
    static readonly string[] TestOnly = ["sysdisplay.testArm", "sysdisplay.decide", "syssound.decide", "sysstorage.sandboxTest"];

    /// Written like a helper's name, but a value or a command of this Mantle.
    static readonly string[] NotNames = ["mouse.present", "mouse.buttons", "mouse.wheel", "touchpad.present", "touchpad.scrollReversed", "touchpad.values", "toasts.state", "powermode.state", "gamemode.state",
        "keyboard.defaultInput", "keyboard.perAppInput", "keyboard.languageBar"];   // parts of the syslang.get answer

    static string Folder(string section) => section switch { "system" => "System", "internet" => "Network", "time" => "Time", "privacy" => "Privacy", "accessibility" => "Accessibility", "update" => "Update", _ => "Devices" };
    static string Pages(string section) => string.Join("\n", Directory.GetFiles(Path.Combine(Root, "native", "src", "Mantle.Core", "Features", "Settings", "Sections", Folder(section)), "*.cs").Select(File.ReadAllText));
    static string Lib(string section) => File.ReadAllText(Path.Combine(Root, "lib", "features", "_settings-sections", section + ".js"));

    [Theory, MemberData(nameof(Sections))]
    public void Every_name_a_page_asks_for_is_one_the_helper_has_and_not_a_test_command(string section)
    {
        string helper = string.Join("\n", Directory.GetFiles(Path.Combine(Root, "sidecar"), "*.cs").Select(File.ReadAllText));
        var verbs = Regex.Matches(helper, @"(?:\.Add\(|\bcase )""([a-z]+(?:\.\w+)?)""").Select(m => m.Groups[1].Value).ToHashSet();
        var admin = Regex.Matches(helper, @"\[Elevated\(""([\w.]+)""").Select(m => m.Groups[1].Value).ToHashSet();
        var families = verbs.Where(v => v.Contains('.')).Select(v => v.Split('.')[0]).ToHashSet();
        string pages = Pages(section);
        var steps = Regex.Matches(pages, @"\bElevate(?:d|Async)\(\s*""([\w.]+)""").Select(m => m.Groups[1].Value).ToHashSet();
        // what goes straight to the helper, and whatever else is written in the page as "family.verb", however it gets to the road
        var asked = Regex.Matches(pages, @"(?:Verb|VerbAsync|ChangeAsync)\((?:""\w+"", )?""([\w.]+)""(?:\)|,(?!\s*""))").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(pages, @"""([a-z]+)\.(\w+)""").Where(m => families.Contains(m.Groups[1].Value)).Select(m => m.Value.Trim('"')))
            .Where(v => !steps.Contains(v) && !NotNames.Contains(v)).ToHashSet();
        Assert.True(asked.Count >= section switch { "accessibility" => 3, "privacy" or "update" => 4, _ => 12 }, "only " + asked.Count + " names were found: " + string.Join(" ", asked));
        Assert.True(asked.All(v => verbs.Contains(v) || admin.Contains(v)), "not the helper's: " + string.Join(" ", asked.Where(v => !verbs.Contains(v) && !admin.Contains(v))));
        Assert.Empty(steps.Where(a => !admin.Contains(a)));
        Assert.Empty(asked.Intersect(TestOnly));
        Assert.All(TestOnly[1..], t => Assert.Contains(t, verbs));   // so the line above can fail; the first has left the helper
    }

    /// The time Electron gives each of its helper's commands (lib/features/_settings-sections).
    static Dictionary<string, HashSet<int>> Theirs(string section)
    {
        string js = Lib(section);
        foreach (Match m in Regex.Matches(js, @"^  (\w+): '([a-z]+\.\w+)',", RegexOptions.Multiline)) js = Regex.Replace(js, @"\bSIDECAR\." + m.Groups[1].Value + @"\b", "'" + m.Groups[2].Value + "'");   // written once at the top
        var all = new Dictionary<string, HashSet<int>>();
        void Put(string verb, int ms) { if (!all.TryGetValue(verb, out var s)) all[verb] = s = []; s.Add(ms); }
        foreach (Match m in Regex.Matches(js, @"\w+: \['([\w.]+)'(?:, \[[^\]]*\])?(?:, (\d+))?\]")) Put(m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 8000);
        foreach (Match m in Regex.Matches(js, @"(?:write|send)\(env, ([^\n]*)"))
            if (Regex.Match(m.Value, @"ms: (\d+)") is { Success: true } a || (a = Regex.Match(m.Value, @", (\d+)\)(?:[;,]|\r?$)")).Success)
                foreach (Match v in Regex.Matches(m.Value, @"'([a-z]+(?:\.\w+)?)'"))
                    Put(v.Groups[1].Value, int.Parse(a.Groups[1].Value));
        return all;
    }

    [Theory, MemberData(nameof(Sections))]
    public void Every_question_waits_as_long_as_in_Electron(string section)
    {
        var pc = new MadeUpPc(section);
        foreach (string page in pc.Pages) using (pc.Open(page)) pc.Wait(16000);
        foreach (var p in pc.Presses)
        {
            var one = new MadeUpPc(section);
            using (var s = one.Open(p.Page)) one.Do(s, p);
            pc.Waits.UnionWith(one.Waits);
        }
        var theirs = Theirs(section);
        var bad = new List<string>();
        int same = 0;
        foreach (string w in pc.Waits)
        {
            string verb = w.Split(' ')[0]; int ms = int.Parse(w.Split(' ')[1]);
            var want = theirs.TryGetValue(verb, out var t) ? t : [section == "devices" ? 8000 : 20000];   // a change without its own (_devices-bridge.js: 8 s)
            if (section == "system" && verb == "sysstorage.cleanup") want = [600000];
            if (verb == "access.set") want = [10000, 30000];   // a contrast theme gets 30 s (AccessibilityPagesProofTests: The_pages_wait_...)
            if (want.Contains(ms)) same++; else bad.Add($"{w}, Electron {string.Join(" or ", want)}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        int least = section switch { "system" => 20, "accessibility" => 3, "privacy" => 5, "update" => 4, _ => 9 };   // so this can fail: the reads and the presses of the made-up PC
        Assert.True(same >= least, "only " + same + " were asked: " + string.Join(", ", pc.Waits));
    }
}
