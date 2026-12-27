using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.App.Surfaces.TopBar;

// The Mantle menu's Layouts and Save layout… rows (TOP-037..044, SNAP-153..160): the last layouts.state, kept as it came.
// The rows are Core's TopBarModel.LayoutItems, the name box and click-again are TopBarMenu; nothing is drawn or timed here.
internal sealed partial class TopBarSurface
{
    JsonObject? _layouts;   // null = the layouts feature has said nothing yet: the rows say it is not running

    void InstallLayouts() => _subs.Add(_ctx.On<JsonElement>(Mantle.Core.Features.Layouts.LayoutsFeature.StateEvent, st =>
    {
        _layouts = st.ValueKind == JsonValueKind.Object ? JsonObject.Create(st) : null;
        RefreshTitles();
    }));
}
