using System;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features;
using Mantle.Core.Features.Files;
using Xunit;

namespace Mantle.Core.Tests.Files;

/// <summary>What a file operation may be asked to do, and what takes it back: no disk, no helper.</summary>
public class FilesOpsTests
{
    static JsonElement J(string json) => FeatureOptions.Parse(json);
    static string? Why(string json) => FilesOps.Clean(J(json)).Why;
    static FilesSpec Ok(string json) { var (s, why) = FilesOps.Clean(J(json)); Assert.True(s != null, why); return s!; }
    static FilesOps.Result R(string? src, string? dst, bool ok = true, bool skipped = false, string? key = null) => new(src, dst, ok, skipped, key);

    [Theory]
    [InlineData("""{"op":"format","items":["C:\\a"]}""", "unknown file operation")]
    [InlineData("""{"items":["C:\\a"]}""", "unknown file operation")]
    [InlineData("""{"op":"copy","items":["C:\\a"],"dest":"D:\\","conflict":"overwrite"}""", "that is not a choice for a name clash (replace, keep both, skip or ask)")]
    [InlineData("""{"op":"copy","items":["C:\\a"],"dest":"D:\\","conflict":1}""", "that is not a choice for a name clash (replace, keep both, skip or ask)")]
    [InlineData("""{"op":"copy","items":[],"dest":"D:\\"}""", "nothing selected")]
    [InlineData("""{"op":"copy","dest":"D:\\"}""", "nothing selected")]
    [InlineData("""{"op":"copy","items":["C:\\a"]}""", "a copy or move needs a folder to go to")]
    [InlineData("""{"op":"move","items":["a.txt"],"dest":"D:\\"}""", FilesOps.NotPath)]
    [InlineData("""{"op":"move","items":[5],"dest":"D:\\"}""", FilesOps.NotPath)]
    [InlineData("""{"op":"move","items":["C:\\a"],"dest":"shell:Desktop"}""", FilesOps.BadDest)]
    [InlineData("""{"op":"rename","items":["C:\\a","C:\\b"],"name":"c"}""", "rename one item at a time, or give each item its own new name")]
    [InlineData("""{"op":"rename","items":["C:\\a"]}""", "rename one item at a time, or give each item its own new name")]
    [InlineData("""{"op":"newfolder","name":"x"}""", "a new item needs a folder to go in")]
    [InlineData("""{"op":"newfile","dest":"C:\\"}""", "a name cannot be empty")]
    [InlineData("""{"op":"newfolder","dest":"C:\\","name":7}""", "a name must be text")]
    [InlineData("""{"op":"restore"}""", "no Recycle Bin items given")]
    [InlineData("""{"op":"restore","keys":[""]}""", "those Recycle Bin items are not valid; press F5 and try again")]
    public void A_request_that_makes_no_sense_is_refused_in_words(string json, string why) => Assert.Equal(why, Why(json));

    [Theory]
    [InlineData("delete")]
    [InlineData("purge")]
    public void A_permanent_delete_needs_the_confirm(string op)
    {
        string what = op == "purge" ? "\"keys\":[\"k\"]" : "\"items\":[\"C:\\\\a\"]";
        foreach (string confirm in new[] { "", ",\"confirmed\":false", ",\"confirmed\":\"yes\"", ",\"confirmed\":1" })
            Assert.Equal(FilesOps.NeedsConfirm, Why($"{{\"op\":\"{op}\",{what}{confirm}}}"));
        Assert.True(Ok($"{{\"op\":\"{op}\",{what},\"confirmed\":true}}").Confirmed);
        // the Recycle Bin asks nothing
        Assert.Equal("recycle", Ok("""{"op":"recycle","items":["C:\\a"]}""").Op);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData("con")]
    [InlineData("nul.txt")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("..")]
    [InlineData("")]
    public void A_name_Windows_would_change_or_refuse_is_refused_before_it_is_sent(string name)
    {
        string n = "\"" + JsonEncodedText.Encode(name) + "\"";
        Assert.NotNull(Why($"{{\"op\":\"newfile\",\"dest\":\"C:\\\\\",\"name\":{n}}}"));
        Assert.NotNull(Why($"{{\"op\":\"rename\",\"items\":[\"C:\\\\x\"],\"name\":{n}}}"));
        Assert.NotNull(Why($"{{\"op\":\"rename\",\"items\":[{{\"src\":\"C:\\\\x\",\"name\":{n}}},{{\"src\":\"C:\\\\y\",\"name\":\"ok\"}}]}}"));
    }

    /// Windows drops a trailing dot or space when it opens a path, so an operation on "note." would act on "note".
    [Theory]
    [InlineData(@"C:\\a\\note.")]
    [InlineData(@"C:\\a\\note ")]
    [InlineData(@"C:\\dir.\\note")]
    [InlineData(@"C:\\dir \\note")]
    public void A_path_that_would_slip_to_another_file_is_never_acted_on(string p)
    {
        foreach (string op in new[] { "recycle", "copy", "move" }) Assert.Equal(FilesOps.SlipWords, Why($"{{\"op\":\"{op}\",\"items\":[\"{p}\"],\"dest\":\"D:\\\\\"}}"));
        Assert.Equal(FilesOps.SlipWords, Why($"{{\"op\":\"delete\",\"items\":[\"{p}\"],\"confirmed\":true}}"));
        Assert.Equal(FilesOps.SlipWords, Why($"{{\"op\":\"copy\",\"items\":[\"C:\\\\x\"],\"dest\":\"{p}\"}}"));
    }

    [Fact]
    public void A_folder_never_goes_into_itself_or_below()
    {
        foreach (string op in new[] { "copy", "move" })
            foreach (string dest in new[] { @"C:\\a", @"c:\\A\\", @"C:\\a\\b\\c", @"C:\\a\\x\\..\\b" })
                foreach (string conflict in new[] { "ask", "replace", "keepboth", "skip" })
                    Assert.Equal(FilesOps.IntoItself, Why($"{{\"op\":\"{op}\",\"items\":[\"C:\\\\z\",\"C:\\\\a\"],\"dest\":\"{dest}\",\"conflict\":\"{conflict}\"}}"));
        Assert.Equal(@"C:\ab", Ok("""{"op":"copy","items":["C:\\a"],"dest":"C:\\ab"}""").Dest);
    }

    [Fact]
    public void Replace_never_lets_one_picked_item_take_anothers_place()
    {
        const string two = """{"op":"copy","items":["C:\\one\\a.txt","C:\\two\\A.TXT"],"dest":"D:\\","conflict":"$"}""";
        Assert.Equal(FilesOps.SameNames, Why(two.Replace("$", "replace")));
        Assert.Equal(FilesOps.SameNames, Why(two.Replace("$", "skip")));
        Ok(two.Replace("$", "keepboth"));
        Ok(two.Replace("$", "ask"));
        // C:\a\b\a to C:\, replacing C:\a: the folder it is in
        Assert.Equal(FilesOps.OwnParent, Why("""{"op":"move","items":["C:\\a\\b\\a"],"dest":"C:\\","conflict":"replace"}"""));
        Assert.Equal("two items would get the same name", Why("""{"op":"rename","items":[{"src":"C:\\a","name":"x"},{"src":"C:\\b","name":"X"}]}"""));
        Ok("""{"op":"rename","items":[{"src":"C:\\a\\1","name":"x"},{"src":"C:\\b\\1","name":"x"}]}""");
    }

    [Fact]
    public void A_whole_drive_is_never_deleted()
    {
        Assert.Equal("a whole drive cannot be deleted", Why("""{"op":"recycle","items":["C:\\x","D:\\"]}"""));
        Assert.Equal("a whole drive cannot be deleted", Why("""{"op":"delete","items":["D:"],"confirmed":true}""") ?? "");
    }

    [Fact]
    public void An_item_asked_to_replace_itself_is_left_alone()
    {
        var move = Ok("""{"op":"move","items":["C:\\a\\x","C:\\b\\y"],"dest":"C:\\A","conflict":"replace"}""");
        Assert.Equal(new[] { @"C:\b\y" }, FilesOps.WithoutSelves(move).Items.Select(i => i.Src));
        var copy = Ok("""{"op":"copy","items":["C:\\a\\x"],"dest":"C:\\a","conflict":"replace"}""");
        Assert.Empty(FilesOps.WithoutSelves(copy).Items);
        Assert.Single(FilesOps.WithoutSelves(copy with { Conflict = "keepboth" }).Items);     // Ctrl+C, Ctrl+V in one folder makes a second one
    }

    [Fact]
    public void Undo_takes_back_only_what_worked()
    {
        var all = new[] { R(@"C:\a", @"D:\a"), R(@"C:\b", null, ok: false), R(@"C:\c", @"D:\c", ok: false, skipped: true) };
        var copy = FilesOps.Inverse("copy", all)!.Value;
        Assert.Equal(("recycle", 1, @"D:\a"), (copy.Spec.Op, copy.Count, copy.Spec.Items.Single().Src));      // never a permanent delete
        var move = FilesOps.Inverse("move", all)!.Value.Spec;
        Assert.Equal(new FilesItem(@"D:\a", @"C:\", "a"), move.Items.Single());
        Assert.Equal("ask", move.Conflict);                                                                    // something new at the old place is asked about
        var ren = FilesOps.Inverse("rename", new[] { R(@"C:\old", @"C:\new") })!.Value.Spec;
        Assert.Equal((@"C:\new", "old"), (ren.Items.Single().Src, ren.Name));
        var many = FilesOps.Inverse("rename", new[] { R(@"C:\1", @"C:\x1"), R(@"C:\2", @"C:\x2") })!.Value.Spec;
        Assert.Equal(new[] { new FilesItem(@"C:\x1", null, "1"), new FilesItem(@"C:\x2", null, "2") }, many.Items);
        var bin = FilesOps.Inverse("recycle", new[] { R(@"C:\a", null, key: "K1"), R(@"C:\b", null), R(@"C:\c", null, ok: false, key: "K3") })!.Value;
        Assert.Equal(("restore", "K1"), (bin.Spec.Op, bin.Spec.Keys.Single()));
        foreach (string op in new[] { "newfolder", "newfile", "restore", "zip", "unzip" })
            Assert.Equal("recycle", FilesOps.Inverse(op, new[] { R(null, @"D:\n") })!.Value.Spec.Op);
        foreach (string op in new[] { "delete", "purge", "empty" }) Assert.Null(FilesOps.Inverse(op, all));
        Assert.Null(FilesOps.Inverse("copy", all.Skip(1)));
    }

    [Fact]
    public void Undo_leaves_out_what_was_there_before()
    {
        var all = new[] { R(@"C:\a", @"D:\a"), R(@"C:\b", @"D:\b") };
        foreach (string op in new[] { "copy", "move" })
            Assert.Equal(@"D:\b", FilesOps.Inverse(op, all, d => d == @"D:\a")!.Value.Spec.Items.Single().Src);
        Assert.Null(FilesOps.Inverse("copy", all, _ => true));
    }

    [Fact]
    public void Every_undo_passes_the_same_rules_as_a_request()
    {
        var all = new[] { R(@"C:\x\a", @"D:\y\a", key: "k"), R(@"C:\x\b", @"D:\y\b", key: "l") };
        foreach (string op in new[] { "copy", "move", "rename", "recycle", "restore", "newfile", "newfolder" })
            Assert.Null(FilesOps.Check(FilesOps.Inverse(op, all)!.Value.Spec));
    }

    [Fact]
    public void The_guard_is_shown_every_path_an_operation_reaches()
    {
        Assert.Equal(new[] { @"D:\d", @"C:\a", @"D:\d\a" }, FilesOps.Touched(Ok("""{"op":"copy","items":["C:\\a"],"dest":"D:\\d"}""")));
        Assert.Equal(new[] { @"C:\q\a", @"C:\q\b" }, FilesOps.Touched(Ok("""{"op":"rename","items":["C:\\q\\a"],"name":"b"}""")));
        Assert.Equal(new[] { @"C:\q", @"C:\q\n" }, FilesOps.Touched(Ok("""{"op":"newfile","dest":"C:\\q","name":"n"}""")));
        var back = FilesOps.Inverse("move", new[] { R(@"C:\s\a", @"D:\d\a (2)") })!.Value.Spec;
        Assert.Equal(new[] { @"D:\d\a (2)", @"C:\s", @"C:\s\a" }, FilesOps.Touched(back));
    }

    [Fact]
    public void The_helpers_skipped_words_are_read_as_skipped()
    {
        var r = FilesOps.Results(J("""{"results":[{"src":"C:\\a","ok":false,"why":"skipped: already exists"},{"src":"C:\\b","ok":false,"why":"skipped"},{"src":"C:\\c","ok":false,"why":"access denied"},{"src":"C:\\d","ok":true}]}"""));
        Assert.Equal(new[] { true, true, false, false }, r.Select(x => x.Skipped));
    }

    [Fact]
    public void Drives_and_shares()
    {
        Assert.Equal(FilesOps.Volume(@"C:\a"), FilesOps.Volume(@"c:\b\c"));
        Assert.NotEqual(FilesOps.Volume(@"C:\a"), FilesOps.Volume(@"D:\a"));
        Assert.Equal(FilesOps.Volume(@"\\srv\share\a"), FilesOps.Volume(@"\\SRV\Share"));
        Assert.NotEqual(FilesOps.Volume(@"\\srv\one\a"), FilesOps.Volume(@"\\srv\two\a"));
    }
}
