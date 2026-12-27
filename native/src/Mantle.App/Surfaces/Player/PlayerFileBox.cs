using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.App.Surfaces.Player;

/// <summary>Windows' own Open box for one or more media files, on its own thread, over the player. A test copy opens none.</summary>
internal static unsafe partial class PlayerFileBox
{
    const int Room = 65536;
    const int Many = 0x200, FileMustExist = 0x1000, PathMustExist = 0x800, HideReadOnly = 0x4, NoChangeDir = 0x8, Explorer = 0x80000;

    [StructLayout(LayoutKind.Sequential)]
    struct OpenFileName
    {
        public int Size; public IntPtr Owner, Instance; public char* Filter, CustomFilter; public int MaxCustFilter, FilterIndex;
        public char* File; public int MaxFile; public char* FileTitle; public int MaxFileTitle; public char* InitialDir, Title; public int Flags;
        public short FileOffset, FileExtension; public char* DefExt; public IntPtr CustData, Hook; public char* TemplateName;
        public IntPtr Reserved; public int Reserved2, FlagsEx;
    }

    [DllImport("comdlg32.dll")] static extern int GetOpenFileNameW(OpenFileName* o);
    [DllImport("comdlg32.dll")] static extern int CommDlgExtendedError();

    /// The files (none = closed), or why the box did not open.
    public static Task<(IReadOnlyList<string> Files, string? Why)> PickAsync(IntPtr owner, bool test)
    {
        if (test) return Task.FromResult<(IReadOnlyList<string>, string?)>(([], "A test Mantle opens no file box"));
        var done = new TaskCompletionSource<(IReadOnlyList<string>, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.TrySetResult(Pick(owner)); }
            catch (Exception) { done.TrySetResult(([], "Windows' Open box did not open. Drop the files here instead")); }
        }) { IsBackground = true, Name = "player file box" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    static (IReadOnlyList<string>, string?) Pick(IntPtr owner)
    {
        var ends = Mantle.Core.Features.Player.PlayerFormats.VideoExtensions.Concat(Mantle.Core.Features.Player.PlayerFormats.AudioExtensions).Select(e => "*." + e.TrimStart('.'));
        string kinds = "Video and music\0" + string.Join(';', ends) + "\0All files\0*.*\0\0";
        var file = new char[Room];
        fixed (char* f = file, filter = kinds, title = "Open files")
        {
            var o = new OpenFileName
            {
                Size = sizeof(OpenFileName), Owner = owner, Filter = filter, FilterIndex = 1, File = f, MaxFile = Room, Title = title,
                Flags = Many | FileMustExist | PathMustExist | HideReadOnly | NoChangeDir | Explorer,
            };
            if (GetOpenFileNameW(&o) != 0) return (Names(file), null);
            int why = CommDlgExtendedError();
            return ([], why == 0 ? null : why == 0x3003 ? "That is too many files at once. Open fewer, or drop their folder here" : "Windows' Open box did not open. Drop the files here instead");
        }
    }

    /// One file comes as its path; several as the folder and then their names, each ended by a zero.
    internal static IReadOnlyList<string> Names(ReadOnlySpan<char> s)
    {
        var parts = new List<string>();
        while (s.Length > 0 && s[0] != '\0')
        {
            int n = s.IndexOf('\0');
            if (n < 0) n = s.Length;
            parts.Add(s[..n].ToString());
            s = n < s.Length ? s[(n + 1)..] : default;
        }
        return parts.Count <= 1 ? parts : parts.Skip(1).Select(p => Path.Combine(parts[0], p)).ToArray();
    }
}
