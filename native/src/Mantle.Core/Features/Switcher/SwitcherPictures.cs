using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Switcher;

/// <summary>
/// The app pictures the switcher has already decoded, by their data url. Only a picture that decoded is kept: a failure is
/// told once and tried again the next time it is asked for, so one bad moment never leaves an app with its letter for good.
/// </summary>
public sealed class SwitcherPictures<T> where T : class
{
    public const int Max = 128;
    readonly Dictionary<string, T> _kept = new(StringComparer.Ordinal);

    public int Count => _kept.Count;

    public async Task<(T? Picture, Exception? Error)> Get(string url, Func<string, Task<T>> decode)
    {
        if (_kept.TryGetValue(url, out var had)) return (had, null);
        try { return (_kept[url] = await decode(url).ConfigureAwait(true), null); }
        catch (Exception e) { return (null, e); }
    }

    /// Between two Alt+Tabs: more than <see cref="Max"/> is more than a screen of windows will ask for again.
    public void Trim() { if (_kept.Count > Max) _kept.Clear(); }
}
