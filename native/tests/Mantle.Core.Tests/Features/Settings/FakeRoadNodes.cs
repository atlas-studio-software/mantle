using System;
using System.Text.Json.Nodes;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>For a made-up PC that is itself JSON: an answer may be a node, not only its text.</summary>
static class FakeRoadNodes
{
    public static FakeRoad Answer(this FakeRoad road, string name, Func<JsonObject, JsonNode> node) => road.Answer(name, a => node(a ?? new JsonObject()).ToJsonString());
}
