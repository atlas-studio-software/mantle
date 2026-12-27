using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

// Enable and disable, and the small things of a row.
public sealed partial class StartupPage
{
    private const string EnableDo = "enable", DisableDo = "disable", RevealDo = "reveal", WebDo = "search", PropsDo = "props";
    private const string Pick = "choose an app first", NoPath = "Windows did not say where its file is", Waiting = "Mantle is still waiting for the last one";

    public override IReadOnlyList<PageCommand> Commands
    {
        get
        {
            var r = _table.SelectedRow;
            var on = r is { Enabled: true };
            return new[]
            {
                new PageCommand(on ? DisableDo : EnableDo, on ? "Disable" : "Enable", on ? SysIcons.Disable : SysIcons.Enable) { Off = Off(r, on ? "Disable" : "Enable") },
                new PageCommand(PropsDo, "Properties", SysIcons.Props) { Off = r is null ? $"Properties ({Pick})" : r.Path is null ? NoPath : null },
            };
        }
    }

    private string? Off(StartupRow? r, string label) => r is null ? $"{label} ({Pick})" : _says.Busy(r.Key) ? $"{label} ({Waiting})" : null;

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row)
    {
        if ((row as TableItem<StartupRow>)?.Row is not { } r) return Array.Empty<MenuItem>();
        var label = r.Enabled ? "Disable" : "Enable";
        var noPath = r.Path is null ? NoPath : null;
        return new[]
        {
            new MenuItem(label, r.Enabled ? DisableDo : EnableDo) { Off = Off(r, label) },
            MenuItem.Separator,
            new MenuItem("Open file location", RevealDo) { Off = noPath },
            new MenuItem("Search online", WebDo),
            new MenuItem("Properties", PropsDo) { Off = noPath },
        };
    }

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        if (id is not (EnableDo or DisableDo or RevealDo or WebDo or PropsDo)) return OpAnswer.No(TaskCalls.NoCommand(id));
        // the row as it is now, not as it was when a menu was opened
        if (((row is null ? _table.Selected : _table[row.Key]) as TableItem<StartupRow>)?.Row is not { } r)
            return OpAnswer.No(row is null ? $"{(id == PropsDo ? "Properties" : "Startup apps")} ({Pick})" : "That startup app is no longer in the list.");
        switch (id)
        {
            case WebDo: return await Shell.OutsideAsync(Outside.Url, ServicesPage.SearchUrl(r.Name), "The search did not open").ConfigureAwait(true);
            case EnableDo or DisableDo:
                // the list changed under an open menu: it is already so
                if (r.Enabled == (id == EnableDo)) return OpAnswer.Yes;
                return await SwitchAsync(r, id == EnableDo).ConfigureAwait(true);
        }
        if (r.Path is not { } path) return OpAnswer.No(NoPath);
        return id == RevealDo ? await Shell.OutsideAsync(Outside.Reveal, path, "The file location did not open").ConfigureAwait(true)
            : await Shell.OpAsync(new Op("taskmgr.properties", new JsonObject { ["path"] = path }) { Head = "Properties did not open" }).ConfigureAwait(true);
    }

    private ValueTask<OpAnswer> SwitchAsync(StartupRow r, bool on) => _says.DoAsync(r.Key,
        new SysOp("startup.set", () => new JsonObject { ["item"] = r.Item, ["on"] = on }, TimeSpan.FromSeconds(6))
        {
            Head = on ? "Not enabled" : "Not disabled", Busy = on ? "Enabling..." : "Disabling...", Done = on ? "Enabled" : "Disabled",
            Dry = said => said ?? (on ? "Test Mantle: not enabled." : "Test Mantle: not disabled."),
            Helper = false, Look = Refused, After = () => _ = Shell.RefreshAsync(),
        });

    /// An entry of every user of the PC: only an administrator changes it, and Mantle's helper does not. A dry run
    /// says that in "wouldRefuse", with ok. There is nothing to set up for it, so it is not offered.
    private static OpAnswer Refused(OpAnswer a)
    {
        var would = Json.Str(a.Result, "wouldRefuse");
        if (!a.NeedsAdmin && would is null) return a;
        var said = (would ?? a.Reason ?? "").TrimEnd('.', ' ');
        return a with
        {
            Ok = false, NeedsAdmin = false, Setup = false,
            Reason = (said.Length > 0 ? said : "Windows needs administrator rights for this entry")
                + ". It is a startup entry for every user of this PC: Mantle's administrator helper does not change those, so it can only be changed as an administrator.",
        };
    }
}
