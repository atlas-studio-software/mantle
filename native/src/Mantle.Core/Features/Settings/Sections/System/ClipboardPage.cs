using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Clipboard (system.js renderClipboard).</summary>
[PageOf("system")]
public static class ClipboardPage
{
    public static PageDef Page => new("clipboard", "Clipboard")
    {
        Order = 100, Icon = "clipboard", Help = "Cut and copy history, sync, clear",
        Reads = [SystemRows.Multi, SystemRows.Mantle],
        Groups =
        [
            new("Mantle",
                SystemRows.Feature("system.clipboard.mantle", "clipboard", "Mantle's clipboard history (Win+V)", "Mantle keeps what you copy and Win+V shows it") with
                    { SearchLabel = "Mantle's clipboard history", Keywords = "win+v" }),
            new("Windows",
                SystemRows.Toggle("system.clipboard.history", "clipboardHistory", "Windows clipboard history", "Windows' own history (Mantle's Win+V keeps its own)") with
                    { SearchLabel = "Clipboard history", Keywords = "win+v copy paste", Uris = ["ms-settings:clipboard"] },
                SystemRows.Toggle("system.clipboard.sync", "clipboardSync", "Share across your devices", "Needs a Microsoft account; the sync itself is Microsoft's service"),
                SystemRows.Toggle("system.clipboard.autoSync", "clipboardAutoSync", "Automatically sync text that I copy"),
                new ButtonRow("system.clipboard.clear", "Clear Windows' clipboard data")
                {
                    Help = "Everything except pinned items", Text = "Clear", Write = Write.Verb("sysmulti.clearClipboard", _ => new JsonObject()),
                    SearchLabel = "Clear clipboard data", Keywords = "clear copy",
                }),
        ],
    };
}
