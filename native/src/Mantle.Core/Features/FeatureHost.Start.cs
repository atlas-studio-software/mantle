using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;

namespace Mantle.Core.Features;

// The first moments of a start (lane n-uifix1). The bar and the keys are there a little before the windows that a press
// opens (Task View, the snap picker, the launcher...). A press in that time waits here and opens once they are made, so no
// feature is asked for a window it cannot have yet, says it is broken, and hands its key to Windows.
//   - the newest press wins: only one waits;
//   - a second press of the same toggle takes the first one back;
//   - a start that failed opens nothing, and the next press gets each feature's own words.
// Host thread only, like the rest of the host. A host that was never told to hold (HoldPresses) lets every press through.
public sealed partial class FeatureHost
{
    /// The log line the UI tests wait for: the start job is over AND the surfaces are made. It is written on the host thread
    /// after the start job, so it always comes after <see cref="StartParts.Done"/>.
    public const string StartedLine = "mantle: the surfaces are made, so a press opens at once";
    /// The other end of the start.
    public const string NotStartedLine = "mantle: the start did not make the surfaces";

    /// Presses that do their work without a window of Mantle's own: they never wait.
    static readonly HashSet<string> NoWindow = new(StringComparer.Ordinal)
        { "VolumeUp", "VolumeDown", "VolumeMute", "Win+Left", "Win+Right", "Win+Up", "Win+Down", "Win+Ctrl+T", "Win+Alt+T" };

    /// Chords whose second press closes what the first one opened.
    static readonly HashSet<string> Toggles = new(StringComparer.Ordinal)
        { "Win+Tab", "Win+V", "Win+G", "Win+X", "Win+I", "Win+Z", "Win+.", "Win+;", "Win+Alt+N" };

    sealed record HeldPress(string What, Action Open, Action<string> Drop);

    bool _holding;
    HeldPress? _held;

    /// Is the start still going on, so that a press for a window waits?
    public bool HoldsPresses => _holding;

    /// <summary>From now on a press that opens a window waits for <see cref="SurfacesMade"/>. The app calls it right
    /// after it made this host, and a wake from a rest until its windows are made again.</summary>
    public void HoldPresses() => _holding = true;

    /// <summary>The start is over: null = the surfaces are made and the waiting press opens; else why they are not, and the
    /// waiting press is dropped. Only the first call after <see cref="HoldPresses"/> counts.</summary>
    public void SurfacesMade(string? failed)
    {
        if (!_holding) return;
        _holding = false;
        var held = _held;
        _held = null;
        Log(failed == null ? StartedLine : $"{NotStartedLine}: {failed}");
        if (held == null) return;
        if (failed != null || _stopping != null)
        {
            Log($"features: {held.What} waited for the start and is dropped: {(failed != null ? "the start failed" : "Mantle is closing")}");
            held.Drop("Mantle did not finish starting");
            return;
        }
        Log($"features: {held.What} waited for the start and opens now");
        held.Open();
    }

    /// <summary>A press that has its own road to a window (Alt+Space, the tray) came after the one that waits: the older one
    /// would open on top of it, so it is dropped.</summary>
    public void NewerPress(string what)
    {
        if (_held is not { } old) return;
        _held = null;
        Log($"features: {old.What} no longer waits: {what} came after it");
        old.Drop("something newer was asked for");
    }

    void Hold(HeldPress press)
    {
        NewerPress(press.What);
        _held = press;
        Log($"features: {press.What} waits: Mantle is still making its windows");
    }

    /// Null = the chord runs now. Else it was kept (or it took the kept one back), and this is the answer.
    KeyDelivery? KeepChord(string chord, string feature, Action open)
    {
        if (!_holding || NoWindow.Contains(chord)) return null;
        if (_held?.What == chord && Toggles.Contains(chord))
        {
            _held = null;
            Log($"features: {chord} was pressed again before the start was over, so nothing opens");
            return new(true, feature, "pressed again before it opened");
        }
        Hold(new(chord, open, _ => { }));
        return new(true, feature, "it opens as soon as Mantle has started");
    }

    /// <summary>Does this call open the feature's own window from a press on the bar? (A panel of the bar itself is there
    /// already, so its calls never wait.)</summary>
    bool OpensOwnWindow(F f, CommandCall call) => PressOf(call) is (true, { } panel) && panel == f.Name;

    /// Null = the press runs now, else why it does not any more.
    Task<string?> HoldCall(string full)
    {
        if (!_holding) return Task.FromResult<string?>(null);
        var done = new TaskCompletionSource<string?>();
        Hold(new(full, () => done.TrySetResult(null), why => done.TrySetResult(why)));
        return done.Task;
    }
}
