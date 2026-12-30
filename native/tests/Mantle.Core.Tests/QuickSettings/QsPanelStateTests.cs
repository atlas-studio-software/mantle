using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>The quick settings panel's own rules (ui/bar/bar.js qsTake, qsSet, toggle, slider): what a push may change, what
/// undoes a guess, what a click on an unread tile says, and how a dragged slider sends.</summary>
public class QsPanelStateTests
{
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static double? Level(QsPanelState s, string part) => QsParts.Num(s.Part(part)?["level"]);

    static QsPanelState Read()
    {
        var s = new QsPanelState();
        s.Take(J("""{"volume":{"ok":true,"level":40,"muted":false},"brightness":{"ok":true,"present":true,"level":70},"wifi":{"ok":true,"present":true,"on":true,"connected":true},"bluetooth":{"ok":true,"present":false,"on":false}}"""), _ => false);
        return s;
    }

    [Fact]
    public void BAR_555_a_push_changes_every_part_but_the_one_under_the_hand_or_on_its_way()
    {
        var s = Read();
        s.Take(J("""{"volume":{"ok":true,"level":10,"muted":true},"brightness":{"ok":true,"present":true,"level":20}}"""), p => p == "volume");
        Assert.Equal(40, Level(s, "volume"));               // the hand has the level
        Assert.True(QsParts.IsTrue(s.Part("volume")!["muted"]));   // and only the level
        Assert.Equal(20, Level(s, "brightness"));

        s.Begin("wifi", g => g["on"] = false);
        s.Begin("mute", g => g["muted"] = false);
        s.Take(J("""{"wifi":{"ok":true,"present":true,"on":true},"volume":{"ok":true,"level":55,"muted":true},"brightness":{"ok":true,"present":true,"level":30}}"""), _ => false);
        Assert.False(QsParts.IsTrue(s.Part("wifi")!["on"]));       // the read-back decides, not a push from before it
        Assert.False(QsParts.IsTrue(s.Part("volume")!["muted"]));  // a mute on its way holds the volume part too
        Assert.Equal(30, Level(s, "brightness"));

        Assert.False(s.End("mute", JsonValue.Create(false), J("""{"state":{"ok":true,"level":55,"muted":false}}"""), null));
        s.Take(J("""{"volume":{"ok":true,"level":60,"muted":false}}"""), _ => false);
        Assert.Equal(60, Level(s, "volume"));
        Assert.False(s.Take(J("null"), _ => false));
    }

    [Fact]
    public void BAR_558_a_refused_set_or_one_with_no_read_back_asks_the_system_again()
    {
        var s = Read();
        s.Begin("wifi", g => { g["on"] = false; g["connected"] = false; });
        Assert.True(s.Busy("wifi"));
        Assert.False(QsParts.IsTrue(s.Part("wifi")!["on"]));
        Assert.True(s.End("wifi", JsonValue.Create(false), default, "Windows said no"));
        Assert.False(s.Busy("wifi"));
        Assert.Contains("Windows said no", s.Notes["wifi"]);
        s.Take(J("""{"wifi":{"ok":true,"present":true,"on":true,"connected":true}}"""), _ => false);
        Assert.True(QsParts.IsTrue(s.Part("wifi")!["on"]));   // the reading undid the guess
        Assert.Contains("Windows said no", s.Notes["wifi"]);  // and the reason stays

        s.Begin("wifi", g => g["on"] = false);
        Assert.False(s.Notes.ContainsKey("wifi"));             // a new press drops the old refusal
        Assert.True(s.End("wifi", JsonValue.Create(false), J("{}"), null));   // done with no read-back: read it
        s.Begin("wifi", null);
        Assert.False(s.End("wifi", JsonValue.Create(false), J("""{"state":{"ok":true,"present":true,"on":false}}"""), null));
        Assert.False(QsParts.IsTrue(s.Part("wifi")!["on"]));

        s.Unread("the sidecar is not running");
        Assert.Contains("the panel may show old values: the sidecar is not running", s.Notes["qs"]);
        s.Take(J("{}"), _ => false);
        Assert.False(s.Notes.ContainsKey("qs"));
    }

    [Fact]
    public void BAR_559_a_click_on_an_unread_tile_says_so_and_reads_it_and_a_dead_one_does_nothing()
    {
        var s = Read();
        Assert.Equal(QsPanelState.Press.ReadFirst, s.Click("nightlight", "Night light", out _));
        Assert.Equal("Night light is still being read, so it cannot be switched yet", s.Notes["nightlight"]);
        Assert.Equal(QsPanelState.Press.Nothing, s.Click("bluetooth", "Bluetooth", out _));   // this PC has none
        s.Take(J("""{"nightlight":{"ok":false,"reason":"Night light cannot be read"}}"""), _ => false);
        Assert.Equal(QsPanelState.Press.Nothing, s.Click("nightlight", "Night light", out _));
        Assert.Equal(QsPanelState.Press.Switch, s.Click("wifi", "Wi-Fi", out bool want));
        Assert.False(want);
        s.Begin("wifi", g => g["on"] = false);
        Assert.Equal(QsPanelState.Press.Nothing, s.Click("wifi", "Wi-Fi", out _));   // one set at a time
    }

    [Fact]
    public async Task BAR_565_a_drag_sends_one_at_a_time_16_ms_apart_and_always_the_last_level_and_is_free_only_when_both_are_done()
    {
        var clock = new ManualScheduler();
        var sent = new List<int>();
        var open = new List<TaskCompletionSource<bool>>();
        int free = 0;
        var h = new HeldSlider(v => { sent.Add(v); var t = new TaskCompletionSource<bool>(); open.Add(t); return t.Task; }, (d, f) => clock.Delay(d, f), () => clock.NowMs, () => free++);
        async Task Answer(int i) { open[i].SetResult(true); for (int k = 0; k < 4; k++) await Task.Yield(); }

        h.Press();
        Assert.True(h.Held);   // the hand alone holds it: a push must not move it before the first level leaves
        for (int v = 41; v <= 60; v++) h.Push(v);
        Assert.Equal(new[] { 41 }, sent);
        await Answer(0);
        Assert.Equal(new[] { 41 }, sent);   // not before 16 ms have passed
        clock.Advance(16);
        Assert.Equal(new[] { 41, 60 }, sent);   // the newest, none of those between
        h.LetGo();
        Assert.True(h.Held);
        Assert.Equal(0, free);
        await Answer(1);
        Assert.False(h.Held);
        Assert.Equal(1, free);

        // Windows moved in between: a new press on the same level is a new set
        clock.Advance(100);
        h.Press();
        h.Push(60);
        Assert.Equal(new[] { 41, 60, 60 }, sent);
        await Answer(2);
        Assert.Equal(1, free);   // the hand still has it
        h.LetGo();
        Assert.Equal(2, free);
        h.LetGo();
        Assert.Equal(2, free);
    }
}
