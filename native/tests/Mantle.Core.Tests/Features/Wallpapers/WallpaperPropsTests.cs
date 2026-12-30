using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperPropsTests
{
    static WallpaperItem Item(string type, JsonObject? values = null)
        => WallpaperItem.Make("w1", "W", type, "index.html", null, null, "", "", "", values, new JsonObject(), DateTimeOffset.UnixEpoch);

    const string Web = """
    {
      // Lively allows comments
      "size": { "type": "slider", "text": "Size", "value": 5, "min": 1, "max": 10, "step": 1 },
      "on": { "type": "checkbox", "text": "On", "value": true },
      "mode": { "type": "dropdown", "text": "Mode", "value": 0, "items": ["a", "b", "c"] },
      "tint": { "type": "color", "text": "Tint", "value": "#112233" },
      "img": { "type": "folderDropdown", "text": "Picture", "value": "a.png", "folder": "pics", "filter": "*.png|*.jpg" },
      "say": { "type": "textbox", "text": "Say", "value": "hi" },
      "go": { "type": "button", "text": "Go", "value": "x" },
      "head": { "type": "label", "value": "A heading" },
      "odd": { "type": "matrix", "text": "Odd", "value": 1 },
      "bad": 5
    }
    """;

    static (WallKit K, string Dir) Folder(string? json = Web)
    {
        var k = new WallKit();
        if (json != null) k.Dir.Write(@"w1\LivelyProperties.json", json);
        foreach (var f in new[] { "b.jpg", "a.png", "c.txt" }) k.Put(@"w1\pics\" + f);
        return (k, k.Dir.File("w1"));
    }

    [Fact]
    public void A_video_has_six_and_a_picture_or_gif_has_one()
    {
        Assert.Equal(new[] { "speed", "scaler", "saturation", "hue", "brightness", "contrast" }, WallpaperProps.For(Item("video"), "").Props.Select(p => p.Name));
        Assert.Equal(new[] { "scaler" }, WallpaperProps.For(Item("picture"), "").Props.Select(p => p.Name));
        var set = WallpaperProps.For(Item("gif", new JsonObject { ["scaler"] = 1, ["unknown"] = 2 }), "");
        Assert.Equal("{\"scaler\":1}", set.Values.ToJsonString());
        Assert.Equal(new[] { "None", "Stretch", "Fit", "Fill" }, set.Props[0].Items);
        Assert.Equal("3", set.Props[0].Default!.ToJsonString());
        Assert.Equal("None: actual size. Stretch: fill the screen, ignoring shape. Fit: whole picture, bars if needed. Fill: cover the screen, cropping the edges.", set.Props[0].Help);
        Assert.Equal(new[] { "speed 0.25..5 by 0.01 from 1", "saturation -100..100 by 1 from 0", "hue -100..100 by 1 from 0", "brightness -100..100 by 1 from 0", "contrast -100..100 by 1 from 0" },
            WallpaperProps.For(Item("video"), "").Props.Where(p => p.Type == "slider").Select(p => FormattableString.Invariant($"{p.Name} {p.Min}..{p.Max} by {p.Step} from {p.Default}")));
    }

    [Fact]
    public void A_web_page_lists_its_own_and_is_told_the_settings_only()
    {
        var (k, dir) = Folder();
        using var _ = k;
        var set = WallpaperProps.For(Item("web", new JsonObject { ["size"] = 7 }), dir);
        Assert.Equal("", set.Reason);
        Assert.Equal(new[] { "size", "on", "mode", "tint", "img", "say", "go", "head", "odd" }, set.Props.Select(p => p.Name));
        Assert.Equal(new[] { "size=7", "on=true", "mode=0", "tint=\"#112233\"", "img=\"pics/a.png\"", "say=\"hi\"", "odd=1" },
            WallpaperProps.Sendable(set).Select(v => v.Key + "=" + v.Value!.ToJsonString()));
    }

    [Fact]
    public void A_damaged_properties_file_is_said_and_a_missing_one_is_simply_none()
    {
        var (k, dir) = Folder("{ nope");
        using var _ = k;
        Assert.StartsWith("its LivelyProperties.json could not be read: it is not valid JSON", WallpaperProps.For(Item("web"), dir).Reason);
        File.Delete(Path.Combine(dir, "LivelyProperties.json"));
        var none = WallpaperProps.For(Item("web"), dir);
        Assert.Equal(("", 0), (none.Reason, none.Props.Count));
    }

    [Theory]
    [InlineData("size", "99", "10")]
    [InlineData("size", "-3", "1")]
    [InlineData("size", "\"4.5\"", "4.5")]
    [InlineData("on", "0", "false")]
    [InlineData("on", "\"x\"", "true")]
    [InlineData("on", "null", "false")]
    [InlineData("mode", "2", "2")]
    [InlineData("mode", "1.6", "2")]
    [InlineData("mode", "-0.4", "0")]
    [InlineData("tint", "\"#AABBCC80\"", "\"#AABBCC80\"")]
    [InlineData("img", "\"b.jpg\"", "\"b.jpg\"")]
    [InlineData("say", "12", "\"12\"")]
    [InlineData("go", "null", "true")]
    public void A_value_that_fits_is_taken(string name, string given, string kept)
    {
        var (k, dir) = Folder();
        using var _ = k;
        var p = WallpaperProps.For(Item("web"), dir).Props.First(x => x.Name == name);
        var (v, no) = WallpaperProps.Coerce(p, JsonNode.Parse(given), dir);
        Assert.Null(no);
        Assert.Equal(kept, v!.ToJsonString());
    }

    [Theory]
    [InlineData("size", "\"big\"", "\"Size\" needs a number")]
    [InlineData("size", "{}", "\"Size\" needs a number")]
    [InlineData("mode", "3", "\"Mode\" has no choice number 3")]
    [InlineData("mode", "-1", "\"Mode\" has no choice number -1")]
    [InlineData("tint", "\"red\"", "\"red\" is not a colour like #1a2b3c")]
    [InlineData("tint", "\"#112233\\n\"", "\"#112233\n\" is not a colour like #1a2b3c")]
    [InlineData("img", "\"c.txt\"", "\"c.txt\" is not in the wallpaper's pics folder")]
    [InlineData("img", "\"../a.png\"", "\"../a.png\" is not in the wallpaper's pics folder")]
    [InlineData("odd", "1", "Mantle does not know how to set a \"matrix\" property")]
    public void A_value_that_does_not_fit_is_refused_in_words(string name, string given, string why)
    {
        var (k, dir) = Folder();
        using var _ = k;
        var p = WallpaperProps.For(Item("web"), dir).Props.First(x => x.Name == name);
        Assert.Equal((null, why), WallpaperProps.Coerce(p, JsonNode.Parse(given), dir));
    }

    [Fact]
    public void A_folder_choice_offers_its_own_kind_by_name_and_never_a_folder_outside()
    {
        var (k, dir) = Folder();
        using var _ = k;
        var p = WallpaperProps.For(Item("web"), dir).Props.First(x => x.Name == "img");
        Assert.Equal(new[] { "a.png", "b.jpg" }, WallpaperProps.FolderOptions(dir, p));
        Assert.Equal(3, WallpaperProps.FolderOptions(dir, p with { Filter = "*.*" }).Count);
        Assert.Empty(WallpaperProps.FolderOptions(dir, p with { Folder = "../" }));
        Assert.Empty(WallpaperProps.FolderOptions(dir, p with { Folder = "none" }));
        var text = WallpaperProps.For(Item("web"), dir).Props.First(x => x.Name == "say");
        Assert.Equal(2000, ((string)WallpaperProps.Coerce(text, new string('x', 3000), dir).Value!).Length);
    }

    [Fact]
    public void What_the_values_mean_for_the_drawing()
    {
        Assert.Equal(WallpaperLook.Plain, WallpaperProps.LookFor("video", new JsonObject()));
        Assert.False(WallpaperLook.Plain.HasFilter);
        var l = WallpaperProps.LookFor("video", new JsonObject { ["speed"] = 9, ["scaler"] = 2, ["saturation"] = 50, ["hue"] = 100, ["brightness"] = -100, ["contrast"] = -250 });
        Assert.Equal(new WallpaperLook("contain", 1.5, 180, 0, 0, 5), l);
        Assert.True(l.HasFilter);
        Assert.Equal(new[] { "none", "fill", "contain", "cover", "cover" }, new[] { 0, 1, 2, 3, 9 }.Select(n => WallpaperProps.LookFor("picture", new JsonObject { ["scaler"] = n, ["hue"] = 50 }).Fit));
        Assert.Equal(1, WallpaperProps.LookFor("video", new JsonObject { ["speed"] = "fast" }).Rate);
    }
}
