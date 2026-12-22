using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings;

namespace Mantle.App.Surfaces.SettingsIsland;

/// <summary>
/// Windows' own "Select folder" dialog (IFileOpenDialog with FOS_PICKFOLDERS), owned by a window of ours, on a thread of its own:
/// the dialog runs its own message loop until it is answered, and neither the UI thread nor the host may wait for that. The
/// thread is a background one, so a Mantle that quits or dies takes the dialog with it. Called through the vtable: no
/// marshalling, so it is the same under Native AOT. An answer: the folder; nothing (cancelled); or why it did not open.
/// </summary>
internal static unsafe class FolderDialog
{
    static readonly Guid Clsid = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"), IidDialog = new("D57C7288-D4AD-4768-BE02-9D969532D960"),
        IidItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800, FileSysPath = 0x80058000;
    const int Cancelled = unchecked((int)0x800704C7);
    // vtable slots, in the order shobjidl_core.h declares them (IUnknown 0-2, IModalWindow 3, IFileDialog 4..; IShellItem 3..)
    const int Release = 2, DlgShow = 3, DlgSetOptions = 9, DlgGetOptions = 10, DlgSetFolder = 12, DlgSetTitle = 17, DlgGetResult = 20, ItemName = 5;

    [DllImport("ole32.dll")] static extern int CoInitializeEx(void* reserved, uint flags);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("ole32.dll")] static extern int CoCreateInstance(Guid* clsid, void* outer, uint context, Guid* iid, void** made);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(void* p);
    [DllImport("shell32.dll")] static extern int SHCreateItemFromParsingName(char* path, void* bind, Guid* iid, void** item);

    public static Task<SettingsFeature.FolderPick> Pick(IntPtr owner, string title, string? start)
    {
        var done = new TaskCompletionSource<SettingsFeature.FolderPick>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            try { done.TrySetResult(Run(owner, title, start)); }
            catch (Exception e) { done.TrySetResult(new(null, e.GetType().Name + ": " + e.Message)); }
        }) { IsBackground = true, Name = "folder dialog" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    static SettingsFeature.FolderPick Run(IntPtr owner, string title, string? start)
    {
        int hr = CoInitializeEx(null, 0x2 | 0x4);                          // single-threaded, no OLE1 DDE
        if (hr < 0) return Failed("Windows' COM did not start on its thread", hr);
        void* dlg = null, item = null;
        try
        {
            Guid c = Clsid, i = IidDialog, ii = IidItem;
            hr = CoCreateInstance(&c, null, 1 /* in this process */, &i, &dlg);
            if (hr < 0) return Failed("Windows did not make it", hr);
            var v = *(void***)dlg;
            uint opts;
            hr = ((delegate* unmanaged[Stdcall]<void*, uint*, int>)v[DlgGetOptions])(dlg, &opts);
            if (hr >= 0) hr = ((delegate* unmanaged[Stdcall]<void*, uint, int>)v[DlgSetOptions])(dlg, opts | PickFolders | ForceFileSystem | PathMustExist);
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
            if (hr == Cancelled) return new(null, null);
            if (hr < 0) return Failed("Windows did not show it", hr);
            hr = ((delegate* unmanaged[Stdcall]<void*, void**, int>)v[DlgGetResult])(dlg, &item);
            if (hr < 0 || item == null) return Failed("Windows did not say which folder", hr);
            char* name = null;
            hr = ((delegate* unmanaged[Stdcall]<void*, uint, char**, int>)(*(void***)item)[ItemName])(item, FileSysPath, &name);
            if (hr < 0 || name == null) return Failed("that place is not a folder on a disk", hr);
            string path = new(name);
            CoTaskMemFree(name);
            return new(path, null);
        }
        finally { Free(item); Free(dlg); CoUninitialize(); }
    }

    static void Free(void* p) { if (p != null) ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)p)[Release])(p); }

    static SettingsFeature.FolderPick Failed(string what, int hr) => new(null, $"{what}, error 0x{hr:X8}");
}
