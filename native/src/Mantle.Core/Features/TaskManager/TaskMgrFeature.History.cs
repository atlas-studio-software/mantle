using System;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager.Pages;

namespace Mantle.Core.Features.TaskManager;

// App history's own record goes on while its page is not on screen. InstallAsync starts it; a stop ends it.
public sealed partial class TaskMgrFeature
{
    internal void StartHistory() => new HistoryKeeper
    {
        Clock = _clock, Load = () => LoadChoice(AppRecord.SaveKey), Log = m => _ctx.Log(m),
        Visible = () => _visible && !_minimized, Paused = () => !_ctx.Enabled, Stopped = () => _stopped,
        Save = async node => (await _ctx.Settings.SetAsync(AppRecord.SaveKey, node).ConfigureAwait(true)).Ok,
        Read = async () =>
        {
            var r = await _ctx.Platform.CallAsync("taskmgr.snapshot", new JsonObject(), TimeSpan.FromSeconds(5)).ConfigureAwait(true);
            return r.Ok ? TaskSnapshot.Parse(r.Result) : null;
        },
    }.Start();
}
