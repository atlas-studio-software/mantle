using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// <summary>The settings of a wallpaper on the side of the Wallpapers window ("Customise").</summary>
public class WallpaperEditorTests
{
    static WallpaperProp Prop(string name, string type, double min = 0, double max = 10, double step = 1, string[]? items = null, string text = "", string folder = "")
        => new(name, type, text == "" ? "The " + name : text, null, min, max, step, items ?? Array.Empty<string>(), folder, "", "");

    static WindowKit Kit(JsonObject? values = null, params WallpaperProp[] props)
    {
        var k = WindowKit.Usual();
        k.Edit("a", c => c with { HasProps = true });
        k.PropSet = new(props, values ?? new JsonObject(), "");
        return k;
    }
    static string[] Sent(WindowKit k) => k.Calls.Where(c => !c.StartsWith("props")).ToArray();

    [Fact]
    public void Each_kind_of_setting_has_its_value_and_words()
    {
        var k = Kit(new() { ["speed"] = 2.5, ["on"] = true, ["mode"] = 1, ["file"] = "b.png", ["tint"] = "#A0b1C2", ["say"] = "hello", ["go"] = "Run it", ["note"] = "Just words", ["odd"] = 1, ["bad"] = "red", ["none"] = 4 },
            Prop("speed", "slider", 0, 5, 0), Prop("on", "checkbox"), Prop("mode", "dropdown", items: new[] { "Slow", "Fast" }), Prop("file", "folderDropdown", folder: "pics"), Prop("tint", "color"),
            Prop("say", "textbox"), Prop("go", "button"), Prop("note", "label"), Prop("odd", "wheel"), Prop("bad", "color"), Prop("none", "dropdown"), Prop("lost", "folderDropdown", folder: "pics"));
        k.Options["file"] = new[] { "a.png", "b.png" };
        var e = k.W.Editor!;
        var f = e.Fields.ToDictionary(x => x.Name);
        Assert.Equal(("a", "", false), (e.Id, e.Trouble, e.Resetting));
        Assert.Equal((2.5, "2.5", 1.0, "The speed"), (f["speed"].Number, f["speed"].Shown, f["speed"].Step, f["speed"].Label));
        Assert.Equal((true, 1, 1, "#A0b1C2", "hello"), (f["on"].On, f["mode"].Index, f["file"].Index, f["tint"].Text, f["say"].Text));
        Assert.Equal(("Run it", "Just words", "", "#000000"), (f["go"].Text, f["note"].Text, f["note"].Label, f["bad"].Text));
        Assert.Equal((WallpaperFieldKind.Unknown, false, "Mantle does not know the \"wheel\" kind of setting, so this one cannot be changed here."), (f["odd"].Kind, f["odd"].Enabled, f["odd"].Help));
        Assert.Equal((false, "No choices", -1), (f["none"].Enabled, f["none"].Nothing, f["none"].Index));
        Assert.Equal((false, "No files in pics"), (f["lost"].Enabled, f["lost"].Nothing));
        f["odd"].Press();
        Assert.Empty(Sent(k));
        WindowKit.Words(k.W);
    }

    [Fact]
    public void A_dragged_slider_is_sent_ten_times_a_second_and_saved_when_he_lets_go()
    {
        var k = Kit(null, Prop("speed", "slider"));
        var f = k.W.Editor!.Fields[0];
        f.Slide(1, false); f.Slide(2, false);
        Assert.Empty(Sent(k));
        k.Wait(0.1);
        f.Slide(3, false); k.Wait(0.05); f.Slide(4, false); k.Wait(0.05);
        Assert.Equal(new[] { "send a.speed=2", "send a.speed=4" }, Sent(k));
        f.Slide(5, false); f.Slide(6, true); k.Wait(1);      // letting go: what was still waiting is not sent after it
        Assert.Equal("save a.speed=6", Sent(k)[2]);
        Assert.Equal(3, Sent(k).Length);
        f.Slide(99, true);
        Assert.Equal((10.0, "save a.speed=10"), (f.Number, Sent(k).Last()));
    }

    [Fact]
    public void The_other_settings_are_saved_at_once()
    {
        var k = Kit(null, Prop("on", "checkbox"), Prop("mode", "dropdown", items: new[] { "Slow", "Fast" }), Prop("file", "folderDropdown"), Prop("tint", "color"), Prop("say", "textbox"), Prop("go", "button"));
        k.Options["file"] = new[] { "a.png" };
        var f = k.W.Editor!.Fields;
        f[0].Check(true); f[1].Choose(1); f[1].Choose(1); f[1].Choose(9); f[2].Choose(0); f[4].Type("hi"); f[4].Type("hi"); f[5].Press();
        f[3].Colour("#111111", false); k.Wait(0.1); f[3].Colour("#222222", true);
        Assert.Equal(new[] { "save a.on=true", "save a.mode=1", "save a.file=\"a.png\"", "save a.say=\"hi\"", "save a.go=true", "send a.tint=\"#111111\"", "save a.tint=\"#222222\"" }, Sent(k));
    }

    [Fact]
    public void A_change_from_outside_never_rebuilds_the_editor()
    {
        var k = Kit(null, Prop("speed", "slider"));
        var e = k.W.Editor;
        e!.Fields[0].Slide(4, false);
        k.Edit("b", c => c with { Title = "Another" }); k.Push(); k.Push(); k.W.TogglePause();
        Assert.Same(e, k.W.Editor);
        Assert.Equal(4, e.Fields[0].Number);
        Assert.Single(k.Calls, "props a");
        k.W.Pick("b");
        Assert.Null(k.W.Editor);
        k.W.Pick("a");
        Assert.NotSame(e, k.W.Editor);
    }

    [Fact]
    public void A_drag_that_never_ended_is_kept_when_he_leaves()
    {
        var k = Kit(null, Prop("speed", "slider"));
        k.W.Editor!.Fields[0].Slide(4, false); k.Wait(0.1);
        k.W.Pick("b");
        Assert.Equal(new[] { "send a.speed=4", "save a.speed=4" }, Sent(k));
        k.W.Pick("a"); k.W.Editor!.Fields[0].Slide(7, false);
        k.W.Dispose(); k.Wait(1);
        Assert.Equal("save a.speed=7", Sent(k).Last());
        Assert.Equal(3, Sent(k).Length);
    }

    [Fact]
    public void Reset_gives_a_new_editor_and_nothing_old_lands_after_it()
    {
        var k = Kit(null, Prop("speed", "slider"));
        var e = k.W.Editor!;
        e.Fields[0].Slide(9, false);
        k.Held = true; e.Reset(); e.Reset();
        Assert.True(e.Resetting);
        k.PropSet = k.PropSet! with { Values = new() { ["speed"] = 3 } };
        k.Flush(); k.Held = false; k.Wait(1);
        Assert.Equal(new[] { "reset a" }, Sent(k));
        Assert.NotSame(e, k.W.Editor);
        Assert.Equal(3, k.W.Editor!.Fields[0].Number);
        k.Refuse["reset"] = "this change was not saved: the disk is full";
        k.W.Editor.Reset();
        Assert.Equal("Reset failed: this change was not saved: the disk is full.", k.S.Notice!.Words);
        k.Refuse["reset"] = "";
        k.W.Editor.Reset();
        Assert.False(k.W.Editor.Resetting);
        Assert.StartsWith("Reset failed: something went wrong inside Mantle", k.S.Notice!.Words);
        WindowKit.Words(k.W);
    }

    [Fact]
    public void A_setting_that_did_not_work_says_so_under_itself_until_it_does()
    {
        var k = Kit(null, Prop("on", "checkbox"));
        var f = k.W.Editor!.Fields[0]; int told = 0; f.Changed += () => told++;
        k.Refuse["prop"] = "this change was not saved: another app is using it";
        f.Check(true);
        Assert.Equal(("This change was not saved: another app is using it.", 1), (f.Error, told));
        k.Refuse["prop"] = ""; f.Check(false);
        Assert.Equal("Something went wrong inside Mantle, so this was not changed.", f.Error);
        k.Refuse.Clear(); f.Check(true);
        Assert.Equal(("", 3), (f.Error, told));
        Assert.Equal("a wallpaper setting: InvalidOperationException", k.Log.Single());
    }

    [Fact]
    public void Settings_that_cannot_be_read_say_why()
    {
        var k = Kit(); k.Refuse["props"] = "its settings file is damaged";
        Assert.Equal(("Its settings file is damaged.", 0), (k.W.Editor!.Trouble, k.W.Editor.Fields.Count));
        k = Kit(); k.Refuse["props"] = "";
        Assert.StartsWith("Its settings could not be read: something went wrong inside Mantle.", k.W.Editor!.Trouble);
        WindowKit.Words(k.W);
        k = Kit(); k.Open(); k.Held = true;                 // an answer that comes after he moved on is not shown
        k.Edit("b", c => c with { HasProps = true }); k.Push(); k.Flush();
        k.W.Pick("b"); k.W.Pick("c"); k.Flush();
        Assert.Null(k.W.Editor);
    }
}
