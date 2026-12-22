using System.Text.Json;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// What the window can do to files. Every one is a Core command; the window itself never writes to a disk.
internal sealed partial class FilesWindow
{
    void TakeUndo(JsonElement e) { }
    void OpEvent(string name, JsonElement e) { }
    bool OpKey(VK key, bool ctrl, bool shift) => false;
    void CloseMenus() { }
}
