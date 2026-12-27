using System.Collections.Generic;

namespace Mantle.Core.Features.Files.Model;

/// What the window says in its one line of news (a toast). A failure stays until it is read: when something newer takes its
/// place it waits below, and comes back once that one is gone. The same words are never kept twice.
public sealed class FilesNews<T>
{
    public sealed record Line(string Text, string Sub, bool Stays, T More);

    public const int Kept = 5;
    readonly List<Line> _below = new();
    public Line? Now { get; private set; }

    public Line Say(string text, string? sub, bool stays, T more)
    {
        var line = new Line(text, sub ?? "", stays, more);
        if (Now is { Stays: true } old) _below.Add(old);
        _below.RemoveAll(x => x.Text == line.Text && x.Sub == line.Sub);
        if (_below.Count > Kept) _below.RemoveAt(0);
        return Now = line;
    }

    /// The line on show was read, closed or ran out. What to show instead, or null.
    public Line? Gone()
    {
        Now = null;
        if (_below.Count == 0) return null;
        Now = _below[^1];
        _below.RemoveAt(_below.Count - 1);
        return Now;
    }
}
