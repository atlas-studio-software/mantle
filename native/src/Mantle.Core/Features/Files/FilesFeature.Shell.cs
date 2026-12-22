namespace Mantle.Core.Features.Files;

public sealed partial class FilesFeature
{
    void ShellCommands()
    {
        foreach (string v in new[] { "search", "thumbs", "preview", "drag", "handlers", "openwith", "openwithdialog", "verbs", "verb", "copypath", "zip", "unzip", "terminal", "hash" })
            Cmd(v, (_, _) => V(No(NotYet)));
    }
}
