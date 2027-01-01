using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Mantle's own page over the real road: every switch and option of the real catalog, the real host behind it and the
/// files it writes. Only the features themselves are stand-ins, so nothing on this PC is touched.
public class SettingsMantleRowsTests
{
    const string Page = "mantle";

    static void T(Func<Rig, PageTest, Task> body) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        SettingsFeature f = null!;
        var own = Catalogs.Features.Single(d => d.Name == SettingsFeature.Name);
        r.Host.Load(Catalogs.Features.Where(d => d != own)
            .Select(d => r.D(d.Name, label: d.Label, chords: d.Chords.ToArray(), rest: d.Rest, defaultOn: d.DefaultOn, options: d.Options.ToArray()))
            .Append(FeatureDescriptor.Of(new FeatureAttribute(own.Name, own.Label, true) { Rest = true, Chords = own.Chords.ToArray() },
                () => f = new SettingsFeature(new SettingsFeature.Host(Show: _ => null, Hide: _ => null, Clock: new HostClock(time)))))
            .ToArray());
        await r.Host.Installed;
        f.WindowUp(true);
        using var t = PageTest.Open(Page, MantlePage.Page, new FakeRoad(), through: f.Road(r.Bus, r.Events));
        await Settle(r, t);
        await body(r, t);
    });

    /// All of it on the test's own thread, like the page and the host here: a yield went to the pool (an open page has no
    /// context), so on a busy PC each round waited for a free thread and a run of options took longer than the loop's guard.
    static Task Settle(Rig r, PageTest t) { for (int i = 0; i < 40; i++) { r.Time.AdvanceMs(10); t.AdvanceMs(10); } return Task.CompletedTask; }

    static JsonElement? Saved(Rig r, string file, string key) => r.Stores.Get(file).TryGet(key, out var v) ? v : null;

    [Fact]
    public void Every_feature_switch_shows_what_is_saved_writes_it_and_follows_the_tray_menu() => T(async (r, t) =>
    {
        foreach (var d in Catalogs.Features.Where(d => d.Name != SettingsFeature.Name))
        {
            var id = SettingsSearch.FeatureRow(d.Name);
            var words = d.Name == "switcher" ? "Mantle's window switcher" : d.Label;   // it stands in a group of its own, with its own words
            Assert.Equal((d.Name, words, d.DefaultOn), (d.Name, t[id].Label, t[id].Value.On));
            t.Page.Change(id, !d.DefaultOn);
            await Settle(r, t);
            Assert.Equal((d.Name, !d.DefaultOn, (string?)null), (d.Name, t[id].Value.On, t[id].Reason));
            Assert.Equal((d.Name, !d.DefaultOn), (d.Name, Saved(r, "features.json", d.Name)?.GetBoolean()));
            Assert.Equal((d.Name, !d.DefaultOn), (d.Name, r.Host.List().Single(f => f.Name == d.Name).Enabled));
            r.Host.TrySetEnabled(d.Name, d.DefaultOn, "the tray menu");
            await Settle(r, t);
            Assert.Equal((d.Name, d.DefaultOn), (d.Name, t[id].Value.On));   // the open page follows a switch turned elsewhere
        }
    });

    [Fact]
    public void Every_option_shows_its_default_and_each_value_it_offers_is_saved_and_can_be_put_back() => T(async (r, t) =>
    {
        int n = 0;
        foreach (var d in Catalogs.Features)
            foreach (var o in d.Options)
            {
                var id = SettingsSearch.OptionRow(d.Name, o.Key);
                if (d.Name == SettingsFeature.Name) continue;
                if (!d.DefaultOn) { r.Host.TrySetEnabled(d.Name, true, "a test"); await Settle(r, t); }   // its options are greyed while it is off
                var file = "features\\" + d.Name + ".json";
                Assert.Equal((id, o.Label), (id, t[id].Label));
                var start = t[id].Value;
                Val[] tries = o.Kind switch
                {
                    FeatureOptionKind.Bool => [!(bool)o.Default!, (bool)o.Default!],
                    FeatureOptionKind.Choice => t[id].Options.Select(c => c.Value).Reverse().ToArray(),
                    FeatureOptionKind.Number => [(double)Convert.ToDouble(o.Max), (double)Convert.ToDouble(o.Min)],
                    FeatureOptionKind.Folder => [System.IO.Path.GetTempPath().TrimEnd('\\')],
                    _ => ["some words"],
                };
                if (o.Kind == FeatureOptionKind.Bool) Assert.Equal((id, (bool)o.Default!), (id, start.On));
                if (o.Kind == FeatureOptionKind.Choice)
                {
                    Assert.Equal((id, o.Default?.ToString()), (id, start.ToString()));
                    Assert.Equal(o.Choices!.Select(c => c.Label), t[id].Options.Select(c => c.Label));
                }
                foreach (var v in tries)
                {
                    t.Page.Change(id, v);
                    await Settle(r, t);
                    Assert.Equal((id, v.ToString(), (string?)null), (id, t[id].Value.ToString(), t[id].Reason));
                    var host = r.Host.List().Single(f => f.Name == d.Name).Options.Single(x => x.Key == o.Key);
                    Assert.Equal((id, v.ToString()), (id, Plain(host.Value)));
                    Assert.True(Saved(r, file, o.Key) is { } s && Plain(s) == v.ToString(), $"{id}: {v} is not in {file}");
                }
                if (o.Kind != FeatureOptionKind.Bool && t.Has(id + ".reset"))
                {
                    t.Page.Press(id + ".reset");
                    await Settle(r, t);
                    Assert.False(t.Has(id + ".reset"));
                    Assert.Equal((id, start), (id, t[id].Value));
                }
                n++;
            }
        Assert.True(n >= 20, $"only {n} options were tried");
    });

    static string Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => ((Val)true).ToString(), JsonValueKind.False => ((Val)false).ToString(),
        JsonValueKind.Number => ((Val)e.GetDouble()).ToString(), JsonValueKind.String => e.GetString()!, _ => "",
    };

    /// A switch that cannot be saved goes back to what is true, and the row says why.
    [Fact]
    public void An_option_Mantle_refuses_goes_back_with_the_reason_on_its_row() => T(async (r, t) =>
    {
        var d = Catalogs.Features.First(x => x.Options.Any(o => o.Kind == FeatureOptionKind.Folder));
        var id = SettingsSearch.OptionRow(d.Name, d.Options.First(o => o.Kind == FeatureOptionKind.Folder).Key);
        var before = t[id].Value;
        t.Page.Change(id, "C:\\no\\such\\folder-mantle");
        await Settle(r, t);
        Assert.Equal(before, t[id].Value);
        Assert.Contains("that folder does not exist", t[id].Reason);
        Assert.Null(Saved(r, "features\\" + d.Name + ".json", d.Options.First(o => o.Kind == FeatureOptionKind.Folder).Key));
    });

    [Theory]
    [InlineData(500, true)]
    [InlineData(501, false)]
    public void A_text_option_takes_500_characters_and_no_more(int length, bool taken) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        r.Host.Load(new[] { r.D("aaa", options: new FeatureOption[] { new("note", "Note", FeatureOptionKind.Text, null) }) });
        await r.Host.Installed;
        var a = await r.Host.SetOptionAsync("aaa", "note", FeatureOptions.ToElement(new string('n', length)), "a test");
        Assert.Equal((taken, taken), (a.Ok, Saved(r, "features\\aaa.json", "note") != null));
        if (!taken) Assert.StartsWith("Note: ", a.Reason);
    });

    /// Every key the shipped features own, over the real list the Shortcuts page is drawn from.
    [Theory]
    [InlineData("Win+S", "Search")]
    [InlineData("Win+V", "Clipboard history")]
    [InlineData("Win+Tab", "Task view")]
    [InlineData("Win+Left", "Snap the window left")]
    [InlineData("Win+Right", "Snap the window right")]
    [InlineData("Win+Up", "Maximise or snap up")]
    [InlineData("Win+Down", "Restore or minimise")]
    [InlineData("Win+Z", "Snap layouts")]
    [InlineData("Win+Shift+S", "Screenshot (pick an area)")]
    [InlineData("PrintScreen", "Screenshot")]
    [InlineData("VolumeUp", "Volume up (Mantle pop-up)")]
    [InlineData("VolumeDown", "Volume down (Mantle pop-up)")]
    [InlineData("VolumeMute", "Mute (Mantle pop-up)")]
    [InlineData("Win+Alt+T", "Hide or show the top bar")]
    [InlineData("Win+Ctrl+T", "Keep the window on top")]
    [InlineData("Win+Alt+N", "Quick notes")]
    [InlineData("Win+I", "Mantle Settings")]
    [InlineData("Ctrl+Shift+Esc", "Task manager")]
    [InlineData("Win+R", "Run")]
    [InlineData("Win+X", "Quick links")]
    public void Each_key_a_shipped_feature_owns_is_listed_by_what_it_does(string keys, string does) => T(async (r, _) =>
    {
        var a = await r.Bus.CallAsync("settings.mantle", null, "a test");
        var row = Assert.Single(a.Result.GetProperty("shortcuts").EnumerateArray(), s => s.GetProperty("keys").GetString() == keys);
        Assert.Equal(does, row.GetProperty("what").GetString());
        Assert.NotEmpty(row.GetProperty("ownerLabel").GetString()!);
    });

    /// The sidebar as it ships: Home, Windows' own sections, then Mantle's.
    [Fact]
    public void The_real_sidebar_stands_in_its_order()
    {
        var all = new SettingsMap(SettingsMap.Real).Sections;
        Assert.Equal(["Home", "System", "Bluetooth & devices", "Network & internet", "Personalization", "Apps", "Accounts", "Time & language", "Gaming", "Accessibility", "Privacy & security", "Windows Update",
            "Mantle", "App power", "Windows pieces", "Screen time", "Keyboard shortcuts", "About Mantle"], all.Select(s => s.Title));
        Assert.Equal([SectionGroup.Home, SectionGroup.Windows, SectionGroup.Mantle], all.Select(s => s.Def.Group).Distinct());
    }

    [Theory]
    [InlineData("Night light", "night", 0, 5)]
    [InlineData("Turn on Night light", " nIGHT ", 8, 5)]           // what was typed, not how it was typed
    [InlineData("Night light", "nghtlt", -1, 0)]                   // found loosely
    [InlineData("Night light", "blue light", -1, 0)]               // found by another word
    [InlineData("Night light", "  ", -1, 0)]
    public void The_typed_part_of_a_results_name_is_marked(string label, string typed, int at, int length)
        => Assert.Equal(at < 0 ? null : (at, length), SettingsSearch.Marked(label, typed));

    /// Alike in every way that counts: the order they were listed in decides, both ways round.
    [Theory]
    [InlineData("aa")]
    [InlineData("bb")]
    public void Results_that_score_the_same_keep_the_order_they_are_listed_in(string first)
    {
        string[] ids = first == "aa" ? ["aa", "bb"] : ["bb", "aa"];
        var map = new SettingsMap(new[] { SettingsMapTests.Sec("system", "System", 10, SettingsMapTests.Page("p", "Page",
            ids.Select(id => (RowDef)new StatusRow("p." + id, "Same words") { Keywords = "k" }).ToArray())) });
        Assert.Equal(ids.Select(i => "p." + i), new SettingsSearch(map, FakeRoad.Read("{}"), []).For("same words").All.Select(f => f.Id));
    }
}
