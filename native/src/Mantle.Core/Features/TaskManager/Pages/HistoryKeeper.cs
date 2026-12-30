using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Logging;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>Keeps Mantle's own app history going while the App history page is not on screen (TM-414): one read of the list of
/// processes every five minutes, and every minute while the window is up.</summary>
public sealed class HistoryKeeper
{
    public const int ClosedMs = 5 * 60_000;

    public required HostClock Clock { get; init; }
    /// The list of processes, or null when Windows did not give it.
    public required Func<ValueTask<TaskSnapshot?>> Read { get; init; }
    public required Func<JsonNode?> Load { get; init; }
    /// False = it was not saved.
    public required Func<JsonNode, ValueTask<bool>> Save { get; init; }
    /// The window is up.
    public required Func<bool> Visible { get; init; }
    /// Switched off or at rest for a game: it looks again a minute later.
    public required Func<bool> Paused { get; init; }
    public required Func<bool> Stopped { get; init; }
    public required Action<string> Log { get; init; }

    private readonly SaidOnce _fault = new();   // it looks every minute: a fault that stays is one line, not one a minute
    private double? _last;   // the newest sample it knows of: between two samples of a closed window the saved record is not read

    private double Now => Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();

    /// Once a minute it looks whether a sample is due.
    public void Start() => Clock.Later(TimeSpan.FromMilliseconds(AppRecord.EveryMs), () => _ = LookAsync());

    private async Task LookAsync()
    {
        if (Stopped()) return;
        try { if (!Paused() && Wanted()) await SampleAsync().ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { Say("app history: a sample failed (" + e.GetType().Name + ")"); }
        if (!Stopped()) Start();
    }

    private void Say(string fault) { if (_fault.News(fault)) Log(fault); }

    private bool Wanted()
    {
        if (!Visible() && _last is { } l && Now >= l && Now - l < ClosedMs) return false;
        var had = AppRecord.Read(Load(), Now);
        _last = had.LastAt;
        return had.Due(Now) && (Visible() || had.LastAt is not { } last || Now - last >= ClosedMs || last > Now);
    }

    private async Task SampleAsync()
    {
        if (await Read().ConfigureAwait(true) is not { } snap || Stopped()) return;
        // read again: the page may have saved one while Windows was answering
        var record = AppRecord.Read(Load(), Now);
        if (!record.Due(Now)) return;
        record.Add(snap.Procs, Now);
        if (await Save(record.Write()).ConfigureAwait(true)) { _last = record.LastAt; _fault.Worked(); }
        else Say("app history: a sample was not saved");
    }
}
