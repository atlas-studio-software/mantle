using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Player;
using Xunit;

namespace Mantle.Core.Tests;

/// <summary>"Use Mantle Player for video and music", on a registry that is a dictionary. Nothing here can reach the real one.</summary>
public class PlayerDefaultsTests
{
    readonly PlayerDefaults _d = new(@"C:\m\Mantle.exe");

    sealed class FakeRegistry : IPlayerRegistry
    {
        readonly SortedDictionary<string, SortedDictionary<string, string>> _k = new(StringComparer.OrdinalIgnoreCase);
        public string? RefuseAt, KeepKey;
        public int Calls;
        public FakeRegistry() { Put(@"Software\Classes\.mp4", "", "WMP11.AssocFile.MP4"); Put(@"Software\Classes\.mp4\OpenWithProgids", "appx123", ""); Put(PlayerDefaults.Registered, "Other", "x"); }
        void Put(string key, string name, string data)
        {
            var parts = key.Split('\\');
            for (int i = 1; i <= parts.Length; i++) _k.TryAdd(string.Join('\\', parts.Take(i)), new(StringComparer.OrdinalIgnoreCase));
            _k[key][name] = data;
        }
        public bool HasKey(string key) { Calls++; return _k.ContainsKey(key); }
        public bool HasValue(string key, string? name) { Calls++; return _k.TryGetValue(key, out var v) && v.ContainsKey(name ?? ""); }
        public string? Write(RegistryWrite w) { Calls++; if (RefuseAt is { } r && w.Key.Contains(r)) return "Access is denied."; Put(w.Key, w.Name ?? "", w.Data); return null; }
        public string? DeleteValue(string key, string? name) { if (_k.TryGetValue(key, out var v)) v.Remove(name ?? ""); return null; }
        public string? DeleteKey(string key)
        {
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
        // the app has no registry to give it: the only class that could write is the one in this test
        Assert.DoesNotContain(typeof(PlayerDefaults).Assembly.GetTypes(), t => t.IsClass && typeof(IPlayerRegistry).IsAssignableFrom(t));
    }

    [Fact]
    public void A_listed_entry_shows_its_text_as_it_is_and_escapes_only_quotes_and_backslashes()
    {
        Assert.Equal(@"HKCU\Software\X ""It's + <é>"" = ""\""C:\\Jörg & Zoë's + 日本\\Mantle.exe\"",0""", new RegistryWrite(@"Software\X", "It's + <é>", @"""C:\Jörg & Zoë's + 日本\Mantle.exe"",0").Line);
        Assert.Equal(@"HKCU\Software\X (Default) = ""a\tb""", new RegistryWrite(@"Software\X", null, "a\tb").Line);
    }

    [Fact]
    public void Added_then_taken_out_leaves_the_registry_exactly_as_it_was()
    {
        var reg = new FakeRegistry(); string before = reg.Dump(); DefaultsRecord? rec = null; int kept = 0;
        Assert.Equal((false, null), PlayerDefaults.Status(reg, null)); Assert.Equal(PlayerDefaults.Nothing, PlayerDefaults.Undo(reg, null, _ => kept++).Note);
        Assert.True(_d.Use(reg, null, r => { rec = r; kept++; }).Ok); Assert.True(rec!.Done); Assert.Equal(_d.Plan().Count + 1, kept);
        Assert.NotEqual(before, reg.Dump()); Assert.Equal((true, null), PlayerDefaults.Status(reg, rec)); Assert.Equal((true, PlayerDefaults.Unrecorded), PlayerDefaults.Status(reg, null));
        int calls = reg.Calls; Assert.True(_d.Use(reg, rec, _ => throw new InvalidOperationException()).Already); Assert.Equal(calls, reg.Calls);
        reg.KeepKey = ".flac"; Assert.Equal("1 registry entry could not be removed; try Undo again", PlayerDefaults.Undo(reg, rec, r => rec = r).Note); Assert.NotNull(rec);
        reg.KeepKey = null; Assert.True(PlayerDefaults.Undo(reg, rec, r => rec = r).Ok); Assert.Null(rec); Assert.Equal(before, reg.Dump());
    }

    [Fact]
    public void A_refusal_midway_is_rolled_back_and_said()
    {
        var reg = new FakeRegistry { RefuseAt = @"\.flac\" }; string before = reg.Dump(); DefaultsRecord? rec = null;
        var a = _d.Use(reg, null, r => rec = r);
        Assert.False(a.Ok); Assert.Contains("Access is denied", a.Note); Assert.EndsWith("what was added was taken out again", a.Note); Assert.Equal(before, reg.Dump()); Assert.Null(rec);
        reg.KeepKey = "MantlePlayer"; a = _d.Use(reg, null, r => rec = r); Assert.Contains("taking it out again failed: 2 registry entries", a.Note); Assert.NotNull(rec);
    }
}
