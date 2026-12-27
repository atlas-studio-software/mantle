using System;
using System.IO;
using static Mantle.Core.Features.Player.PlayerProbe;

namespace Mantle.Core.Features.Player;

/// <summary>What was read of a file. Reason: why it could not be read, in words; then the parts are empty.</summary>
public sealed record MediaParts(byte[] Head, byte[] Index, byte[] Tail, long Size, DateTime Written, string? Reason)
{
    public MediaProbe Probe() => Reason is null ? PlayerProbe.Read(Head, Index) : MediaProbe.CouldNotRead(Reason);
    public MediaTags Tags() => PlayerTags.Read(Head, Index, Tail);
}

/// <summary>
/// The few parts of a file that say what it is: its first 512 KB, an MP4's index wherever it sits (found by stepping over the boxes, 16 bytes
/// each), and its last 128 bytes. A film is never read through.
/// </summary>
public static class PlayerReader
{
    public const int HeadBytes = 512 * 1024, IndexBytes = 8 * 1024 * 1024, TailBytes = 128;
    const int MaxBoxes = 512;

    public static MediaParts Read(string path)
    {
        try {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
            long size = s.Length;
            var head = Part(s, 0, HeadBytes, size);
            var tail = size > TailBytes ? Part(s, size - TailBytes, TailBytes, size) : [];
            return new(head, Index(s, head, size), tail, size, File.GetLastWriteTimeUtc(path), null);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) {
            return new([], [], [], 0, default, Words(e));
        }
    }

    static byte[] Part(FileStream s, long at, int most, long size)
    {
        var b = new byte[(int)Math.Clamp(size - at, 0, most)];
        s.Position = at;
        int n = s.ReadAtLeast(b, b.Length, false);
        return n == b.Length ? b : b[..n];
    }

    static byte[] Index(FileStream s, byte[] head, long size)
    {
        if (!Is(head, 4, "ftyp"u8) && !Is(head, 4, "mdat"u8) && !Is(head, 4, "free"u8) && !Is(head, 4, "wide"u8) && !Is(head, 4, "skip"u8) && !Is(head, 4, "moov"u8)) return [];
        var h = new byte[16];
        long at = 0;
        for (int k = 0; k < MaxBoxes && at + 8 <= size; k++) {
            s.Position = at;
            int n = s.ReadAtLeast(h, h.Length, false);
            ulong len = Be32(h, 0);
            if (len == 1 && n == 16) len = (ulong)Be32(h, 8) << 32 | Be32(h, 12);
            else if (len == 0) len = (ulong)(size - at);
            if (len < 8) return [];
            if (Is(h, 4, "moov"u8)) {
                long end = len > (ulong)(size - at) ? size : at + (long)len;
                return end <= head.Length ? [] : Part(s, at, (int)Math.Min(IndexBytes, end - at), size);
            }
            if (len > (ulong)(size - at)) return [];
            at += (long)len;
        }
        return [];
    }

    /// <summary>Why a file could not be read, with no code and no path in it.</summary>
    public static string Words(Exception e) => e switch {
        FileNotFoundException or DirectoryNotFoundException => "it is not there any more",
        DriveNotFoundException => "its drive is not there",
        UnauthorizedAccessException or System.Security.SecurityException => "Windows did not allow it",
        PathTooLongException => "its path is too long",
        IOException io when (io.HResult & 0xffff) is 32 or 33 => "another program is using it",
        IOException io when (io.HResult & 0xffff) is 21 or 53 or 55 or 64 or 67 or 1167 => "its drive is not there",
        IOException io when (io.HResult & 0xffff) is 362 or 389 or 395 or 404 => "it is only online, and could not be fetched",
        ArgumentException or NotSupportedException => "that is not a path to a file",
        _ => "the drive did not answer",
    };
}
