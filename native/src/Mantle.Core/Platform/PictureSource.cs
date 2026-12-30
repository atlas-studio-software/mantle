using System;
using System.IO;
using System.Linq;

namespace Mantle.Core.Platform;

/// <summary>Where a picture is, from the text a feature or an app gave for it. A path is not an address: "#" starts a fragment in
/// one and "%" an escape, and both are ordinary characters in a file name (a song, a window's title in a capture's name).
/// So a file is always opened by its path, and only what is not a file by its address.</summary>
public static class PictureSource
{
    /// <summary>The address of a full path; <see cref="FileOf"/> and Uri.LocalPath lead back from it to the same file. Made here because
    /// new Uri(path) reads a "%41" in a name as "A": the address of another file, or of none.</summary>
    public static string AddressOf(string path)
    {
        string p = path.Replace('\\', '/');
        bool share = p.StartsWith("//", StringComparison.Ordinal);            // \\box\share: the box is the address's host
        return (share ? "file:" : "file:///") + string.Join('/', p.Split('/').Select((s, i) => i == 0 ? s : Uri.EscapeDataString(s)));
    }

    /// <summary>The file it means, from a full path (taken as it is, character for character) or a file: address. Null: it is no file.</summary>
    public static string? FileOf(string? src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        if (Path.IsPathFullyQualified(src)) return src;
        if (!src.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || !Uri.TryCreate(src, UriKind.Absolute, out var u) || !u.IsFile) return null;
        return u.LocalPath + Uri.UnescapeDataString(u.Fragment);   // an app that wrote "#" as it is: a file has no fragment, it is its name
    }
}
