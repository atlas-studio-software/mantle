using System;
using System.IO;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// What became of an update, read from a folder of the test's own.
public sealed class UpdateAfterTests : IDisposable
{
    const string Id = "0123456789abcdef";
    const long At = 1_800_000_000_000, Minute = 60_000;

    readonly string _dir = Directory.CreateTempSubdirectory("mantle-after-").FullName;
    readonly UpdateFolder _u;
    public UpdateAfterTests() => _u = new UpdateFolder(Path.Combine(_dir, "U"));
    public void Dispose() => Directory.Delete(_dir, true);

    UpdateAfter After(string? result, string version, bool up = false, long minutes = 1)
    {
        _u.Write(UpdateFolder.Pending, new UpdatePending(Id, "0.2.0", "0.2.1", "v0.2.1", At).ToText());
        if (result is not null) _u.Write(UpdateFolder.ResultOf(Id), result);
        if (up) _u.Write(UpdateFolder.UpOf(Id), "");
        return UpdateAfter.Read(_u, version, At + minutes * Minute);
    }

    [Theory]
    [InlineData("ok", "0.2.1", UpdateOutcome.Updated, null)]
    [InlineData("rolled-back", "0.2.0", UpdateOutcome.RolledBack, null)]
    [InlineData("refused: a file of Mantle is in use.", "0.2.0", UpdateOutcome.Refused, "a file of Mantle is in use")]
    [InlineData("refused: C:\\made\\up is in use", "0.2.0", UpdateOutcome.Refused, "the installer gave no usable reason")]
    [InlineData("broken: a file of the old one is in use", "0.2.0", UpdateOutcome.Broken, "a file of the old one is in use")]
    [InlineData("ok", "0.2.0", UpdateOutcome.Nothing, null)]            // the old one was installed again by hand
    [InlineData("rolled-back", "0.2.1", UpdateOutcome.Nothing, null)]   // the new one was installed by hand after all
    [InlineData("broken: x", "0.3.0", UpdateOutcome.Nothing, null)]
    public void A_result_is_read_at_once(string result, string version, UpdateOutcome kind, string? why)
    {
        var a = After(result, version);
        Assert.Equal((kind, why, true), (a.Kind, a.Why, a.Left));
    }

    [Theory]
    [InlineData("0.2.1", false, 1, UpdateOutcome.Waiting)]    // the new copy at its own start: it has yet to say that it is up
    [InlineData("0.2.1", false, 60, UpdateOutcome.Waiting)]
    [InlineData("0.2.1", true, 1, UpdateOutcome.Waiting)]     // said, and the installer may still be writing its "ok"
    [InlineData("0.2.1", true, 11, UpdateOutcome.Updated)]    // the power went after the swap
    [InlineData("0.2.0", false, 9, UpdateOutcome.Waiting)]
    [InlineData("0.2.0", false, 11, UpdateOutcome.CutOff)]
    [InlineData("0.2.0", false, -11, UpdateOutcome.CutOff)]   // the clock was put back
    [InlineData("0.3.0", false, 11, UpdateOutcome.Nothing)]
    public void Without_a_result_the_version_the_sign_of_life_and_the_time_decide(string version, bool up, long minutes, UpdateOutcome kind) =>
        Assert.Equal(kind, After(null, version, up, minutes).Kind);

    [Fact]
    public void Nothing_there_is_nothing_and_a_note_Mantle_never_wrote_is_only_cleared()
    {
        Assert.Equal(new UpdateAfter(UpdateOutcome.Nothing), UpdateAfter.Read(_u, "0.2.0", At));
        foreach (string text in new[] { "{}", "[]", "{", "{\"id\":\"../../x\",\"from\":\"0.2.0\",\"to\":\"0.2.1\",\"tag\":\"v0.2.1\",\"at\":1}" })
        {
            _u.Write(UpdateFolder.Pending, text);
            Assert.Equal(new UpdateAfter(UpdateOutcome.Nothing, Left: true), UpdateAfter.Read(_u, "0.2.0", At));
        }
    }

    [Fact]
    public void A_version_is_given_up_after_one_that_did_not_start_or_three_of_the_others_and_a_newer_one_starts_fresh()
    {
        var f = new UpdateFails();
        f.Never("v1.0.1", "it did not start, so 1.0.0 was put back");
        f.Stop("v1.0.2", "a"); f.Stop("v1.0.2", "b");
        f.Fetch("v1.0.3", "a"); f.Fetch("v1.0.3", "b"); f.Fetched("v1.0.3"); f.Fetch("v1.0.3", "c");
        f = UpdateFails.Read(System.Text.Json.JsonDocument.Parse(f.ToJson().ToJsonString()).RootElement);
        Assert.Equal("it did not start, so 1.0.0 was put back", f.GivenUp("v1.0.1"));
        Assert.Null(f.GivenUp("v1.0.2"));
        Assert.Null(f.GivenUp("v1.0.3"));
        Assert.Null(f.GivenUp("v1.0.4"));
        f.Stop("v1.0.2", "c");
        f.Fetch("v1.0.3", "d"); f.Fetch("v1.0.3", "e");
        Assert.Equal("three tries did not get it installed; the last time: c", f.GivenUp("v1.0.2"));
        Assert.Equal("the download failed three times in a row; the last time: e", f.GivenUp("v1.0.3"));
    }
}
