using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.GameMode;
using Xunit;

namespace Mantle.Core.Tests.GameMode;

/// The restore file: what was there before a change, on disk before the change.
public sealed class GameRestoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "mantle-gmr-" + Guid.NewGuid().ToString("N"));
    string At => Path.Combine(_dir, "gamemode-restore.json");
    GameRestoreFile File_() => new(At, null, () => 1234, _ => { });
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly GameChanged Ac = new("power", "ac", "balanced", "performance");
    void Put(string text) { Directory.CreateDirectory(_dir); File.WriteAllText(At, text); }

    [Fact]
    public void What_is_saved_is_read_back_and_an_empty_list_drops_the_file()
    {
        Assert.Empty(File_().Read().Items);
        Assert.Null(File_().Save([Ac]));
        Assert.Equal([Ac], File_().Read().Items);
        Assert.False(File.Exists(At + ".tmp"));
        Assert.Null(File_().Save([]));
        Assert.False(File.Exists(At));
        Assert.Null(File_().Drop());
    }

    [Theory]
    [InlineData("{ not json", "damaged")]
    [InlineData("[]", "damaged")]
    [InlineData("", "damaged")]
    [InlineData("""{"v":2,"items":[{"kind":"power","slot":"ac","was":""}]}""", "damaged")]
    [InlineData("""{"v":2,"items":[{"kind":"lamp","slot":"x","was":"on","set":"off"}]}""", "does not know")]
    [InlineData("""{"v":9,"items":[]}""", "another version")]
    public void One_that_cannot_be_used_is_kept_aside_and_said(string text, string why)
    {
        Put(text);
        var r = File_().Read();
        Assert.Empty(r.Items);
        Assert.Contains(why, r.Unreadable);
        Assert.Equal("gamemode-restore.json.unreadable", r.KeptAs);
        Assert.Equal(text, File.ReadAllText(Path.Combine(_dir, r.KeptAs!)));
        Assert.False(File.Exists(At));
        Put(text);
        Assert.Equal("gamemode-restore.json.unreadable-1234", File_().Read().KeptAs);   // the first one is not overwritten
    }

    [Fact]
    public void The_older_files_power_values_are_put_back_and_the_rest_is_said()
    {
        Put("""{"v":1,"power":{"ac":{"was":"balanced","set":"performance"},"battery":null},"saver":{"was":20},"procs":[{"pid":7}]}""");
        var r = File_().Read();
        Assert.Equal([Ac], r.Items);
        Assert.Null(r.Unreadable);
        Assert.Contains("Energy saver", r.Note);
        Assert.Contains("restart", r.Note);
    }

    [Fact]
    public void A_folder_that_cannot_be_written_is_said()
    {
        Directory.CreateDirectory(At);   // the file's own name is taken by a folder
        Assert.NotNull(File_().Save([Ac]));
    }
}
