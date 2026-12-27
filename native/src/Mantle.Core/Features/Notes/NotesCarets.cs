using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Notes;

/// <summary>Where you were in each note (NOTE-034; ui/notes/notes.js S.carets): the selection and how far it was scrolled,
/// kept while another tab is open and while the pad is closed. For this run only: a file read again starts over, and a note
/// never looked at opens at its end. It holds numbers, never text.</summary>
public sealed class NotesCarets
{
    public readonly record struct Spot(int Start, int Length, double Scroll);

    readonly Dictionary<string, Spot> _spots = new(StringComparer.Ordinal);
    int _generation = -1;

    public void Keep(int generation, string id, int start, int length, double scroll)
    {
        if (id.Length == 0) return;
        Read(generation);
        _spots[id] = new Spot(Math.Max(0, start), Math.Max(0, length), Math.Max(0, scroll));
    }

    /// The spot for a note about to be shown, cut to the text it has now; null = its end.
    public Spot? For(int generation, string id, int textLength)
    {
        Read(generation);
        if (!_spots.TryGetValue(id, out var s)) return null;
        int at = Math.Min(s.Start, textLength);
        return new Spot(at, Math.Min(s.Length, textLength - at), s.Scroll);
    }

    void Read(int generation) { if (generation != _generation) { _spots.Clear(); _generation = generation; } }
}
