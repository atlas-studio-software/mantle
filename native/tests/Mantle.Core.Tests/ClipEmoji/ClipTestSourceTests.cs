using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Clipboard;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.ClipEmoji;

// lane test-clip: MANTLE_TEST_CLIP=<a JSON file> makes that file the clipboard history in a --test run ONLY, behind the
// same clip.* calls the sidecar history answers. The fake sidecar rig and a temp file each test writes and deletes
// itself; no real clipboard, no real sidecar. The environment is handed in (Host.Env), never the process's.
public class ClipTestSourceTests
{
    const string Var = "MANTLE_TEST_CLIP";
    const string Seeded = "seeded words 7c2";
    // clip.list's item shape (sidecar/ClipHistory.cs ItemObj): text, image and files
    const string Three = "[" +
        "{\"id\":\"c3\",\"kind\":\"text\",\"ts\":1764800000000,\"pinned\":true,\"bytes\":32,\"rich\":false,\"chars\":16,\"lines\":1,\"text\":\"" + Seeded + "\"}," +
        "{\"id\":\"c2\",\"kind\":\"image\",\"ts\":1764790000000,\"pinned\":false,\"bytes\":4096,\"rich\":false,\"w\":64,\"h\":48,\"thumb\":\"data:image/png;base64,iVBORw0KGgo=\"}," +
        "{\"id\":\"c1\",\"kind\":\"files\",\"ts\":1764780000000,\"pinned\":false,\"bytes\":0,\"rich\":false,\"files\":[{\"name\":\"notes.txt\",\"path\":\"T:\\\\scratch\\\\notes.txt\"}],\"fileCount\":1}" +
        "]";
    // the fake sidecar's own history (outside --test): two text items, none of them the file's
    const string SidecarList = "{\"ok\":true,\"count\":2,\"pinned\":0,\"items\":[{\"id\":\"c2\",\"kind\":\"text\",\"text\":\"sidecar words\",\"pinned\":false}," +
                               "{\"id\":\"c1\",\"kind\":\"text\",\"text\":\"older sidecar words\",\"pinned\":false}]}";

    /// A temp file this test writes, and deletes when done.
    sealed class TempClip : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mantle-testclip-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".json");
        public TempClip(string json) { File.WriteAllText(Path, json); }
        public void Dispose() { try { File.Delete(Path); } catch (IOException) { } }
    }

    static void T(Func<Rig, Task> body, bool test = true) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    static FeatureDescriptor D(Rig r, string? clipFile) =>
        FeatureDescriptor.Of(typeof(ClipboardFeature).GetCustomAttribute<FeatureAttribute>()!,
            () => new ClipboardFeature(new ClipboardFeature.Host(() => new ClipPinsChoice(null, "test: no pins file"), new HostClock(r.Time), false,
                name => name == Var ? clipFile : null)));

    static async Task Settle(Rig r, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
    }

    static int ClipCalls(Rig r) => r.Platform.Calls.Count(c => c.Verb.StartsWith("clip.", StringComparison.Ordinal));
    static int Said(Rig r, string part) => r.Lines.Count(l => l.Contains(part, StringComparison.Ordinal));
    static int Sent(Rig r, string ev) => r.Events.Published.Count(p => p.Name == ev);
    static JsonElement LastOf(Rig r, string ev) => (JsonElement)r.Events.Published.Last(p => p.Name == ev).Payload!;
    static bool Piece(Rig r, Func<Mantle.Core.State.FeaturePiece, bool> test) => r.Hub.Current.Features.TryGetValue("clipboard", out var p) && test(p);
    static string Why(Rig r) => r.Hub.Current.Features.TryGetValue("clipboard", out var p) ? p.Reason : "(no piece)";

    /// The sidecar is up but answers NO clip.* verb: only the test file can make the history work.
    static async Task Up(Rig r, string? clipFile)
    {
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Host.Load(new[] { D(r, clipFile) });
        await r.Host.Installed;
        var ready = await r.Bus.CallAsync("clipboard.ready");
        Assert.True(ready.Ok, ready.Error);
        await Settle(r, () => Piece(r, p => p.Ok));
    }

    static void WinV(Rig r) => r.Platform.Raise("chord", "{\"chord\":\"Win+V\"}");

    [Fact]
    public void A_test_run_with_MANTLE_TEST_CLIP_lists_the_files_items_and_never_calls_the_sidecar_history() => T(async r =>
    {
        using var f = new TempClip(Three);
        await Up(r, f.Path);
        Assert.True(Piece(r, p => p.Ok), "the feature is healthy on the test file; it says: " + Why(r));

        WinV(r);
        await Settle(r, () => Sent(r, ClipboardFeature.ShowEvent) == 1);
        Assert.Equal(1, Sent(r, ClipboardFeature.ShowEvent));
        var show = LastOf(r, ClipboardFeature.ShowEvent);
        var list = show.GetProperty("list");
        Assert.Equal(3, list.GetProperty("count").GetInt32());
        Assert.Equal(1, list.GetProperty("pinned").GetInt32());
        var items = list.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "c3", "c2", "c1" }, items.Select(i => i.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(new[] { "text", "image", "files" }, items.Select(i => i.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal(64, items[1].GetProperty("w").GetInt32());
        Assert.Equal("notes.txt", items[2].GetProperty("files")[0].GetProperty("name").GetString());
        Assert.Equal(1, items[2].GetProperty("fileCount").GetInt32());
        // clip.arm answers ok with no window, so a paste stays a dry run with nothing to aim at
        var arm = show.GetProperty("arm");
        Assert.Equal("0", arm.GetProperty("hwnd").GetString());
        Assert.Equal(JsonValueKind.Null, arm.GetProperty("caret").ValueKind);
        Assert.False(show.TryGetProperty("error", out _));
        Assert.Equal(0, ClipCalls(r));
    });

    [Fact]
    public void An_empty_array_is_an_empty_history_and_the_feature_is_healthy() => T(async r =>
    {
        using var f = new TempClip("[]");
        await Up(r, f.Path);
        Assert.True(Piece(r, p => p.Ok), "an empty test file is a healthy, empty history; it says: " + Why(r));

        WinV(r);
        await Settle(r, () => Sent(r, ClipboardFeature.ShowEvent) == 1);
        Assert.Equal(1, Sent(r, ClipboardFeature.ShowEvent));
        var list = LastOf(r, ClipboardFeature.ShowEvent).GetProperty("list");
        Assert.Equal(0, list.GetProperty("count").GetInt32());
        Assert.Empty(list.GetProperty("items").EnumerateArray());
        Assert.Equal(0, ClipCalls(r));
    });

    // the CEO's condition: a normal start never reads the file, even when the variable is set
    [Fact]
    public void MANTLE_TEST_CLIP_is_ignored_outside_test_and_says_so_once() => T(async r =>
    {
        using var f = new TempClip(Three);
        r.Platform.Answer("clip.start", "{\"ok\":true,\"mode\":\"history\",\"count\":2,\"pinned\":0}");
        r.Platform.Answer("clip.list", SidecarList);
        await Up(r, f.Path);
        Assert.True(Piece(r, p => p.Ok), "the real history starts; it says: " + Why(r));

        // the real source is used: the sidecar is started, listening
        var starts = r.Platform.Calls.Where(c => c.Verb == "clip.start").ToArray();
        Assert.Single(starts);
        Assert.Contains("\"listen\":true", starts[0].ArgsJson, StringComparison.Ordinal);

        // and the list is the sidecar's: no item of the file is in it
        var listed = await r.Bus.CallAsync("clipboard.list");
        Assert.True(listed.Ok, listed.Error);
        Assert.Equal(2, listed.Result.GetProperty("count").GetInt32());
        var items = listed.Result.GetProperty("items").EnumerateArray().ToArray();
        Assert.DoesNotContain(items, i => i.GetProperty("id").GetString() == "c3");
        Assert.DoesNotContain(items, i => i.GetProperty("kind").GetString() != "text");
        Assert.DoesNotContain(items, i => i.TryGetProperty("text", out var t) && t.GetString() == Seeded);

        // said once, in words, without the file's path
        Assert.Equal(1, Said(r, Var + " is ignored outside --test"));
        Assert.DoesNotContain(r.Lines, l => l.Contains(f.Path, StringComparison.OrdinalIgnoreCase));
    }, test: false);

    [Fact]
    public void A_paste_from_the_test_file_is_a_dry_run_and_the_file_is_never_written() => T(async r =>
    {
        using var f = new TempClip(Three);
        byte[] before = File.ReadAllBytes(f.Path);
        DateTime written = File.GetLastWriteTimeUtc(f.Path);
        await Up(r, f.Path);
        Assert.True(Piece(r, p => p.Ok), "the feature is healthy on the test file; it says: " + Why(r));

        WinV(r);
        await Settle(r, () => Sent(r, ClipboardFeature.ShowEvent) == 1);
        var res = await r.Bus.CallAsync("clipboard.paste", new JsonObject { ["item"] = "c3" });
        Assert.True(res.Ok, res.Error);
        Assert.True(res.Result.GetProperty("dryRun").GetBoolean());
        Assert.Equal("paste", LastOf(r, ClipboardFeature.HideEvent).GetProperty("why").GetString());

        // slice 1 has no pin, delete or clear on the test file: refused, never passed to the sidecar
        var pin = await r.Bus.CallAsync("clipboard.pin", new JsonObject { ["item"] = "c2", ["pinned"] = true });
        Assert.False(pin.Ok);
        Assert.Equal("not in the test source", pin.Error);
        var delete = await r.Bus.CallAsync("clipboard.delete", new JsonObject { ["item"] = "c2" });
        Assert.False(delete.Ok);
        Assert.Equal("not in the test source", delete.Error);
        // clear is the one that could wipe a real history
        var clear = await r.Bus.CallAsync("clipboard.clear");
        Assert.False(clear.Ok);
        Assert.Equal("not in the test source", clear.Error);

        Assert.Equal(0, ClipCalls(r));
        Assert.Equal(before, File.ReadAllBytes(f.Path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(f.Path));
    });

    [Fact]
    public void A_test_file_that_is_not_a_list_of_items_makes_the_feature_unhealthy_with_the_reason() => T(async r =>
    {
        using var f = new TempClip("{}");
        await Up(r, f.Path);
        await Settle(r, () => Piece(r, p => !p.Ok && p.Reason != ClipboardFeature.NoPanel));
        Assert.Equal("clipboard history could not start: the MANTLE_TEST_CLIP file is not a list of clipboard items", Why(r));
        Assert.Equal(0, ClipCalls(r));
        Assert.DoesNotContain(r.Lines, l => l.Contains(f.Path, StringComparison.OrdinalIgnoreCase));
    });

    // lane n-launcher-clip: an object file lets a UI test press every control, on this run's memory only
    [Fact]
    public void An_object_file_takes_pin_delete_and_clear_in_memory_and_is_never_written() => T(async r =>
    {
        using var f = new TempClip("{\"items\":" + Three + "}");
        byte[] before = File.ReadAllBytes(f.Path);
        await Up(r, f.Path);
        Assert.True(Piece(r, p => p.Ok), Why(r));

        var pin = await r.Bus.CallAsync("clipboard.pin", new JsonObject { ["item"] = "c1", ["pinned"] = true });
        Assert.True(pin.Ok, pin.Error);
        Assert.Equal(2, pin.Result.GetProperty("pinned").GetInt32());
        var delete = await r.Bus.CallAsync("clipboard.delete", new JsonObject { ["item"] = "c3" });
        Assert.True(delete.Ok, delete.Error);
        Assert.Equal(2, delete.Result.GetProperty("count").GetInt32());
        var again = await r.Bus.CallAsync("clipboard.delete", new JsonObject { ["item"] = "c3" });
        Assert.Equal("that item is no longer in the clipboard history", again.Error);
        var clear = await r.Bus.CallAsync("clipboard.clear");
        Assert.True(clear.Ok, clear.Error);
        Assert.Equal(new[] { "c1" }, clear.Result.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!).ToArray());

        Assert.Equal(0, ClipCalls(r));
        Assert.Equal(before, File.ReadAllBytes(f.Path));
    });

    [Fact]
    public void An_object_file_can_say_the_status_the_arm_and_a_refusal() => T(async r =>
    {
        using var f = new TempClip("{\"items\":[],\"status\":{\"pinsError\":\"made up\"},\"arm\":{\"elevated\":true},\"fail\":{\"clip.clear\":\"made-up refusal\"}}");
        await Up(r, f.Path);
        WinV(r);
        await Settle(r, () => Sent(r, ClipboardFeature.ShowEvent) == 1);
        var show = LastOf(r, ClipboardFeature.ShowEvent);
        Assert.Equal("made up", show.GetProperty("list").GetProperty("pinsError").GetString());
        Assert.True(show.GetProperty("arm").GetProperty("elevated").GetBoolean());
        Assert.Equal("0", show.GetProperty("arm").GetProperty("hwnd").GetString());
        Assert.Equal("made-up refusal", (await r.Bus.CallAsync("clipboard.clear")).Error);
    });

    // THE PRIVACY RULE: whatever is copied, and whatever is done with it, the words never reach the log or a notice
    [Fact]
    public void Copied_words_never_reach_the_log_a_notice_or_an_error() => T(async r =>
    {
        using var f = new TempClip("{\"items\":" + Three + ",\"fail\":{\"clip.paste\":\"made-up refusal\"}}");
        await Up(r, f.Path);
        WinV(r);
        await Settle(r, () => Sent(r, ClipboardFeature.ShowEvent) == 1);
        Assert.Contains(Seeded, LastOf(r, ClipboardFeature.ShowEvent).GetRawText(), StringComparison.Ordinal);   // the marker is really there
        var paste = await r.Bus.CallAsync("clipboard.paste", new JsonObject { ["item"] = "c3" });
        Assert.Equal("made-up refusal", paste.Error);
        await r.Bus.CallAsync("clipboard.pin", new JsonObject { ["item"] = "c3", ["pinned"] = false });
        await r.Bus.CallAsync("clipboard.delete", new JsonObject { ["item"] = "c3" });
        var gone = await r.Bus.CallAsync("clipboard.pin", new JsonObject { ["item"] = "c3", ["pinned"] = true });
        Assert.False(gone.Ok);
        await r.Bus.CallAsync("clipboard.clear");

        Assert.NotEmpty(r.Lines);
        Assert.DoesNotContain(r.Lines, l => l.Contains(Seeded, StringComparison.Ordinal) || l.Contains("notes.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(Seeded, LastOf(r, ClipboardFeature.NoticeEvent).GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(Seeded, paste.Error + gone.Error, StringComparison.Ordinal);
    });

    // Esc or a click away takes a notice down; its own timer then has nothing left to do
    [Fact]
    public void Closing_takes_a_notice_down_at_once_and_only_once() => T(async r =>
    {
        using var f = new TempClip("{\"items\":" + Three + ",\"fail\":{\"clip.paste\":\"made-up refusal\"}}");
        await Up(r, f.Path);
        await r.Bus.CallAsync("clipboard.paste", new JsonObject { ["item"] = "c3" });
        Assert.Equal(1, Sent(r, ClipboardFeature.NoticeEvent));
        int hides = Sent(r, ClipboardFeature.HideEvent);
        await r.Bus.CallAsync("clipboard.close");
        Assert.Equal(hides + 1, Sent(r, ClipboardFeature.HideEvent));
        r.Time.AdvanceMs(7000);
        Assert.Equal(hides + 1, Sent(r, ClipboardFeature.HideEvent));
    });
}
