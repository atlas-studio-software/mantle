using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Ocr;

namespace Mantle.Core.Features.Screenshot;

/// <summary>What is known about a picture card right now; <see cref="ShotCards.Picture"/> turns it into words.</summary>
/// <param name="CopyError">Null = it is on the clipboard. Raw words; they are made plain here.</param>
/// <param name="SaveError">The last save that failed, or null.</param>
/// <param name="JustSaved">The Save button did it (the title says where).</param>
public sealed record ShotCardFacts(int Seq, int W, int H, IReadOnlyList<ShotPiece> Pieces, string? CopyError = null, string? SaveError = null,
    ShotSaved? File = null, bool JustSaved = false, string? OpenError = null);

/// <summary>The card's words and how long it stays (ui/screenshot/card.js), pure.</summary>
public static class ShotCards
{
    public const int LifeMs = 5000, SaveLifeMs = 7000, BackstopGraceMs = 25_000, HoldMs = 600_000, AfterSaveMs = 4000, AfterFailMs = 6000;
    const string Sep = " · ";

    public static int Life(bool canSave, int testMs = 0) => testMs > 0 ? testMs : canSave ? SaveLifeMs : LifeMs;

    static string? Join(params string?[] parts)
    {
        var s = string.Join(Sep, parts.Where(p => !string.IsNullOrEmpty(p)));
        return s.Length == 0 ? null : s;
    }

    static string FolderOf(string path) => Path.GetFileName(Path.GetDirectoryName(path) ?? "") is { Length: > 0 } n ? n : "the folder";

    public static ShotCard Picture(ShotCardFacts f, int testMs = 0)
    {
        var saved = f.File != null;
        var size = f.W > 0 ? RegionGeometry.SizeText(f.W, f.H) : null;
        var title = saved && f.JustSaved ? $"Saved to {FolderOf(f.File!.Path)}"
            : f.CopyError == null ? "Screenshot copied" : saved ? "Screenshot saved" : "Screenshot not copied";
        var status = saved && f.JustSaved ? Join(size, f.CopyError == null ? "also copied" : null)
            : Join(saved ? $"Saved to {FolderOf(f.File!.Path)}" : null, size);
        var warn = Join(f.SaveError != null ? $"Not saved: {OcrWords.PlainError(f.SaveError)}" : null,
            f.CopyError != null ? $"Not copied: {OcrWords.PlainError(f.CopyError)}" : null,
            f.OpenError != null ? $"Not opened: {OcrWords.PlainError(f.OpenError)}" : null);
        return new ShotCard(f.Seq, "shot", title, null, status, warn, CanSave: !saved, f.SaveError != null ? "Try again" : "Save", saved, f.File?.Name,
            f.W, f.H, f.Pieces, Life(!saved, testMs));
    }

    /// <summary>A failure, or Windows' own tool was opened: words only, nothing to save.</summary>
    public static ShotCard Note(int seq, string title, string note, int testMs = 0) =>
        new(seq, "note", title, null, null, note, false, "Save", false, null, 0, 0, [], Life(false, testMs));

    static string? Sentence(string? s) => string.IsNullOrEmpty(s) ? null : ShotWords.Cap(s) + (s[^1] is '.' or '!' or '?' ? "" : ".");

    public static ShotCard Text(int seq, OcrCard o, int testMs = 0)
    {
        var failed = o.TextError != null || o.CopyError != null;
        var title = o.Copied ? o.Headline ?? "Text copied" : failed ? "Text not copied" : OcrText.NoText;
        var status = o.Copied ? "Plain text on the clipboard" : failed ? "" : "Nothing was copied: try a larger area";
        var warn = string.Join(" ", new[] { Sentence(o.TextError), Sentence(o.CopyError) }.Where(s => s != null));
        return new ShotCard(seq, "text", title, o.Copied ? o.Preview : null, status, warn.Length == 0 ? null : warn, false, "Save", false, null, 0, 0, [], Life(false, testMs));
    }

    /// <summary>The pieces of the held frame inside the box, one per monitor it covers (SHOT-395).</summary>
    public static IReadOnlyList<ShotPiece> Pieces(IReadOnlyList<ShotGrabMonitor> monitors, PxRect box)
    {
        var list = new List<ShotPiece>();
        foreach (var m in monitors)
        {
            if (m.File == null || RegionGeometry.Intersect(box, m.Frame) is not { } hit) continue;
            list.Add(new ShotPiece(m.File, m.Offset, m.Frame.W, m.Frame.H, hit.X - m.Frame.X, hit.Y - m.Frame.Y, hit.X - box.X, hit.Y - box.Y, hit.W, hit.H));
        }
        return list;
    }
}
