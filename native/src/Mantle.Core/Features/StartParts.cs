using System;
using System.Collections.Generic;
using Mantle.Core.Platform;
using Mantle.Core.State;

namespace Mantle.Core.Features;

/// <summary>The parts of the host's start job. One part that fails must never take the rest down: it is logged with type,
/// code and method names only, shown as a piece like a feature's (so the tray and "More" list it), and the start goes on
/// with the next part. Host thread only.</summary>
public sealed class StartParts
{
    /// The words tools/ci.ps1 looks for in a run's log: the start job came to its end.
    public const string Done = "mantle: the start job finished";

    readonly IShellStateHub _state;
    readonly Action<string>? _log;
    readonly List<string> _failed = new();

    public StartParts(IShellStateHub state, Action<string>? log = null) { _state = state; _log = log; }

    /// The keys of the parts that failed, in the order they ran.
    public IReadOnlyList<string> Failed => _failed;

    /// <summary>Run one part. <paramref name="label"/> is what the tray and "More" call it. False = it failed, and was said.</summary>
    public bool Run(string key, string label, Action part)
    {
        try { part(); return true; }
        catch (Exception e)
        {
            if (!_failed.Contains(key)) _failed.Add(key);
            Say($"mantle: a start part failed: {key}: {PlatformWords.Trace(e)}");
            try
            {
                var reason = $"did not start ({PlatformWords.Why(e)}). Restart Mantle to try again.";
                _state.Set(s => s with { Features = s.Features.SetItem("start." + key, new FeaturePiece(label, true, false, reason, false, "", null, false)) });
            }
            catch (Exception x) { Say($"mantle: that part could not be shown as a problem: {PlatformWords.Kind(x)}"); }
            return false;
        }
    }

    /// The one line the start job ends with.
    public string Finished => _failed.Count == 0 ? Done : $"{Done}; parts that failed: {string.Join(", ", _failed)}";

    void Say(string line) { try { _log?.Invoke(line); } catch (Exception) { /* a log that throws must not stop the start */ } }
}
