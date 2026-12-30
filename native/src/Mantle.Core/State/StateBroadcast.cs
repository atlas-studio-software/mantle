using System;
using System.Collections.Generic;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.State;

/// <summary>
/// LOG-015/016: every ShellState change goes to EVERY surface as the <c>state</c> event, with current-value
/// replay on subscribe (main.js broadcast('state') + replayAnswer 'state'), a tray rebuild request, and one
/// terminal line when the problem list changes. Host thread.
/// </summary>
public sealed class StateBroadcast : IDisposable
{
    public const string Event = "state";
    readonly List<IDisposable> _offs = new();
    IReadOnlyList<Problem>? _told;   // the problems the log already has; null until it was given them all once
    string _lastProblems;

    public StateBroadcast(IShellStateHub hub, IEvents events, Action<string> log, Action? trayRequest = null)
    {
        _lastProblems = ShellStateHub.ProblemLine(ShellStateHub.Problems(hub.Current));
        _offs.Add(events.Replay(Event, () => hub.Current));
        _offs.Add(hub.OnChange(s => {
            events.Publish(Event, s);
            try { trayRequest?.Invoke(); } catch (Exception e) { log("mantle: the tray rebuild request failed: " + PlatformWords.Kind(e)); }
            // Every piece reports in on its own during the start, so the whole list each time was the same words over and over:
            // it is written once, and from then on only what changed.
            var now = ShellStateHub.Problems(s);
            string line = ShellStateHub.ProblemLine(now);
            if (line == _lastProblems) return;
            _lastProblems = line;
            log("mantle: " + (_told == null ? line : ShellStateHub.ProblemChange(_told, now)));
            _told = now;
        }));
    }

    public void Dispose() { foreach (var o in _offs) o.Dispose(); _offs.Clear(); }
}
