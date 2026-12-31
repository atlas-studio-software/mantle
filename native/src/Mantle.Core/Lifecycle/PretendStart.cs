using System.Text.Json.Nodes;

namespace Mantle.Core.Lifecycle;

/// What a --test run writes down instead of starting an installer, for a screen test to read.
public static class PretendStart
{
    /// In the test run's own data folder.
    public const string FileName = "update-started.json";

    public static string Text(string file, string arguments, string folder)
        => new JsonObject { ["file"] = file, ["arguments"] = arguments, ["folder"] = folder }.ToJsonString();
}
