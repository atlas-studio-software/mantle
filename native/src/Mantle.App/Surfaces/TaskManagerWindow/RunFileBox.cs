using Mantle.Core.Platform;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.App.Surfaces.TaskManagerWindow;

/// <summary>"Browse..." in Run new task: Windows' own file box, programs first. Never opened by a test Mantle.</summary>
internal static unsafe partial class RunFileBox
{
    const int Room = 32768;
    const int FileMustExist = 0x1000, PathMustExist = 0x800, HideReadOnly = 0x4, NoChangeDir = 0x8, Explorer = 0x80000;
    const string Filter = "Programs (*.exe;*.pif;*.com;*.bat;*.cmd)\0*.exe;*.pif;*.com;*.bat;*.cmd\0All files (*.*)\0*.*\0\0";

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

    /// The file, nothing (closed), or why the box did not open.
    public static ValueTask<Browsed> PickAsync(IntPtr owner, bool test)
    {
        if (test) return new(new Browsed(null, "a test Mantle opens no file box"));
        var done = new TaskCompletionSource<Browsed>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.TrySetResult(Pick(owner)); }
            catch (Exception e) { done.TrySetResult(new Browsed(null, PlatformWords.Why(e))); }
        }) { IsBackground = true, Name = "file box" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return new(done.Task);
    }

    static Browsed Pick(IntPtr owner)
    {
        var file = new char[Room];
        fixed (char* f = file, filter = Filter, title = "Browse")
        {
            var o = new OpenFileName
            {
                Size = sizeof(OpenFileName), Owner = owner, Filter = filter, FilterIndex = 1, File = f, MaxFile = Room, Title = title,
                Flags = FileMustExist | PathMustExist | HideReadOnly | NoChangeDir | Explorer,
            };
            if (GetOpenFileNameW(&o) != 0) return new Browsed(new string(f), null);
            int why = CommDlgExtendedError();
            return new Browsed(null, why == 0 ? null : $"Windows' file box failed (0x{why:X})");
        }
    }
}
