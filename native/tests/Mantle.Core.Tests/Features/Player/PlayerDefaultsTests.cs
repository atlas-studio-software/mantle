using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.Player;
using Xunit;

namespace Mantle.Core.Tests;

/// <summary>"Use Mantle Player for video and music", on a registry that is a dictionary. Nothing here can reach the real one.</summary>
public class PlayerDefaultsTests
{
    readonly PlayerDefaults _d = new(@"C:\m\Mantle.exe");

    internal sealed class FakeRegistry : IPlayerRegistry
    {
        readonly SortedDictionary<string, SortedDictionary<string, string>> _k = new(StringComparer.OrdinalIgnoreCase);
        public string? RefuseAt, KeepKey;
        public bool Blind;
        public int Changes;
        public FakeRegistry() { Put(@"Software\Classes\.mp4", "", "WMP11.AssocFile.MP4"); Put(@"Software\Classes\.mp4\OpenWithProgids", "appx123", ""); Put(PlayerDefaults.Registered, "Other", "x"); }
        public void Put(string key, string name, string data)
        {
            var parts = key.Split('\\');
            for (int i = 1; i <= parts.Length; i++) _k.TryAdd(string.Join('\\', parts.Take(i)), new(StringComparer.OrdinalIgnoreCase));
            _k[key][name] = data;
        }
        void Look() { if (Blind) throw new UnauthorizedAccessException(@"HKCU\Software"); }
        public bool HasKey(string key) { Look(); return _k.ContainsKey(key); }
        public bool HasValue(string key, string? name) { Look(); return _k.TryGetValue(key, out var v) && v.ContainsKey(name ?? ""); }
        public string? Read(string key, string? name) { Look(); return _k.TryGetValue(key, out var v) && v.TryGetValue(name ?? "", out var d) ? d : null; }
        public bool IsEmpty(string key) { Look(); return !_k.Any(k => k.Key.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase) || (k.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && k.Value.Count > 0)); }
        public string? Write(RegistryWrite w) { Changes++; Assert.True(PlayerDefaults.MayWrite(w.Key, w.Name), w.Line); if (RefuseAt is { } r && w.Key.Contains(r)) return "Access is denied."; Put(w.Key, w.Name ?? "", w.Data); return null; }
        public string? DeleteValue(string key, string? name) { Changes++; Assert.True(PlayerDefaults.MayWrite(key, name), key); if (_k.TryGetValue(key, out var v)) v.Remove(name ?? ""); return null; }
        public string? DeleteKey(string key)
        {
            Changes++; Assert.True(PlayerDefaults.MayRemoveKey(key, IsEmpty(key)), key);
            if (KeepKey is { } k && key.Contains(k)) return "Access is denied.";
            foreach (string x in _k.Keys.Where(x => x.Equals(key, StringComparison.OrdinalIgnoreCase) || x.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToArray()) _k.Remove(x);
            return null;
        }
        public string Dump() => string.Join("\n", _k.Select(k => k.Key + ":" + string.Join(",", k.Value.Select(v => v.Key + "=" + v.Value)))).ToLowerInvariant();
    }

    [Fact]
    public void The_list_stays_in_its_own_keys_and_never_names_the_users_choice()
    {
        var p = _d.Plan();
        Assert.DoesNotContain(p, w => (w.Key + w.Name + w.Data).Contains("UserChoice", StringComparison.OrdinalIgnoreCase));
        Assert.All(p, w => Assert.Matches(@"^Software\\(Classes\\(MantlePlayer\.(Video|Audio)|\.\w+\\OpenWithProgids$)|Mantle\\Player\\|RegisteredApplications$)", w.Key));
        Assert.Contains(new(PlayerDefaults.Registered, "Mantle Player", PlayerDefaults.Capabilities), p);
        Assert.Contains(new(@"Software\Classes\.mp4\OpenWithProgids", "MantlePlayer.Video", "", true), p); Assert.Contains(new(@"Software\Classes\.flac\OpenWithProgids", "MantlePlayer.Audio", "", true), p);
        Assert.Equal("\"C:\\m\\Mantle.exe\" --open=player \"--play=%1\"", p.Single(w => w.Key.EndsWith(@"MantlePlayer.Video\shell\open\command")).Data);
        Assert.Equal(".aac .flac .m4a .m4v .mkv .mov .mp3 .mp4 .oga .ogg .opus .wav .weba .webm", string.Join(" ", PlayerDefaults.Types.Order(StringComparer.Ordinal))); Assert.DoesNotContain(".avi", PlayerDefaults.Types); Assert.DoesNotContain(".wmv", PlayerDefaults.Types); Assert.All(PlayerDefaults.Types, t => Assert.NotNull(PlayerFormats.KindOf("a" + t)));
    }

    [Fact]
    public void A_dry_run_lists_every_entry_and_reaches_no_registry()
    {
        var a = _d.WouldUse();
        Assert.True(a.Ok && a.DryRun); Assert.Contains("nothing was written", a.Note); Assert.Equal(_d.Plan().Count, a.Lines.Count);
        Assert.Contains(@"HKCU\Software\RegisteredApplications ""Mantle Player"" = ""Software\\Mantle\\Player\\Capabilities""", a.Lines); Assert.Contains(@"HKCU\Software\Classes\.mp3\OpenWithProgids ""MantlePlayer.Audio"" = (none)", a.Lines);
        Assert.Equal(PlayerDefaults.Nothing, _d.WouldUndo().Note); Assert.Contains("nothing was removed. It would remove 1 values and 2 keys", _d.WouldUndo(new(["a", "b"], [("c", null)], true)).Note);
        // Core has no registry of its own: the one in the app is made in a live run only, and in here there is only the made-up one
        Assert.DoesNotContain(typeof(PlayerDefaults).Assembly.GetTypes(), t => t.IsClass && typeof(IPlayerRegistry).IsAssignableFrom(t));
    }

    [Fact]
    public void A_listed_entry_shows_its_text_as_it_is_and_escapes_only_quotes_and_backslashes()
    {
        Assert.Equal(@"HKCU\Software\X ""It's + <é>"" = ""\""C:\\Jörg & Zoë's + 日本\\Mantle.exe\"",0""", new RegistryWrite(@"Software\X", "It's + <é>", @"""C:\Jörg & Zoë's + 日本\Mantle.exe"",0").Line);
        Assert.Equal(@"HKCU\Software\X (Default) = ""a\tb""", new RegistryWrite(@"Software\X", null, "a\tb").Line);
    }

    /// Saves like the store does; Fails = the disk is full.
    sealed class Kept
    {
        public DefaultsRecord? Rec;
        public int Times;
        public bool Fails;
        public ValueTask<string?> Keep(DefaultsRecord? r) { Times++; if (Fails) return new("the disk is full"); Rec = r is null ? null : DefaultsRecord.Of(JsonDocument.Parse(r.ToJson().ToJsonString()).RootElement); return new((string?)null); }
    }

    [Fact]
    public async Task Added_then_taken_out_leaves_the_registry_exactly_as_it_was()
    {
        var reg = new FakeRegistry(); string before = reg.Dump(); var k = new Kept();
        Assert.Equal(new(false, false, false, null), _d.Status(reg, null)); Assert.Equal(PlayerDefaults.Nothing, (await _d.UndoAsync(reg, null, k.Keep)).Note); Assert.Equal(0, k.Times);
        Assert.True((await _d.UseAsync(reg, null, k.Keep)).Ok); Assert.True(k.Rec!.Done); Assert.Equal(2, k.Times); Assert.Equal(_d.Plan().Count, reg.Changes);
        Assert.NotEqual(before, reg.Dump()); Assert.Equal(new(true, true, true, null), _d.Status(reg, k.Rec)); Assert.Equal(new(true, true, true, PlayerDefaults.Unrecorded), _d.Status(reg, null));
        int changes = reg.Changes; Assert.True((await _d.UseAsync(reg, k.Rec, _ => throw new InvalidOperationException())).Already); Assert.Equal(changes, reg.Changes);
        reg.KeepKey = ".flac"; Assert.Equal("1 registry entry could not be removed; try Undo again", (await _d.UndoAsync(reg, k.Rec, k.Keep)).Note); Assert.NotNull(k.Rec);
        reg.KeepKey = null; Assert.True((await _d.UndoAsync(reg, k.Rec, k.Keep)).Ok); Assert.Null(k.Rec); Assert.Equal(before, reg.Dump());
    }

    [Fact]
    public async Task A_refusal_midway_is_rolled_back_and_said()
    {
        var reg = new FakeRegistry { RefuseAt = @"\.flac\" }; string before = reg.Dump(); var k = new Kept();
        var a = await _d.UseAsync(reg, null, k.Keep);
        Assert.False(a.Ok); Assert.Contains("Access is denied", a.Note); Assert.EndsWith("what was added was taken out again", a.Note); Assert.Equal(before, reg.Dump()); Assert.Null(k.Rec);
        reg.KeepKey = "MantlePlayer"; a = await _d.UseAsync(reg, null, k.Keep); Assert.EndsWith("taking it out again failed: 2 registry entries", a.Note); Assert.NotNull(k.Rec);
        Assert.Equal((false, true, PlayerDefaults.Unfinished), _d.Status(reg, k.Rec) is var s ? (s.Registered, s.CanUndo, s.Note) : default);
        reg.KeepKey = reg.RefuseAt = null; Assert.True((await _d.UndoAsync(reg, k.Rec, k.Keep)).Ok); Assert.Equal(before, reg.Dump());
    }

    [Fact]
    public async Task Entries_another_copy_made_are_pointed_at_this_one_and_can_still_be_taken_out()
    {
        var reg = new FakeRegistry(); string before = reg.Dump(); var k = new Kept(); var old = new PlayerDefaults(@"D:\old\electron.exe");
        await old.UseAsync(reg, null, k.Keep);
        string theirs = reg.Dump();
        Assert.Equal(new(true, false, true, PlayerDefaults.OtherCopy), _d.Status(reg, k.Rec));
        // refused midway: the other copy's entries are back, and so is its record
        reg.RefuseAt = VideoCommand; var was = k.Rec; Assert.False((await _d.UseAsync(reg, k.Rec, k.Keep)).Ok); Assert.Equal(theirs, reg.Dump()); Assert.Equal(was!.Keys, k.Rec!.Keys); Assert.True(k.Rec.Done); reg.RefuseAt = null;
        int changes = reg.Changes; Assert.True((await _d.UseAsync(reg, k.Rec, k.Keep)).Ok);
        Assert.Equal(7, reg.Changes - changes);                       // two icons and a command for video and for audio, and the app's own icon
        Assert.Equal(_d.Command, reg.Read(VideoCommand, null)); Assert.DoesNotContain("electron", reg.Dump()); Assert.Equal(new(true, true, true, null), _d.Status(reg, k.Rec));
        Assert.True((await _d.UndoAsync(reg, k.Rec, k.Keep)).Ok); Assert.Equal(before, reg.Dump());
        // the same without any record: its own names are known, and a key that may be another app's stays
        await old.UseAsync(reg, null, k.Keep); Assert.True((await _d.UndoAsync(reg, null, k.Keep)).Ok);
        Assert.DoesNotContain("mantleplayer", reg.Dump()); Assert.DoesNotContain("mantle player", reg.Dump()); Assert.True(reg.HasKey(@"Software\Classes\.flac\OpenWithProgids"));
    }
    const string VideoCommand = @"Software\Classes\MantlePlayer.Video\shell\open\command";

    [Fact]
    public async Task Undo_leaves_what_another_app_has_put_in_a_key_Mantle_made()
    {
        var reg = new FakeRegistry(); var k = new Kept();
        await _d.UseAsync(reg, null, k.Keep); reg.Put(@"Software\Classes\.flac\OpenWithProgids", "Other.Flac", "");
        Assert.True((await _d.UndoAsync(reg, k.Rec, k.Keep)).Ok); Assert.Null(k.Rec);
        Assert.True(reg.HasValue(@"Software\Classes\.flac\OpenWithProgids", "Other.Flac")); Assert.False(reg.HasValue(@"Software\Classes\.flac\OpenWithProgids", PlayerDefaults.AudioId)); Assert.False(reg.HasKey(@"Software\Classes\.wav"));
    }

    [Fact]
    public async Task Nothing_is_written_before_what_Undo_needs_is_saved_or_when_Windows_will_not_say_what_is_there()
    {
        var reg = new FakeRegistry(); var k = new Kept { Fails = true };
        var a = await _d.UseAsync(reg, null, k.Keep); Assert.False(a.Ok); Assert.Contains("the disk is full", a.Note); Assert.Equal(0, reg.Changes);
        // stopped after the record and before the end: the next press finishes it, and Undo still knows every key
        string before = reg.Dump(); DefaultsRecord? first = null; await _d.UseAsync(reg, null, r => { first ??= r; return new((string?)null); });
        Assert.False(first!.Done); Assert.Contains(@"Software\Classes\.flac", first.Keys); k.Fails = false; k.Rec = first;
        Assert.True((await _d.UseAsync(reg, first, k.Keep)).Ok); Assert.True(k.Rec!.Done); Assert.Contains(@"Software\Classes\.flac", k.Rec.Keys);
        reg.Blind = true; int changes = reg.Changes;
        Assert.True(PlayerDefaults.Refused(await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await _d.UseAsync(reg, k.Rec, k.Keep)))); Assert.Equal(changes, reg.Changes);
        reg.Blind = false; await _d.UndoAsync(reg, k.Rec, k.Keep); Assert.Equal(before, reg.Dump());
    }

    [Theory]
    [InlineData(@"Software\Classes\MantlePlayer.Video\shell\open\command", null, true, true, true)]
    [InlineData(@"Software\Classes\MantlePlayer.VideoX", null, false, false, false)]
    [InlineData(@"Software\Classes\.mp4\OpenWithProgids", "MantlePlayer.Video", true, false, true)]
    [InlineData(@"Software\Classes\.mp4\OpenWithProgids", "Other.Video", false, false, true)]
    [InlineData(@"Software\Classes\.mp4", null, false, false, true)]
    [InlineData(@"Software\Classes\.txt", null, false, false, false)]
    [InlineData(@"Software\RegisteredApplications", "Other", false, false, true)]
    [InlineData(@"Software\Mantle\Other", "x", false, false, false)]
    [InlineData(@"Software\Classes", null, false, false, false)]
    [InlineData(@"Software", null, false, false, false)]
    [InlineData(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.mp4\UserChoice", "ProgId", false, false, false)]
    public void Only_its_own_entries_may_be_changed(string key, string? name, bool write, bool whole, bool empty)
    {
        Assert.Equal(write, PlayerDefaults.MayWrite(key, name)); Assert.Equal(whole, PlayerDefaults.MayRemoveKey(key, empty: false)); Assert.Equal(empty, PlayerDefaults.MayRemoveKey(key, empty: true));
    }

    [Fact]
    public void Electrons_record_is_read_and_a_broken_one_is_none()
    {
        static DefaultsRecord? Of(string j) => DefaultsRecord.Of(JsonDocument.Parse(j).RootElement);
        var r = Of("""{"at":1,"keys":["Software\\Mantle"],"values":[{"key":"Software\\Mantle\\Player","name":null},{"key":"a","name":"b"}],"done":true}""")!;
        Assert.Equal([@"Software\Mantle"], r.Keys); Assert.Equal([(@"Software\Mantle\Player", null), ("a", "b")], r.Values); Assert.True(r.Done);
        Assert.All(["null", "[]", "{}", """{"keys":"x","values":[3]}"""], j => Assert.Null(Of(j)));
    }
}
