using System.Collections.Generic;
using System.Text.Json;

namespace Mantle.Core.Features.Files;

public sealed partial class FilesFeature
{
    sealed class OpInfo { public required string Op; public List<string> Dirs = new(); }
    FilesPaths.Sandbox _sandbox = new(null, "no sandbox was given");
    string? UndoLabel => null;
    string? RedoLabel => null;
    const string NotYet = "this part of Mantle Files is not built yet; use File Explorer for it";

    void OpCommands()
    {
        _sandbox = _h.Sandbox ?? _sandbox;
        foreach (string v in new[] { "op", "conflicts", "undo", "redo", "clip", "clipinfo", "paste", "drop", "recycle" }) Cmd(v, (_, _) => V(No(NotYet)));
    }
    void OpDone(Job j, JsonElement m) => _jobs.Remove(j.Id);
}
