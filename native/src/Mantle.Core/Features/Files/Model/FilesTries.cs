using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Files.Model;

/// How often something that did not come has been asked for: a few times, then it is left until a refresh, so a picture
/// whose maker never answers is not asked for all day.
public sealed class FilesTries
{
    public const int Most = 4;
    const int Kept = 5000;
    readonly Dictionary<string, int> _n = new(StringComparer.Ordinal);

    /// One more ask came to nothing: whether to ask once more.
    public bool Again(string key)
    {
        if (_n.Count >= Kept && !_n.ContainsKey(key)) _n.Clear();
        return (_n[key] = _n.GetValueOrDefault(key) + 1) < Most;
    }
    public void Done(string key) => _n.Remove(key);
    public void Clear() => _n.Clear();
}
