using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.State;

namespace Mantle.Core.Features.JumpList;

/// <summary>The switch of lib/features/jumplist.js. The menu and its lists are the bar's (<see cref="JumpListService"/>); switched
/// off, the menu still opens, pins and closes, and says why it has no list. It has no options of its own, so it never opens
/// <c>features\jumplist.json</c>, which is the bar's pin list.</summary>
[Feature(Name, "Jump lists (right-click an app on the bar)", true)]
public sealed class JumpListFeature : IFeature
{
    public const string Name = "jumplist";

    /// The switch in the shell state; on until the state has said otherwise.
    public static bool On(IReadOnlyDictionary<string, FeaturePiece>? features) => features == null || !features.TryGetValue(Name, out var f) || f.On;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        ctx.OnEnabled(on => ctx.Log(on ? "switched on: the bar's menu shows jump lists" : "switched off: the bar's menu says so and asks Windows for no list"));
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop) => ValueTask.CompletedTask;
}
