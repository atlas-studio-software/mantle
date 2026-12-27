using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Shell.Popups;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Mantle.App.Surfaces.Bar.Frame;

/// What the bar puts into a command that the user pressed for: during a rest (a game) only such a call wakes the feature it
/// asks, and the feature stays awake until the panel it is for closes (RestRule, FeatureHost.Guests.cs). Outside a rest
/// nothing reads it. UI thread.
internal static class BarPress
{
    static readonly HashSet<string> Used = new(StringComparer.Ordinal);

    /// The bar's own panels, told apart from the surfaces and the features of the same name.
    static string Panel(string key) => "bar:" + key;

    static JsonObject Marked(JsonObject? args)
    {
        args ??= new JsonObject();
        args[RestRule.PressField] = RestRule.PressBar;
        return args;
    }

    /// For the open pop-up <paramref name="key"/> of the bar: the feature stays awake until that pop-up closes.
    public static JsonObject For(string key, JsonObject? args = null)
    {
        Used.Add(key);
        args = Marked(args);
        args[RestRule.PanelField] = Panel(key);
        return args;
    }

    /// For a window that is a surface of its own (Mantle Settings, the app volumes): awake until that surface closes.
    public static JsonObject Opens(string surface, JsonObject? args = null)
    {
        args = Marked(args);
        args[RestRule.PanelField] = surface;
        return args;
    }

    /// Just the press: what it opens is named by the command itself (surface.toggle).
    public static JsonObject Only(JsonObject args) => Marked(args);

    /// The pop-up closed: the features' host is told once, and only when the pop-up asked a feature for something.
    public static JsonObject? Closed(string key) => Used.Remove(key) ? new JsonObject { [RestRule.PanelField] = Panel(key) } : null;

    /// The button looks pressed until what it opens is there: during a game that is made first, which takes a moment.
    /// Then it looks as the pointer has it: lit while the pointer is still on it (the button gets no new enter to light it).
    public static async Task Hold(ButtonBase button, Task opening)
    {
        if (opening.IsCompleted) return;
        VisualStateManager.GoToState(button, "Pressed", true);
        try { await opening; }
        finally { if (!UiExitGate.App.Closed) VisualStateManager.GoToState(button, button.IsPointerOver ? "PointerOver" : "Normal", true); }
    }
}
