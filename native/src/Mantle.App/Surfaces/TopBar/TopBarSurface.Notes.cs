using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.TopBar;

// Lane daily-driver (docs/lanes/daily-driver-cut.md): the notes button follows notes.state (TOP-173), ui/topbar/topbar.js
// on Electron master 6f5735bb (:836 the listener, :168-169 the button; model.js:322-329 notesButton = Core's
// TopBarModel.NotesButton): the tooltip counts the notes, the button is pressed while the pad is open, and a failed
// save turns it amber with a dot (topbar.css:309-310). The pad itself is the notes feature's (NotesFeature).
internal sealed partial class TopBarSurface
{
    /// The last notes.state (NotesFeature.State); null until the feature answers (then the plain button).
    JsonObject? _notesView;

    /// From InstallMenus: notes.state is replayed (NotesFeature.cs:125), so the current state arrives at once.
    void InstallNotes()
    {
        _subs.Add(_ctx.On<JsonElement>("notes.state", st =>
        {
            _notesView = st.ValueKind == JsonValueKind.Object ? JsJson.FromElement(st) as JsonObject : null;
            RenderRight(); Fit();   // topbar.js:836 renderStats
        }));
    }

    /// topbar.css:310 .t.tool.bad::after: a 5 DIP warn dot 3 DIP right of the glyph.
    StackPanel NotesBadFace(UIElement glyph)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        row.Children.Add(glyph);
        row.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = Ib("topbar.tool.notes", "LgWarn"), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
