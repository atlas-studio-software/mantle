using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// Windows' own "Select folder" dialog (IFileOpenDialog with FOS_PICKFOLDERS), owned by a window of ours, on a thread of its own:
/// the dialog runs its own message loop until it is answered, and neither the UI thread nor the host may wait for that. The
/// thread is a background one, so a Mantle that quits or dies takes the dialog with it. Called through the vtable: no
/// marshalling, so it is the same under Native AOT. An answer: the folder, or with <see cref="PickSeveral"/> the folders; nothing
/// (cancelled); or why it did not open.
/// </summary>
internal static unsafe class FolderDialog
{
    static readonly Guid Clsid = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"), IidDialog = new("D57C7288-D4AD-4768-BE02-9D969532D960"),
        IidItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800, AllowMultiSelect = 0x200, FileSysPath = 0x80058000;
    const int Cancelled = unchecked((int)0x800704C7);
    // vtable slots, in the order shobjidl_core.h declares them (IUnknown 0-2, IModalWindow 3, IFileDialog 4..,
    // IFileOpenDialog 27..; IShellItem 3..; IShellItemArray 3..)
    const int Release = 2, DlgShow = 3, DlgSetOptions = 9, DlgGetOptions = 10, DlgSetFolder = 12, DlgSetTitle = 17, DlgGetResult = 20, DlgGetResults = 27, ItemName = 5,
        ArrayCount = 7, ArrayItemAt = 8;

    [DllImport("ole32.dll")] static extern int CoInitializeEx(void* reserved, uint flags);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("ole32.dll")] static extern int CoCreateInstance(Guid* clsid, void* outer, uint context, Guid* iid, void** made);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(void* p);
    [DllImport("shell32.dll")] static extern int SHCreateItemFromParsingName(char* path, void* bind, Guid* iid, void** item);

    /// The folders that were chosen; none and no reason = cancelled.
    public readonly record struct Folders(IReadOnlyList<string> Paths, string? Why);

    /// Ask always answers (a failure is its Why), so the reading of its result never throws.
    public static Task<SettingsFeature.FolderPick> Pick(IntPtr owner, string title, string? start) =>
        Ask(owner, title, start, false).ContinueWith(t => new SettingsFeature.FolderPick(t.Result.Paths.Count > 0 ? t.Result.Paths[0] : null, t.Result.Why),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// The same dialog, in which several folders can be chosen at once.
    public static Task<Folders> PickSeveral(IntPtr owner, string title, string? start) => Ask(owner, title, start, true);

    static Task<Folders> Ask(IntPtr owner, string title, string? start, bool several)
    {
        var done = new TaskCompletionSource<Folders>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.TrySetResult(Run(owner, title, start, several)); }
            catch (Exception e) { done.TrySetResult(new(Array.Empty<string>(), PlatformWords.Why(e))); }
        }) { IsBackground = true, Name = "folder dialog" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    static Folders Run(IntPtr owner, string title, string? start, bool several)
    {
        int hr = CoInitializeEx(null, 0x2 | 0x4);                          // single-threaded, no OLE1 DDE
        if (hr < 0) return Failed("Windows' COM did not start on its thread", hr);
        void* dlg = null, item = null, all = null;
        try
        {
            Guid c = Clsid, i = IidDialog, ii = IidItem;
            hr = CoCreateInstance(&c, null, 1 /* in this process */, &i, &dlg);
            if (hr < 0) return Failed("Windows did not make it", hr);
            var v = *(void***)dlg;
            uint opts;
            hr = ((delegate* unmanaged[Stdcall]<void*, uint*, int>)v[DlgGetOptions])(dlg, &opts);
            if (hr >= 0) hr = ((delegate* unmanaged[Stdcall]<void*, uint, int>)v[DlgSetOptions])(dlg, opts | PickFolders | ForceFileSystem | PathMustExist | (several ? AllowMultiSelect : 0));
            if (hr < 0) return Failed("Windows did not make it a folder dialog", hr);
            fixed (char* t = title) ((delegate* unmanaged[Stdcall]<void*, char*, int>)v[DlgSetTitle])(dlg, t);
            if (!string.IsNullOrEmpty(start))
            {
                // the folder it is set to now; one that is gone leaves Windows' own starting place
                void* from = null;
                fixed (char* p = start) hr = SHCreateItemFromParsingName(p, null, &ii, &from);
                if (hr >= 0 && from != null) { ((delegate* unmanaged[Stdcall]<void*, void*, int>)v[DlgSetFolder])(dlg, from); Free(from); }
            }
            hr = ((delegate* unmanaged[Stdcall]<void*, IntPtr, int>)v[DlgShow])(dlg, owner);
            if (hr == Cancelled) return new(Array.Empty<string>(), null);
            if (hr < 0) return Failed("Windows did not show it", hr);
            if (!several)
            {
                hr = ((delegate* unmanaged[Stdcall]<void*, void**, int>)v[DlgGetResult])(dlg, &item);
                if (hr < 0 || item == null) return Failed("Windows did not say which folder", hr);
                hr = PathOf(item, out var one);
                return one is null ? Failed("that place is not a folder on a disk", hr) : new(new[] { one }, null);
            }
            hr = ((delegate* unmanaged[Stdcall]<void*, void**, int>)v[DlgGetResults])(dlg, &all);
            uint count = 0;
            if (hr >= 0 && all != null) hr = ((delegate* unmanaged[Stdcall]<void*, uint*, int>)(*(void***)all)[ArrayCount])(all, &count);
            if (hr < 0 || count == 0) return Failed("Windows did not say which folders", hr);
            var paths = new List<string>((int)count);
            for (uint n = 0; n < count; n++)
            {
                hr = ((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)(*(void***)all)[ArrayItemAt])(all, n, &item);
                if (hr < 0 || item == null) return Failed("Windows did not say which folders", hr);
                hr = PathOf(item, out var path);
                if (path is null) return Failed("one of those places is not a folder on a disk", hr);
                paths.Add(path);
                Free(item);
                item = null;
            }
            return new(paths, null);
        }
        finally { Free(item); Free(all); Free(dlg); CoUninitialize(); }
    }

    static int PathOf(void* item, out string? path)
    {
        char* name = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, char**, int>)(*(void***)item)[ItemName])(item, FileSysPath, &name);
        path = hr < 0 || name == null ? null : new string(name);
        CoTaskMemFree(name);
        return hr;
    }

    static void Free(void* p) { if (p != null) ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)p)[Release])(p); }

    static Folders Failed(string what, int hr) => new(Array.Empty<string>(), $"{what}, error 0x{hr:X8}");
}
