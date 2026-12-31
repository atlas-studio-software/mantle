using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// What the app gives, so that Mantle can install its own updates. It gives them only for a copy Mantle-Setup.exe installed
/// (a --test run: only with the pretend GitHub, and a starter that starts nothing); without them a new version is only offered.
/// Every call comes on the host thread; what is slow in it belongs elsewhere.
/// </summary>
/// <param name="Folder"><c>%LOCALAPPDATA%\Mantle Update</c>, or a test run's own folder.</param>
/// <param name="Moment">What is going on at the PC now.</param>
/// <param name="Finish">Finishes every write that is under way (the stores, the notes).</param>
/// <param name="Start">Starts a program: file, arguments, current folder. It must outlive Mantle and shows no window. Answers why it did not start, or null.</param>
/// <param name="Up">Done when this Mantle is really up: the bar has drawn, the Windows taskbar is handled, and 10 s went by. It never is when that does not happen.</param>
public sealed record UpdateParts(IUpdateFolder Folder, Func<Task<UpdateMoment>> Moment, Func<Task> Finish,
    Func<string, string, string, Task<string?>> Start, Task Up)
{
    /// How work on the disk leaves the host thread. The unit tests run it in place.
    internal Func<Func<Task>, Task> Off { get; init; } = static work => Task.Run(work);
    /// A unit test's pretend download; everybody else gets the real one, which has one source (<see cref="UpdateDownload"/>).
    internal IUpdateDownload? Download { get; init; }

    internal async Task<T> Aside<T>(Func<T> work)
    {
        T came = default!;
        await Off(() => { came = work(); return Task.CompletedTask; });
        return came;
    }
}

public enum UpdateStage { None, Fetching, Ready, Starting }

/// <param name="Why">Why nothing is there, or what a ready installer waits for.</param>
public sealed record UpdateInstallState(UpdateStage Stage, string? Tag = null, string? Why = null)
{
    public string Word => Stage switch { UpdateStage.Fetching => "fetching", UpdateStage.Ready => "ready", UpdateStage.Starting => "starting", _ => "none" };
}

/// What <see cref="UpdateInstall"/> tells its owner, for what has to be remembered.
public enum UpdateTold
{
    Fetched, FetchFailed, StartFailed,
    /// The installer was started and has not said its last word: a failed try, whose end the next start reports.
    NoAnswer,
}

/// <summary>
/// Fetches one release's installer, waits for a quiet moment and starts it. One release and one step at a time, and only on the
/// host thread. While an installer is ready the moment is looked at once a minute; otherwise there is no timer. The installer
/// closes Mantle itself, so after a good start this object just ends with it.
/// </summary>
public sealed class UpdateInstall : IAsyncDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1), StillHere = TimeSpan.FromMinutes(5), Patience = TimeSpan.FromSeconds(20);
    public const string NoMoment = "Mantle could not find out whether this is a good moment", Stopped = "the download was stopped";

    readonly UpdateParts _parts;
    readonly IUpdateDownload _download;
    readonly HostClock _clock;
    readonly string _version;
    readonly Action<string> _log;
    readonly Action _changed;
    readonly Func<UpdateTold, string, string?, string?, Task> _told;
    readonly HashSet<string> _spent = new(StringComparer.Ordinal);   // started once in this run: not by itself again before the next start

    UpdateRelease? _release;
    CancellationTokenSource? _fetching;
    readonly CancellationTokenSource _end = new();                   // Mantle closes: nothing is waited for any more
    Task<string?> _last = Task.FromResult<string?>(null);            // the last work on the installer's file; the next one waits for it
    Task _starting = Task.CompletedTask;
    IDisposable? _timer, _still;
    DateTimeOffset _busyUntil;                                       // an installer was started and has said nothing yet
    int _asked;                                                      // "Update now" calls under way
    bool _alone, _gone, _toldUnknown;

    /// <param name="told">What happened, the release's tag, why, and the update's id when an installer had been started.</param>
    public UpdateInstall(UpdateParts parts, IUpdateDownload download, HostClock clock, string version, Action<string> log, Action changed,
        Func<UpdateTold, string, string?, string?, Task> told)
    {
        _parts = parts; _download = download; _clock = clock; _version = version; _log = log; _changed = changed; _told = told;
    }

    public UpdateInstallState State { get; private set; } = new(UpdateStage.None);
    /// The release whose installer is here, checked.
    public UpdateRelease? Ready => State.Stage == UpdateStage.Ready ? _release : null;
    /// The last download was not begun, or was called off, only because of the moment: worth another look soon.
    public bool PutOff { get; private set; }

    DateTimeOffset Now => _clock.Time.GetUtcNow();

    void Set(UpdateStage stage, string? why = null)
    {
        var s = new UpdateInstallState(stage, stage == UpdateStage.None && why is null ? null : _release?.Tag, why);
        if (s == State) return;
        State = s;
        if (why is not null) _log(stage == UpdateStage.Ready ? $"the installer for {s.Tag} waits: {why}" : $"{s.Tag}: {why}");
        if (!_gone) _changed();
    }

    // ---- by itself

    /// <summary>A newer release is out and Mantle may install it by itself: fetch it now, start it at a quiet moment.</summary>
    public async Task TakeAsync(UpdateRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        _alone = true;   // also during an "Update now": refused, it goes on by itself
        if (_gone || _asked > 0 || State.Stage == UpdateStage.Starting || Now < _busyUntil) return;
        if (_spent.Contains(release.Tag)) return;
        if (Ready is null || !Same(release))
            if (await Fetch(release, false) is not null) return;
        Arm();
    }

    /// <summary>Not by itself any more (switched off, given up, or nothing newer is out): the download stops and the installer goes. An "Update now" under way goes on.</summary>
    public void Drop()
    {
        _alone = false;
        _timer?.Dispose();
        _timer = null;
        if (_gone || _asked > 0 || State.Stage == UpdateStage.Starting || Now < _busyUntil) return;
        _fetching?.Cancel();
        _fetching = null;
        _release = null;
        PutOff = false;
        Set(UpdateStage.None);
        _last = Tidy(_last);
    }

    async Task<string?> Tidy(Task<string?> before)
    {
        await before;
        try { await _parts.Off(() => { _parts.Folder.DropSetup(); return Task.CompletedTask; }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* not there, or in use: the next one replaces it */ }
        return null;
    }

    /// A game began: a download Mantle began by itself stops, and comes back later.
    public void Rest()
    {
        if (State.Stage == UpdateStage.Fetching && _asked == 0) _fetching?.Cancel();
    }

    // ---- "Update now"

    /// <summary>Fetch it if it is not here, and start it. Null: the installer was started and will close Mantle; otherwise why not.</summary>
    public async Task<string?> NowAsync(UpdateRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (_gone) return "Mantle is closing";
        if (State.Stage == UpdateStage.Starting) return $"Mantle {State.Tag} is being installed already";
        if (Now < _busyUntil) return "the installer Mantle started has not finished yet";
        _asked++;
        try
        {
            // a download that began by itself is joined; if a game or metered data stopped that one, it is asked for again
            for (int i = 0; Ready is null || !Same(release); i++)
                if (State.Stage == UpdateStage.Starting) return $"Mantle {State.Tag} is being installed already";   // another "Update now" waited for the same download
                else if (await Fetch(release, true) is { } why && (i > 0 || !PutOff)) return why;
                else if (i > 1) return Stopped;
            _timer?.Dispose();
            _timer = null;
            string? not = await Begin(true);
            if (not is not null) Arm();
            return not;
        }
        finally { _asked--; }
    }

    // ---- the download

    /// The same file, not only the same name: a release's installer can be replaced.
    bool Same(UpdateRelease r) => _release is { } h && h.Tag == r.Tag && h.Size == r.Size && h.Sha256 == r.Sha256;

    Task<string?> Fetch(UpdateRelease r, bool asked)
    {
        if (State.Stage == UpdateStage.Fetching && Same(r)) return _last;
        _fetching?.Cancel();
        _timer?.Dispose();
        _timer = null;
        var mine = _fetching = new CancellationTokenSource();
        _release = r;
        PutOff = false;
        Set(UpdateStage.Fetching);
        return _last = Fetching(r, asked, mine, _last);
    }

    async Task<string?> Fetching(UpdateRelease r, bool asked, CancellationTokenSource mine, Task<string?> before)
    {
        await Task.Yield();   // so _last is set before anything can finish
        await before;
        string? why = mine.IsCancellationRequested ? Stopped : await Look(m => UpdateMoment.WhyNotFetch(m, asked));
        bool wait = why is not null, had = false;
        if (why is null && !mine.IsCancellationRequested)
            try
            {
                UpdateFetched came = new();
                await _parts.Off(async () =>
                {
                    had = await Here(r, mine.Token).ConfigureAwait(false);
                    if (!had) came = await _download.FetchAsync(r, _parts.Folder, mine.Token).ConfigureAwait(false);
                });
                (why, wait) = came.Stopped ? (Stopped, true) : (came.Why, false);
            }
            catch (OperationCanceledException) { (why, wait) = (Stopped, true); }
            catch (Exception e)
            {
                _log($"the download broke ({PlatformWords.Kind(e)})");
                (why, wait) = ("something went wrong inside Mantle", false);
            }
        if (_gone || _fetching != mine) return why ?? Stopped;   // another release, or none, took its place
        _fetching = null;
        if (mine.IsCancellationRequested) (why, wait) = (Stopped, true);
        PutOff = wait;
        if (why is not null)
        {
            Set(UpdateStage.None, wait ? why : "the download failed: " + why);
            if (!wait) await _told(UpdateTold.FetchFailed, r.Tag, why, null);
            return why;
        }
        _log(had ? $"the installer for {r.Tag} is here already, with the size and the sum GitHub gave for it"
            : $"the installer for {r.Tag} was downloaded, with the size and the sum GitHub gave for it");
        Set(UpdateStage.Ready);
        await _told(UpdateTold.Fetched, r.Tag, null, null);
        return null;
    }

    async Task<bool> Here(UpdateRelease r, CancellationToken stop)
    {
        try
        {
            using var held = await _parts.Folder.HoldSetupAsync(r.Size!.Value, r.Sha256!, stop).ConfigureAwait(false);
            return held is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---- the moment

    void Arm()
    {
        _timer?.Dispose();
        _timer = !_gone && _alone && Ready is { } r && !_spent.Contains(r.Tag) ? _clock.Later(Every, Minute) : null;
    }

    async void Minute()
    {
        _timer = null;
        try
        {
            if (_gone || !_alone || _asked > 0 || Ready is not { } r) return;
            string? why = await Look(m => UpdateMoment.WhyNot(m, false));
            if (_gone || !_alone || _asked > 0 || Ready != r) return;
            if (why is null) await Begin(false); else Set(UpdateStage.Ready, why);
        }
        catch (Exception e) { _log($"the look at the moment broke ({PlatformWords.Kind(e)})"); }
        if (_timer is null && _asked == 0) Arm();
    }

    /// No answer is not "nothing is known": then Mantle does not go on.
    async Task<string?> Look(Func<UpdateMoment, string?> read)
    {
        try
        {
            var m = await _parts.Moment().WaitAsync(Patience, _clock.Time, _end.Token);
            if (!_toldUnknown && m.Unknown is { Count: > 0 } not)
            {
                _toldUnknown = true;
                _log("not known on this PC, so not waited for: " + string.Join(", ", not));
            }
            return read(m);
        }
        catch (Exception e)
        {
            if (!_gone) _log($"the moment was not known ({PlatformWords.Kind(e)})");
            return NoMoment;
        }
    }

    // ---- the start

    Task<string?> Begin(bool asked)
    {
        var start = Starting(_release!, asked);
        _starting = start;
        return start;
    }

    async Task<string?> Starting(UpdateRelease r, bool asked)
    {
        Set(UpdateStage.Starting);
        var was = new UpdatePending(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), _version.TrimStart('v'), r.Tag.TrimStart('v'), r.Tag, Now.ToUnixTimeMilliseconds());
        string? why = null, failed = null;
        IDisposable? held = null;
        bool written = false, lost = false;
        try
        {
            await _parts.Off(async () => held = await _parts.Folder.HoldSetupAsync(r.Size!.Value, r.Sha256!, _end.Token).ConfigureAwait(false));
            if (held is null) (lost, why) = (true, "the downloaded installer is not the file that was checked any more");
            else
            {
                written = true;   // also when the write breaks half way
                await _parts.Off(() => { _parts.Folder.Write(UpdateFolder.Pending, was.ToText()); return Task.CompletedTask; });
                await _parts.Finish().WaitAsync(Patience, _clock.Time, _end.Token);
                why = await Look(m => UpdateMoment.WhyNot(m, asked));
                if (_gone) why = "Mantle is closing";
                else if (!asked && !_alone) why = "it was switched off";
                if (why is null) why = failed = await _parts.Start(Path.Combine(_parts.Folder.Dir, UpdateSource.Installer), "/S /UPDATE=" + was.Id, _parts.Folder.Dir);
            }
        }
        catch (OperationCanceledException) when (_gone) { why = "Mantle is closing"; }
        catch (Exception e)
        {
            _log($"the start of the installer broke ({PlatformWords.Kind(e)})");
            why = failed = e is IOException or UnauthorizedAccessException ? "the update folder could not be used"
                : e is TimeoutException ? "what was being saved did not finish in time" : "something went wrong inside Mantle";
        }
        finally { held?.Dispose(); }

        if (why is null)
        {
            _spent.Add(r.Tag);
            _busyUntil = Now + UpdateAfter.Over;
            _log($"the installer for {r.Tag} was started (update {was.Id})");
            if (!_gone) _still = _clock.Later(StillHere, () => Still(r, was.Id));
            return null;
        }
        if (written) await Undo();
        if (_gone) return why;
        if (lost || failed is not null)
        {
            Set(UpdateStage.None, "it was not installed: " + why);
            await _told(lost ? UpdateTold.FetchFailed : UpdateTold.StartFailed, r.Tag, why, null);
        }
        else Set(UpdateStage.Ready, why);
        if (!_alone && _asked == 0) Drop();   // switched off meanwhile
        return why;
    }

    /// Nothing was started, so no later start may find something to report.
    async Task Undo()
    {
        try
        {
            await _parts.Off(() =>
            {
                try { _parts.Folder.Remove(UpdateFolder.Pending); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _parts.Folder.Write(UpdateFolder.Pending, "{}"); }
                return Task.CompletedTask;
            });
        }
        catch (Exception e) { _log($"the note about this update could not be taken away ({PlatformWords.Kind(e)})"); }
    }

    /// Started, and five minutes later this Mantle still runs: the installer closed nothing.
    async void Still(UpdateRelease r, string id)
    {
        try
        {
            if (_gone) return;
            string why = "the installer was started, but it did not close Mantle";
            bool last = false;
            try
            {
                var after = await _parts.Aside(() => UpdateAfter.Read(_parts.Folder, _version, Now.ToUnixTimeMilliseconds()));
                if (after.Why is { } said) why = "the installer stopped before it changed anything: " + said;
                last = after.Kind is not (UpdateOutcome.Waiting or UpdateOutcome.CutOff);   // cut off is only what the clock says, as after a sleep
                if (last) _busyUntil = default;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the plain words then */ }
            if (_gone) return;
            Set(UpdateStage.None, why);
            await _told(last ? UpdateTold.StartFailed : UpdateTold.NoAnswer, r.Tag, why, id);
        }
        catch (Exception e) { _log($"the look after the installer broke ({PlatformWords.Kind(e)})"); }
    }

    /// <summary>Ends the download, and lets a start that is under way take its note back, so that the next start of Mantle does not report an update that never ran.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_gone) return;
        _gone = true;
        _timer?.Dispose();
        _still?.Dispose();
        _fetching?.Cancel();
        _end.Cancel();
        try { await _starting.WaitAsync(TimeSpan.FromSeconds(3), _clock.Time); }
        catch (Exception e) { _log($"the start of the installer did not end in time ({PlatformWords.Kind(e)})"); }
    }
}
