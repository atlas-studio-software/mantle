using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.UiTests.Settings;
using Xunit;
using Xunit.Abstractions;

namespace Mantle.Core.Tests.Features.Settings;

/// The made-up PC of the page walk, and the real pages over it without a window.
public class SettingsMadeUpPcTests(ITestOutputHelper print)
{
    static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public async Task A_change_is_written_down_answered_and_seen_by_the_next_read()
    {
        var asked = new List<string>();
        var m = new SettingsTestMachine("""{"answers":{"x.get":{"a":{"on":false,"kept":1},"l":[1,2]}},"changes":{"x.set":{"answer":{"on":true},"then":{"x.get":{"a":{"on":true},"l":[3]}}},"x.no":{"answer":{"ok":false,"reason":"the disk is full"}}}}""", null, asked.Add);
        Assert.False((await m.VerbAsync("x.get", null, 100)).Value("a.on").On);
        Assert.True((await m.ChangeAsync("x.set", Args("""{"on":true}"""), 100)).Value("on").On);
        var now = await m.VerbAsync("x.get", null, 100);
        Assert.Equal((true, 1d, "[3]"), (now.Value("a.on").On, now.Num("a.kept"), now.Body.GetProperty("l").GetRawText()));
        var no = await m.ElevateAsync("x.no", Args("{}"), "system");
        Assert.Equal((false, "the disk is full"), (no.Ok, no.Reason));
        Assert.Equal(["""x.set {"on":true}""", "x.no {}"], asked);
    }

    [Fact]
    public async Task A_change_asked_twice_takes_the_next_answer_and_keeps_the_last()
    {
        var m = new SettingsTestMachine("""{"answers":{"x.get":{}},"changes":{"x.set":[{"then":{"x.get":{"n":1}}},{"then":{"x.get":{"n":2}}}]}}""");
        var seen = new List<double?>();
        for (int i = 0; i < 3; i++) { await m.ChangeAsync("x.set", Args("{}"), 100); seen.Add((await m.VerbAsync("x.get", null, 100)).Num("n")); await m.VerbAsync("x.get", null, 100); }
        Assert.Equal([1, 2, 2], seen);
    }

    [Fact]
    public async Task What_it_has_no_answer_for_fails_and_never_reaches_the_pc_below()
    {
        var below = new FakeRoad().Answer("usb.get", "{}").Answer("usb.set", "{}").Answer("settings.mantle", """{"ok":true}""");
        var asked = new List<string>();
        foreach (var m in new[] { new SettingsTestMachine("""{"answers":{}}""", below, asked.Add), new SettingsTestMachine("not json", below, asked.Add) })
            foreach (var r in new[] { await m.VerbAsync("usb.get", null, 100), await m.ChangeAsync("usb.set", Args("{}"), 100), await m.ElevateAsync("usb.set", Args("{}"), "devices") })
                Assert.Contains("the made-up machine", Assert.IsType<string>(r.Reason));
        Assert.Empty(below.Calls);
        Assert.Equal(4, asked.Count);
        Assert.True((await new SettingsTestMachine("""{"answers":{}}""", below).CommandAsync("settings.mantle", null)).Ok);   // Mantle's own go on
        Assert.False((await new SettingsTestMachine("not json", below).CommandAsync("settings.mantle", null)).Ok);
    }

    public static TheoryData<string> Sections => new(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Settings", "Machines"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)));

    /// Every page of the section is answered in full, so the window has all of it to draw: nothing is still loading, nothing asks the
    /// machine for something it lacks, no row is without words, and no words are a number with "NaN" or a piece of code in it.
    [Theory, MemberData(nameof(Sections))]
    public void Every_page_of_a_made_up_pc_is_answered_in_full(string section)
    {
        var pc = new MadeUpPc(section);
        var bad = new List<string>();
        foreach (var page in pc.Pages)
        {
            using var s = pc.Open(page);
            if (s.View.Failed) bad.Add(page + " has a part that could not be read");
            foreach (var r in s.View.Rows)
            {
                string words = string.Join(" | ", new[] { r.Label, r.Help, r.Reason, r.Info, r.Value.ToString(), r.Text, r.Empty }.Concat(r.Options.Select(o => o.Label)).Concat(r.Items.SelectMany(i => new[] { i.Item.Label, i.Item.Value, i.Item.Help, i.Reason, i.Info })));
                if (r.Waiting) bad.Add(r.Id + " is still loading");
                if (words.Replace(" | ", "").Trim().Length == 0 && r.Def is not DisplayMapRow) bad.Add(r.Id + " has no words");
                if (new[] { "the made-up machine", "NaN", "undefined", "null", "System.", "{0}" }.FirstOrDefault(words.Contains) is { } w) bad.Add($"{r.Id} says \"{w}\": {words}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.Empty(pc.Asked);                                                // opening a page changes nothing
    }

    /// Each press asks Windows for exactly this and nothing else, and the row then says what came of it.
    [Theory, MemberData(nameof(Sections))]
    public void Each_press_asks_for_its_change_and_the_row_says_what_came_of_it(string section)
    {
        var pc = new MadeUpPc(section);
        var bad = new List<string>();
        foreach (var (s, p) in pc.Presses.GroupBy(p => p.Page).SelectMany(g => { var open = pc.Open(g.Key); return g.Select(p => (open, p)); }))   // one visit, as in the window
        {
            var before = s.View.Row(p.Row);
            if (before == null || before.Disabled) { bad.Add($"{p}: {(before == null ? "no such row" : "off: " + before.Reason)}"); continue; }
            string old = before.Value.ToString();
            pc.Asked.Clear();
            pc.Do(s, p);
            var r = s.View.Row(p.Row)!;
            string asked = string.Join("\n", pc.Asked), said = SettingsLook.Status(r) + (p.Do == "act" ? string.Join(" ", r.Items.Select(i => i.Reason + i.Info)) : "");
            print.WriteLine($"{p}\n   asked {asked}\n   shows {old} -> {r.Value}\n   says {said}");
            if (asked != p.Asked) bad.Add($"{p}: asked {asked}, not {p.Asked}");
            if (p.Says != null ? !said.Contains(p.Says) : r.Reason != null && r.Reason != before.Reason) bad.Add($"{p}: says \"{said}\", not \"{p.Says}\"");
            string want = p.Shows ?? (p.Do is "press" or "act" ? old : p.To.ToString());
            if (r.Value.ToString() != want) bad.Add($"{p}: shows {r.Value}, not {want}");
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
