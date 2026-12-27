using System;
using System.IO;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers.Window;

/// <summary>What Windows' file box is asked for, and what its answer means.</summary>
public static class WallpaperPicks
{
    /// Every kind the library takes, in the box's own form: name, patterns, an end, and one more end after the last.
    public const string Filter = "Wallpapers\0*.mp4;*.m4v;*.webm;*.ogv;*.mov;*.mkv;*.gif;*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.avif;*.zip\0All files\0*.*\0";

    /// <summary>The answer of a box that takes several files: one path, or a folder and then each name in it.</summary>
    public static string[] Several(ReadOnlySpan<char> room)
    {
        int end = room.IndexOf("\0\0");
        string[] parts = (end < 0 ? room : room[..end]).ToString().Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length < 2 ? parts : parts.Skip(1).Select(name => Path.Combine(parts[0], name)).ToArray();
    }
}
