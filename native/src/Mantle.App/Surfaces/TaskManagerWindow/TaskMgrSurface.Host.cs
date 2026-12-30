using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Screenshot;
using Mantle.Core.Features;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Helper;
using Mantle.Core.Features.TaskManager.Kit;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// What the task manager's shell may use of this PC. This is the ONE place its host is made: the helper program, the settings and
// the pictures through the feature (they live on the host's thread), the rest here.
internal sealed partial class TaskMgrSurface
{
    TaskShell MakeShell()
    {
        var f = TaskMgrFeature.Current ?? throw new SaidException("the task manager's feature is not running");
        var clock = new HostClock(null, SynchronizationContext.Current ?? new DispatcherQueueSynchronizationContext(_ctx.Dispatcher));
        return new TaskShell(new TaskShellHost(f.CallAsync, clock)
        {
            Load = f.LoadChoice,
            Save = f.SaveChoiceAsync,
            TakeLast = f.TakeLastSeen,
            KeepLast = f.KeepLastSeen,
            Icon = f.IconAsync,
            Log = f.Say,
            Test = _ctx.Test,
            MantlePid = Environment.ProcessId,
            Open = (what, arg) => OpenOutsideAsync(f, what, arg),
            InFiles = InFilesAsync,
            Minimize = MinimizeWindow,
            InFront = TaskView.TaskViewOverlay.InFront,
            Browse = () => RunFileBox.PickAsync(_hwnd, _ctx.Test),
        }.WithAdminHelper());
    }

    /// A file's path opens its folder in Mantle Files with the file chosen.
    async ValueTask<string?> InFilesAsync(string path) =>
        TaskMgrFeature.FilesWhy(await _ctx.CallAsync("files.open", new System.Text.Json.Nodes.JsonObject { ["path"] = path, ["via"] = "the task manager" }).ConfigureAwait(true));

    void MinimizeWindow() { if (_win?.AppWindow.Presenter is OverlappedPresenter p) p.Minimize(); }

    /// Null when Windows took it, else why not, without the path or the address.
    async ValueTask<string?> OpenOutsideAsync(TaskMgrFeature f, Outside what, string arg)
    {
        if (_ctx.Test) return "a test Mantle opens nothing";
        switch (what)
        {
            case Outside.Run: return await f.StartAsync(arg).ConfigureAwait(true);
            case Outside.Reveal: return await ShotOpen.InFolder(arg).ConfigureAwait(true);
            case Outside.Copy:
                try { await new ShotClipboard(a => _ctx.Dispatcher.TryEnqueue(() => a())).WriteTextAsync(arg).ConfigureAwait(true); return null; }
                catch (InvalidOperationException e) { return PlatformWords.Why(e); }
            case Outside.Url: return await Task.Run(() => OpenUrl(arg)).ConfigureAwait(true);
            default: return "this Mantle cannot do that yet";
        }
    }

    static string? OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return "that is not a web address";
        try { using var p = Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); return null; }
        catch (Win32Exception e) { return PlatformWords.Windows(e.NativeErrorCode); }
        catch (Exception e) { return $"Windows would not open it ({PlatformWords.Why(e)})"; }
    }
}
