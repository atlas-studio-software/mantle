using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// Fetching a new version, waiting for a quiet moment and starting its installer, on a made-up PC: nothing is downloaded or started.
public class UpdateInstallTests
{
    const string Pending = UpdateFolder.Pending;
    static readonly UpdateRelease New = UpdateDownloadTests.Release();
    static readonly UpdateMoment Game = UpdateMomentTests.Quiet with { FullScreen = true };
    const string GameWhy = "a game or something full screen is on";
    static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    sealed class Set
    {
        public readonly PretendPc Pc = new();
        public readonly HostLoop Loop;
        public readonly ManualTime Time;
        public readonly UpdateInstall I;
        public readonly List<string> Log = new();
        public readonly List<(UpdateTold What, string Tag, string? Why, string? Id)> Told = new();

        public Set(HostLoop loop, ManualTime time)
        {
            (Loop, Time) = (loop, time);
            I = new UpdateInstall(Pc.Parts, Pc.Download, HostClock.Inline(time), "1.0.0", Log.Add, () => { }, (what, tag, why, id) => { Told.Add((what, tag, why, id)); return Task.CompletedTask; });
        }

        public PretendFolder Folder => Pc.Folder;
        public (UpdateStage, string?) At => (I.State.Stage, I.State.Why);

        /// Begun, and everything that can go on has gone on.
        public Task<T> Go<T>(Task<T> t) { Loop.Drain(); return t; }
        public Task Go(Task t) { Loop.Drain(); return t; }

        public async Task Ready()
        {
            await I.TakeAsync(New);
            Assert.Equal((UpdateStage.Ready, null), At);
            Pc.Steps.Clear();
        }

        /// Nothing may be left for the next start to report, and the installer's file is let go.
        public void NothingLeft()
        {
            Assert.DoesNotContain(Pending, Folder.Files.Keys);
            Assert.False(Folder.Held);
        }
    }

    static void T(Func<Set, Task> body) => HostLoop.Run((loop, time) => body(new Set(loop, time)));

    // ---- the download

    [Fact]
    public void An_installer_is_fetched_once_and_only_while_it_is_ready_is_there_a_timer() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        Assert.Equal((UpdateStage.Fetching, "v2.0.0", 0), (s.I.State.Stage, s.I.State.Tag, s.Time.PendingTimers));
        var again = s.Go(s.I.TakeAsync(New));   // the next look finds the same release while it is still under way
        s.Pc.Download.Done();
        await take;
        await again;
        Assert.Equal((UpdateStage.Ready, null), s.At);
        Assert.Equal(New, s.I.Ready);
        Assert.Equal((1, 1), (s.Time.PendingTimers, s.Time.DueIn(60_000)));
        Assert.Equal((UpdateTold.Fetched, "v2.0.0", null, null), Assert.Single(s.Told));
        await s.I.TakeAsync(New);
        Assert.Single(s.Pc.Download.Asked);
        Assert.Equal(1, s.Time.PendingTimers);
        Assert.Empty(s.Pc.Started);
    });

    [Fact]
    public void One_that_is_here_already_is_not_fetched_and_the_same_version_with_another_sum_is_fetched_again() => T(async s =>
    {
        s.Folder.Setup = (New.Size!.Value, New.Sha256!);
        await s.Ready();
        Assert.Empty(s.Pc.Download.Asked);
        Assert.Contains("the installer for v2.0.0 is here already, with the size and the sum GitHub gave for it", s.Log);
        var other = New with { Sha256 = new string('a', 64) };
        await s.I.TakeAsync(other);
        Assert.Equal(new[] { "v2.0.0" }, s.Pc.Download.Asked);
        Assert.Equal(other, s.I.Ready);
        Assert.Equal((other.Size!.Value, other.Sha256!), s.Folder.Setup);
        Assert.Equal(1, s.Time.PendingTimers);
    });

    [Fact]
    public void A_failed_download_is_told_with_its_reason_and_leaves_no_timer() => T(async s =>
    {
        s.Pc.Download.Says = new("GitHub is having trouble");
        await s.I.TakeAsync(New);
        Assert.Equal((UpdateStage.None, "the download failed: GitHub is having trouble"), s.At);
        Assert.Equal((UpdateTold.FetchFailed, "v2.0.0", "GitHub is having trouble", null), Assert.Single(s.Told));
        Assert.Equal((false, 0), (s.I.PutOff, s.Time.PendingTimers));
        Assert.Equal("GitHub is having trouble", await s.I.NowAsync(New));
        Assert.Equal(2, s.Pc.Download.Asked.Count);
    });

    [Fact]
    public void A_game_stops_a_download_which_is_no_failure_and_it_comes_back() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        s.I.Rest();
        await take;
        Assert.Equal((UpdateStage.None, UpdateInstall.Stopped), s.At);
        Assert.Equal((true, 0), (s.I.PutOff, s.Time.PendingTimers));
        s.Pc.Moment = Game;                              // still on: not even begun
        await s.I.TakeAsync(New);
        Assert.Equal((UpdateStage.None, GameWhy), s.At);
        Assert.True(s.I.PutOff);
        Assert.Single(s.Pc.Download.Asked);
        Assert.Empty(s.Told);
        s.Pc.Moment = UpdateMomentTests.Quiet;
        s.Pc.Download.Slow = false;
        await s.Ready();
        Assert.False(s.I.PutOff);
    });

    [Fact]
    public void Switched_off_during_a_download_it_stops_the_installer_goes_and_nothing_is_a_failure() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        s.I.Drop();
        await take;
        s.Loop.Drain();
        Assert.Equal(new UpdateInstallState(UpdateStage.None), s.I.State);
        Assert.Equal("drop setup", s.Pc.Steps[^1]);
        Assert.Empty(s.Told);
        Assert.Equal((false, 0), (s.I.PutOff, s.Time.PendingTimers));

        s.Pc.Download.Slow = false;                      // and one that is ready goes too
        await s.Ready();
        s.I.Drop();
        s.Loop.Drain();
        Assert.Null(s.Folder.Setup);
        Assert.Equal((UpdateStage.None, 0), (s.I.State.Stage, s.Time.PendingTimers));
    });

    // ---- the start

    [Fact]
    public void The_start_goes_in_this_order_and_the_note_says_what_is_under_way() => T(async s =>
    {
        await s.Ready();
        s.Pc.Start = () =>
        {
            Assert.True(s.Folder.Held);                  // nobody can change the file before it runs
            Assert.NotNull(s.Folder.Pending);
            return Task.FromResult<string?>(null);
        };
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new[] { "moment", "hold", "write pending.json", "finish", "moment", "start", "release" }, s.Pc.Steps);
        var was = s.Folder.Pending!;
        Assert.Equal(("1.0.0", "2.0.0", "v2.0.0", s.Time.GetUtcNow().ToUnixTimeMilliseconds()), (was.From, was.To, was.Tag, was.At));
        Assert.Matches("^[0-9a-f]{16}$", was.Id);
        Assert.Equal((Path.Combine(s.Folder.Dir, "Mantle-Setup.exe"), "/S /UPDATE=" + was.Id, s.Folder.Dir), Assert.Single(s.Pc.Started));
        Assert.Equal(UpdateStage.Starting, s.I.State.Stage);
        Assert.Contains($"the installer for v2.0.0 was started (update {was.Id})", s.Log);
        Assert.Equal((1, 1), (s.Time.PendingTimers, s.Time.DueIn(5 * 60_000)));
        Assert.DoesNotContain(s.Log, l => l.Contains(s.Folder.Dir, StringComparison.Ordinal));
        await Task.CompletedTask;
    });

    [Fact]
    public void A_ready_installer_waits_for_its_moment_looked_at_once_a_minute() => T(async s =>
    {
        await s.Ready();
        s.Pc.Moment = UpdateMomentTests.Quiet with { IdleSeconds = 5 };
        s.Time.Advance(TimeSpan.FromMinutes(1) - Second);
        Assert.Empty(s.Pc.Steps);
        s.Time.Advance(TimeSpan.FromMinutes(9) + Second);
        Assert.Equal(Enumerable.Repeat("moment", 10), s.Pc.Steps);
        Assert.Equal((UpdateStage.Ready, "the PC was used in the last 2 minutes"), s.At);
        Assert.Single(s.Log, l => l == "the installer for v2.0.0 waits: the PC was used in the last 2 minutes");
        Assert.Equal((1, 0), (s.Time.PendingTimers, s.Folder.Files.Count));
        s.Pc.Looks = () => throw new InvalidOperationException("X:\\secret");   // no answer is no good moment
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((UpdateStage.Ready, UpdateInstall.NoMoment), s.At);
        Assert.DoesNotContain(s.Log, l => l.Contains("secret", StringComparison.Ordinal));
        s.Pc.Looks = null;
        s.Pc.Moment = new UpdateMoment();                // nothing is known: it waits, and what is missing is said once
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((UpdateStage.Ready, "Mantle cannot tell whether something full screen is on"), s.At);
        s.Pc.Moment = new UpdateMoment { FullScreen = false };
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((UpdateStage.Ready, "Mantle cannot tell whether the PC is in use"), s.At);
        Assert.Empty(s.Pc.Started);
        s.Pc.Moment = new UpdateMoment { FullScreen = false, IdleSeconds = 120 };
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(s.Pc.Started);
        Assert.Single(s.Log, l => l.StartsWith("not known on this PC: the last input, ", StringComparison.Ordinal));
    });

    /// Each way a start ends without an installer: what is done to the PC, the words, and what the owner is told.
    static readonly Dictionary<string, (Action<Set> Do, UpdateStage Stage, string Why, UpdateTold? Told)> Ends = new()
    {
        ["the moment turns bad"] = (s => { int n = 0; s.Pc.Looks = () => Task.FromResult(n++ == 0 ? UpdateMomentTests.Quiet : Game); }, UpdateStage.Ready, GameWhy, null),
        ["the start fails"] = (s => s.Pc.Start = () => Task.FromResult<string?>("Windows did not start it"), UpdateStage.None, "Windows did not start it", UpdateTold.StartFailed),
        ["the start breaks"] = (s => s.Pc.Start = () => throw new InvalidOperationException(@"X:\secret"), UpdateStage.None, "something went wrong inside Mantle", UpdateTold.StartFailed),
        ["the writes are late"] = (s => s.Pc.Finish = () => new TaskCompletionSource().Task, UpdateStage.None, "what was being saved did not finish in time", UpdateTold.StartFailed),
        ["the note is not written"] = (s => s.Folder.Fault = step => step == "write pending.json" ? new IOException(@"X:\secret") : null, UpdateStage.None, "the update folder could not be used", UpdateTold.StartFailed),
        ["switched off"] = (s => s.Pc.Finish = () => { s.I.Drop(); return Task.CompletedTask; }, UpdateStage.None, "", null),
        ["the file was changed"] = (s => s.Folder.Setup = (1, "x"), UpdateStage.None, "the downloaded installer is not the file that was checked any more", UpdateTold.FetchFailed),
    };
    public static TheoryData<string> EndNames() => new(Ends.Keys);

    [Theory]
    [MemberData(nameof(EndNames))]
    public void A_start_that_does_not_come_off_leaves_no_note_behind(string name) => T(async s =>
    {
        var (act, stage, why, told) = Ends[name];
        await s.Ready();
        s.Told.Clear();
        act(s);
        s.Time.Advance(TimeSpan.FromMinutes(1) + UpdateInstall.Patience);
        s.NothingLeft();
        Assert.Equal(name.StartsWith("the start ", StringComparison.Ordinal) ? 1 : 0, s.Pc.Started.Count);
        Assert.Equal((stage, why.Length == 0 ? null : stage == UpdateStage.None ? "it was not installed: " + why : why), s.At);
        Assert.Equal(stage == UpdateStage.Ready ? 1 : 0, s.Time.PendingTimers);
        if (told is { } t) Assert.Equal((t, "v2.0.0", why, null), Assert.Single(s.Told)); else Assert.Empty(s.Told);
        if (name == "switched off") Assert.Null(s.Folder.Setup);
        Assert.DoesNotContain(s.Log, l => l.Contains("secret", StringComparison.Ordinal));
    });

    [Fact]
    public void A_note_that_cannot_be_deleted_is_emptied() => T(async s =>
    {
        await s.Ready();
        s.Pc.Start = () => Task.FromResult<string?>("no");
        s.Folder.Fault = step => step == "remove pending.json" ? new UnauthorizedAccessException() : null;
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("{}", s.Folder.Files[Pending]);
        Assert.Null(s.Folder.Pending);
    });

    // ---- "Update now"

    [Fact]
    public void Update_now_joins_a_download_that_began_by_itself_and_two_at_once_start_one_installer() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        var one = s.Go(s.I.NowAsync(New));
        var two = s.Go(s.I.NowAsync(New));
        s.I.Rest();                                      // somebody waits for it now, so a game does not stop it
        Assert.Equal(UpdateStage.Fetching, s.I.State.Stage);
        s.Pc.Download.Done();
        await take;
        Assert.Null(await one);
        Assert.Equal("Mantle v2.0.0 is being installed already", await two);
        Assert.Equal((1, 1), (s.Pc.Download.Asked.Count, s.Pc.Started.Count));
        Assert.Equal(UpdateStage.Starting, s.I.State.Stage);
        Assert.Equal("Mantle v2.0.0 is being installed already", await s.I.NowAsync(New));
        Assert.Equal(1, s.Time.PendingTimers);           // only the look after five minutes
    });

    [Fact]
    public void Update_now_minds_only_what_would_be_lost_and_says_why_not() => T(async s =>
    {
        s.Pc.Moment = UpdateMomentTests.Quiet with { Metered = true };
        await s.I.TakeAsync(New);
        Assert.Equal((UpdateStage.None, "the internet connection is metered", true), (s.I.State.Stage, s.I.State.Why, s.I.PutOff));
        s.Pc.Moment = Game;
        Assert.Equal(GameWhy, await s.I.NowAsync(New));
        Assert.Empty(s.Pc.Download.Asked);
        s.Pc.Moment = UpdateMomentTests.Quiet with { HalfDone = "a note is being written" };
        s.Pc.Looks = () => Task.FromResult(s.Pc.Download.Asked.Count == 0 ? UpdateMomentTests.Quiet with { Metered = true } : s.Pc.Moment);
        Assert.Equal("a note is being written", await s.I.NowAsync(New));
        s.NothingLeft();
        Assert.Equal((UpdateStage.Ready, "a note is being written"), s.At);
        Assert.Equal(1, s.Time.DueIn(60_000));           // it goes on waiting by itself
        s.Pc.Moment = UpdateMomentTests.Quiet with { IdleSeconds = 0, Sound = true, Metered = true };
        Assert.Null(await s.I.NowAsync(New));
        Assert.Equal((1, 1), (s.Pc.Download.Asked.Count, s.Pc.Started.Count));
    });

    [Fact]
    public void A_download_a_game_stopped_goes_on_for_somebody_who_pressed_Update_now() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        s.I.Rest();
        var now = s.I.NowAsync(New);                     // it joins the one that is just being stopped
        s.Loop.Drain();
        await take;
        s.Pc.Download.Done();
        Assert.Null(await now);
        Assert.Equal((2, 1), (s.Pc.Download.Asked.Count, s.Pc.Started.Count));
    });

    // ---- after the start

    [Theory]
    [InlineData(null, "the installer was started, but it did not close Mantle", true)]
    [InlineData("refused: a file of Mantle is in use", "the installer stopped before it changed anything: a file of Mantle is in use", false)]
    public void Still_here_after_five_minutes_is_a_failure_and_that_version_is_not_started_by_itself_again(string? result, string why, bool busy) => T(async s =>
    {
        await s.Ready();
        s.Told.Clear();
        s.Time.Advance(TimeSpan.FromMinutes(1));
        string id = s.Folder.Pending!.Id;
        if (result is not null) s.Folder.Files[UpdateFolder.ResultOf(id)] = result;
        s.Time.Advance(TimeSpan.FromMinutes(5) - Second);
        Assert.Empty(s.Told);
        s.Time.Advance(Second);
        Assert.Equal((busy ? UpdateTold.NoAnswer : UpdateTold.StartFailed, "v2.0.0", why, id), Assert.Single(s.Told));
        Assert.Equal((UpdateStage.None, why), s.At);
        Assert.Equal(true, !busy || await s.I.NowAsync(New) == "the installer Mantle started has not finished yet");
        s.Time.Advance(TimeSpan.FromMinutes(10));
        await s.I.TakeAsync(New);
        Assert.Equal((0, 1), (s.Time.PendingTimers, s.Pc.Started.Count));
        int looks = 0;                                   // pressed by hand, and a game begins before the start: it does not begin to wait by itself
        s.Pc.Looks = () => Task.FromResult(looks++ == 0 ? UpdateMomentTests.Quiet : Game);
        Assert.Equal(GameWhy, await s.I.NowAsync(New));
        Assert.Equal((UpdateStage.Ready, GameWhy), s.At);
        s.Pc.Looks = null;
        s.Time.Advance(TimeSpan.FromMinutes(3));
        Assert.Single(s.Pc.Started);
        Assert.Null(await s.I.NowAsync(New));            // by hand it is started again
        Assert.Equal(2, s.Pc.Started.Count);
        Assert.NotEqual(id, s.Folder.Pending!.Id);
    });

    // ---- Mantle closes

    [Fact]
    public void Closing_ends_a_download_and_the_wait_and_tells_nobody() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        var take = s.Go(s.I.TakeAsync(New));
        await s.I.DisposeAsync();
        await take;
        Assert.Empty(s.Told);
        Assert.Equal(0, s.Time.PendingTimers);
        Assert.Equal("Mantle is closing", await s.I.NowAsync(New));

        var o = new Set(s.Loop, s.Time);
        await o.Ready();
        await o.I.DisposeAsync();
        await o.I.TakeAsync(New);
        Assert.Equal(0, s.Time.PendingTimers);
    });

    [Theory]
    [InlineData("finish")]
    [InlineData("moment")]
    public void Closing_in_the_middle_of_a_start_takes_the_note_back_at_once(string where) => T(async s =>
    {
        await s.Ready();
        if (where == "finish") s.Pc.Finish = () => new TaskCompletionSource().Task;
        else s.Pc.Looks = () => s.Folder.Files.Count == 0 ? Task.FromResult(UpdateMomentTests.Quiet) : new TaskCompletionSource<UpdateMoment>().Task;
        s.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((where, true), (s.Pc.Steps[^1], s.Folder.Files.ContainsKey(Pending)));
        await s.Go(s.I.DisposeAsync().AsTask());         // no time goes by: Mantle has only seconds to close
        s.NothingLeft();
        Assert.Empty(s.Pc.Started);
        Assert.Equal(0, s.Time.PendingTimers);
        Assert.Equal((UpdateTold.Fetched, 1), (s.Told[0].What, s.Told.Count));
    });

    [Theory]
    [InlineData(null)]
    [InlineData("Windows did not start it")]
    public void Closing_while_Windows_starts_the_installer_waits_for_the_answer_and_keeps_the_note_only_when_it_runs(string? says) => T(async s =>
    {
        await s.Ready();
        var start = new TaskCompletionSource<string?>();
        s.Pc.Start = () => start.Task;
        s.Time.Advance(TimeSpan.FromMinutes(1));
        var end = s.Go(s.I.DisposeAsync().AsTask());
        Assert.False(end.IsCompleted);
        start.SetResult(says);
        await end;
        Assert.Equal(says is null, s.Folder.Pending is not null);
        Assert.Equal((false, 0), (s.Folder.Held, s.Time.PendingTimers));
    });
}
