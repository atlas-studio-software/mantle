using System;
using System.IO;
using System.Security;

namespace Mantle.Core.Features.Files;

/// <summary>
/// _files-core.js CODE_WORDS / codeWords (:362-382): a failed disk call in words a person can act on. Windows' own message is
/// never shown, because it carries the file's path. Win32 codes are read from the exception's HResult (0x8007xxxx).
/// </summary>
public static class FilesWords
{
    public const string Full = "the disk is full; free some space, then try again";
    public const string Denied = "Windows did not allow it; you may need permission for that folder";
    public const string Busy = "it is open in another app; close it there, then try again";
    public const string Gone = "it is no longer there; press F5 to refresh";
    public const string Exists = "something with that name is already there";
    public const string TooLong = "the name or path is too long for Windows";
    public const string TooMany = "too many files are open right now; try again in a moment";
    public const string ReadError = "the drive could not be read; check that it is still connected";
    public const string NoDrive = "the drive is not available; check that it is still connected";
    public const string Unreachable = "the network location cannot be reached";
    public const string NoAnswer = "the network location did not answer in time";
    public const string BadPath = "that is not a valid path";
    public const string Unknown = "something went wrong; try again";

    public static string Win32(int code) => code switch
    {
        39 or 112 => Full,
        5 or 19 or 65 => Denied,
        32 or 33 => Busy,
        2 or 3 => Gone,
        80 or 183 => Exists,
        206 or 111 => TooLong,
        4 => TooMany,
        23 or 30 or 483 or 1117 => ReadError,
        15 or 20 or 21 or 55 or 1167 => NoDrive,
        51 or 53 or 64 or 67 or 1231 or 1232 => Unreachable,
        121 or 1460 => NoAnswer,
        123 or 161 or 87 => BadPath,
        _ => Unknown,
    };

    public static string Of(Exception? e)
    {
        if (e == null) return Unknown;
        if (e is AggregateException { InnerException: { } inner }) return Of(inner);
        if (e is System.ComponentModel.Win32Exception w) return Win32(w.NativeErrorCode);
        if (e is UnauthorizedAccessException or SecurityException) return Denied;
        if (e is PathTooLongException) return TooLong;
        if (((uint)e.HResult >> 16) == 0x8007)
        {
            string words = Win32(e.HResult & 0xFFFF);
            if (words != Unknown) return words;
        }
        return e is FileNotFoundException or DirectoryNotFoundException ? Gone : Unknown;
    }
}
