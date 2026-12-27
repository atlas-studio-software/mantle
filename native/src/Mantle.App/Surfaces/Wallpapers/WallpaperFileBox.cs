using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers.Window;

namespace Mantle.App.Surfaces.WallpapersIsland;

/// <summary>"Add...": Windows' own file box, several files at once. A test opens none: it adds what MANTLE_TEST_WALLS_FILES says ('|' between paths).</summary>
internal static unsafe partial class WallpaperFileBox
{
    const int Room = 32768;
    const int FileMustExist = 0x1000, PathMustExist = 0x800, HideReadOnly = 0x4, NoChangeDir = 0x8, Explorer = 0x80000, Several = 0x200;
    const int NoRoom = 0x3003;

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

    /// No paths and no reason = he closed it.
    public readonly record struct Picked(IReadOnlyList<string> Paths, string? Reason);

    public static string[] Dry(string name) => (Host.Env(name) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);

    public static Task<Picked> Pick(IntPtr owner, string title, bool test)
    {
        if (test)
        {
            var dry = Dry("MANTLE_TEST_WALLS_FILES");
            return Task.FromResult(new Picked(dry, dry.Length == 0 ? "a test Mantle opens no file box" : null));
        }
        var done = new TaskCompletionSource<Picked>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.TrySetResult(Run(owner, title)); }
            catch (Exception e) { done.TrySetResult(new(Array.Empty<string>(), PlatformWords.Why(e))); }
        }) { IsBackground = true, Name = "wallpaper file box" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    static Picked Run(IntPtr owner, string title)
    {
        var file = new char[Room];
        string kinds = WallpaperPicks.Filter;
        fixed (char* f = file, filter = kinds, name = title)
        {
            var o = new OpenFileName
            {
                Size = sizeof(OpenFileName), Owner = owner, Filter = filter, FilterIndex = 1, File = f, MaxFile = Room, Title = name,
                Flags = FileMustExist | PathMustExist | HideReadOnly | NoChangeDir | Explorer | Several,
            };
            if (GetOpenFileNameW(&o) != 0) return new(WallpaperPicks.Several(file), null);
            int why = CommDlgExtendedError();
            return new(Array.Empty<string>(), why == 0 ? null : why == NoRoom ? "that is too many files at once; add their folder instead" : "Windows' file box did not open");
        }
    }
}
