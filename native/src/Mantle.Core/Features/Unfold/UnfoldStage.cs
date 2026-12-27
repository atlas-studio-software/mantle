using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Unfold;

/// <summary>One window's answer, or none in time.</summary>
public sealed record UnfoldReply(UnfoldDisplay Display, UnfoldAnswer? Answer)
{
    public bool Late => Answer == null;
    public bool Ok => Answer is { Error: null };
}

/// <summary>The windows as the feature uses them: nothing is shown or kept up here without <see cref="UnfoldFuse"/> knowing when it must go.</summary>
public sealed class UnfoldStage : IDisposable
{
    readonly HostClock _clock;
    readonly UnfoldFuse _fuse;

    public UnfoldStage(IUnfoldWindows windows, HostClock clock, Func<bool?> locked, Func<long?> sinceInputMs, Action<string> burned)
    {
        Windows = windows; _clock = clock;
        _fuse = new UnfoldFuse(clock.Time, windows, locked, sinceInputMs, why => clock.Post(() => burned(why)));
    }

    public IUnfoldWindows Windows { get; }

    /// Black until the unlock.
    public Task<string?> ShowDarkAsync() { _fuse.WhileDark(); return Shown(); }

    /// Up for <paramref name="ms"/> at the most.
    public Task<string?> ShowAsync(int ms) { _fuse.By(ms); return Shown(); }

    /// The next step has this long.
    public void Keep(int ms) => _fuse.By(ms);

    /// Hidden; the fuse looks once more whether they really went.
    public void Hide() { _fuse.By(UnfoldTimes.FusePad); Windows.Hide(); }

    async Task<string?> Shown()
    {
        try { return await Windows.ShowAsync().ConfigureAwait(true); }
        catch (Exception e) { return Platform.PlatformWords.Why(e); }
    }

    /// <summary>One order to each display, answers within <paramref name="waitMs"/>; a late one is null and nobody waits for it.</summary>
    public async Task<IReadOnlyList<UnfoldReply>> AskAsync(IReadOnlyList<UnfoldDisplay> to, Func<UnfoldDisplay, UnfoldOrder> order, int waitMs)
    {
        var asked = to.Select(d => One(d, order(d))).ToArray();
        var all = Task.WhenAll(asked);
        var late = new TaskCompletionSource();
        using (_clock.Later(TimeSpan.FromMilliseconds(waitMs), () => late.TrySetResult()))
            await Task.WhenAny(all, late.Task).ConfigureAwait(true);
        return to.Select((d, i) => new UnfoldReply(d, asked[i].IsCompletedSuccessfully ? asked[i].Result : null)).ToArray();
    }

    async Task<UnfoldAnswer> One(UnfoldDisplay d, UnfoldOrder o)
    {
        try { return await Windows.SendAsync(d, o).ConfigureAwait(true); }
        catch (Exception e) { return UnfoldAnswer.Failed(Platform.PlatformWords.Why(e)); }
    }

    /// The feature stops: closed now, taken away by force if that does not happen.
    public void Close()
    {
        _fuse.By(UnfoldTimes.FusePad);
        Windows.Close();
    }

    public void Dispose() => _fuse.Dispose();
}
