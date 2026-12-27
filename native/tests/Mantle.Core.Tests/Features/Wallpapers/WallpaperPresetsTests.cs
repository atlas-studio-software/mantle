using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

public class WallpaperPresetsTests
{
    static readonly WallpaperPresets Real = WallpaperPresets.Load(Path.Combine(WallKit.RepoRoot(), "assets", "backgrounds"));

    /// The catalogue Mantle ships: every photo is there, with a credit, a page and a small picture.
    [Fact]
    public void The_real_catalogue_is_whole()
    {
        Assert.True(Real.Ok, Real.Reason);
        Assert.Equal("", Real.Note);
        Assert.Equal(23, Real.Items.Count);
        Assert.Equal("built-in wallpapers: 23", Real.StartLine());
        Assert.Equal(("builtin:stone", "Stone summit", "Mountains"), (Real.Items[0].Id, Real.Items[0].Title, Real.Items[0].Category));
        Assert.Equal(Real.Items.Count, Real.Items.Select(i => i.Id).Distinct().Count());
        Assert.All(Real.Items, p => {
            Assert.True(WallpaperPresets.Health(p).Ok, p.Id);
            Assert.Equal((p.Thumb, ""), WallpaperPresets.Thumb(p));
            Assert.NotEqual("", p.Credit);
            Assert.StartsWith("https://", p.CreditUrl);
            Assert.Equal(p, Real.Find(p.Id));
            // Never the id of one of his: that would name a folder.
            Assert.False(WallpaperIds.Safe(p.Id));
        });
        Assert.All(Real.Categories, c => Assert.Contains(Real.Items, i => i.Category == c));
    }

    [Fact]
    public void One_that_is_gone_keeps_a_name_and_says_so()
    {
        var p = Real.Find("builtin:old-forest_2")!;
        Assert.Equal("Old forest 2", p.Title);
        Assert.Equal("it is no longer one of Mantle's built-in wallpapers. Pick another one", WallpaperPresets.Health(p).Reason);
        Assert.Null(Real.Find("m123"));
        Assert.Null(Real.Find("builtin:../x"));
        Assert.Null(Real.Find(null));
    }

    [Fact]
    public void Shuffle_never_gives_the_same_one_and_stays_in_its_category()
    {
        for (double r = 0; r < 1; r += 0.05) Assert.NotEqual("builtin:stone", Real.Shuffle(null, "builtin:stone", r).Pick!.Id);
        for (double r = 0; r <= 1; r += 0.1) Assert.Equal("Mountains", Real.Shuffle("Mountains", null, r).Pick!.Category);
        Assert.Equal("there is no built-in category \"Nope\"", Real.Shuffle("Nope", null, 0).Reason);
        Assert.NotNull(Real.Shuffle("All", null, 0.999).Pick);
    }

    [Fact]
    public void Damaged_lines_and_photos_are_said()
    {
        using var k = new WallKit();
        string dir = k.Dir.File("bg");
        Assert.Equal("the list of built-in wallpapers (catalog.json) is missing from this copy of Mantle", WallpaperPresets.Load(dir).Reason);
        k.Dir.Write(@"bg\catalog.json", "{}");
        Assert.Equal("the list of built-in wallpapers is damaged: it is not a list", WallpaperPresets.Load(dir).Reason);
        k.Dir.Write(@"bg\catalog.json", "[");
        Assert.StartsWith("the list of built-in wallpapers could not be read (it is not valid JSON", WallpaperPresets.Load(dir).Reason);
        k.Dir.Write(@"bg\catalog.json", "[{\"file\":\"../x.jpg\"}]");
        var none = WallpaperPresets.Load(dir);
        Assert.Equal((false, "the list of built-in wallpapers has no usable photos in it"), (none.Ok, none.Reason));
        Assert.Equal("Mantle's built-in wallpapers cannot be read: " + none.Reason, WallpaperPresets.Health(none.Find("builtin:one")!).Reason);

        k.Put(@"bg\one.jpg"); k.Put(@"bg\empty.jpg", Array.Empty<byte>());
        k.Dir.Write(@"bg\catalog.json", "[{\"file\":\"one.jpg\",\"url\":\"http://plain.test\"},{\"file\":\"ONE.jpg\"},{\"file\":\"empty.jpg\"},{\"file\":\"gone.jpg\"},7]");
        var p = WallpaperPresets.Load(dir);
        Assert.Equal("In the list of built-in wallpapers, 1 line was damaged and left out and 1 photo was listed twice and shown once.", p.Note);
        Assert.Equal(("one", "Other", "", ""), (p.Items[0].Title, p.Items[0].Category, p.Items[0].Credit, p.Items[0].CreditUrl));
        Assert.Equal((p.Items[0].File, "Its small preview is missing, so the full photo is shown instead."), WallpaperPresets.Thumb(p.Items[0]));
        Assert.Equal("its photo \"empty.jpg\" is empty", WallpaperPresets.Health(p.Items[1]).Reason);
        Assert.Equal("its photo \"gone.jpg\" is missing from Mantle's built-in wallpapers folder", WallpaperPresets.Health(p.Items[2]).Reason);
        Assert.Equal("built-in wallpapers: 3 (2 unusable)", p.StartLine());
        Assert.Equal("builtin:one", p.Shuffle(null, "builtin:one", 0.9).Pick!.Id);   // the only usable one
        File.Delete(p.Items[0].File);
        Assert.Equal("none of the built-in photos can be used right now", p.Shuffle(null, null, 0).Reason);
    }
}
