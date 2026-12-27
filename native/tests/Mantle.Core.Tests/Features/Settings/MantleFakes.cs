using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>What <c>settings.mantle</c> answers, made from Mantle's real catalog through the feature's own writer, and
/// remembering every change as Mantle does.</summary>
sealed class MantleFakes
{
    readonly List<FeatureInfo> _all;
    readonly JsonObject _switcher = Node("""{"ok":true,"reason":null,"altTab":true,"winKeys":true,"altTabLive":true,"winKeysLive":true,"altTabReason":"","winKeysReason":""}""");
    public JsonObject KeepReady { get; set; } = Node("""{"ok":true,"reason":null,"rows":[]}""");
    public FakeRoad Road { get; } = new();

    public MantleFakes(params string[] names) : this(Catalogs.Features.Where(d => names.Contains(d.Name)).Select(d => Info(d))) { }
    public MantleFakes(IEnumerable<FeatureInfo> features)
    {
        _all = features.ToList();
        Road.Answer("settings.mantle", _ => Answer().ToJsonString())
            .Answer("features.list", _ => FeatureCommands.ListJson(_all).GetRawText())
            .Answer("settings.enable", a =>
            {
                var i = At(a!); _all[i] = _all[i] with { Enabled = a!["on"]!.GetValue<bool>(), Running = a["on"]!.GetValue<bool>(), Keys = a["on"]!.GetValue<bool>() };
                return new JsonObject { ["ok"] = true, ["reason"] = null, ["feature"] = SettingsModel.FeatureView(_all[i]) }.ToJsonString();
            })
            .Answer("settings.option", a =>
            {
                var i = At(a!); var options = _all[i].Options.ToList(); var o = options.FindIndex(x => x.Key == a!["key"]!.GetValue<string>());
                var value = SettingsModel.Parse(a!["value"]?.ToJsonString() ?? "null");
                var set = FeatureOptions.Check(options[o].Option, value);
                if (!set.Ok) return new JsonObject { ["ok"] = false, ["reason"] = set.Reason }.ToJsonString();
                options[o] = options[o] with { Value = set.Reset ? options[o].Default : set.Value, IsDefault = set.Reset || set.Value.GetRawText() == options[o].Default.GetRawText() };
                _all[i] = _all[i] with { Options = options };
                return new JsonObject { ["ok"] = true, ["option"] = new JsonObject { ["value"] = JsonNode.Parse(options[o].Value.GetRawText()) } }.ToJsonString();
            })
            .Answer("settings.switcher", a =>
            {
                foreach (var (k, v) in a!) { _switcher[k] = v!.DeepClone(); _switcher[k + "Live"] = v!.DeepClone(); }
                return new JsonObject { ["ok"] = true, ["reason"] = null, ["switcher"] = _switcher.DeepClone() }.ToJsonString();
            })
            .Answer("settings.keepReady", a =>
            {
                KeepReady["rows"]!.AsArray().Single(r => r!["surface"]!.GetValue<string>() == a!["surface"]!.GetValue<string>())!["on"] = a!["on"]!.DeepClone();
                return new JsonObject { ["ok"] = true, ["on"] = a["on"]!.DeepClone() }.ToJsonString();
            });
    }

    public FeatureInfo this[string name] { get => _all[At(name)]; set => _all[At(name)] = value; }
    public MantleFakes Switcher(Action<JsonObject> change) { change(_switcher); return this; }
    public JsonObject Answer() => new()
    {
        ["ok"] = true, ["features"] = new JsonArray(_all.Select(f => (JsonNode?)SettingsModel.FeatureView(f)).ToArray()), ["switcher"] = _switcher.DeepClone(),
        ["keepReady"] = KeepReady.DeepClone(), ["shortcuts"] = SettingsModel.Shortcuts(_all, SettingsModel.Parse(_switcher.ToJsonString())),
    };

    int At(JsonObject a) => At(a["feature"]!.GetValue<string>());
    int At(string name) => _all.FindIndex(f => f.Name == name);

    /// A feature as it is on a new PC: on when its default is, running, holding its keys, every option at its default.
    public static FeatureInfo Info(FeatureDescriptor d) => new(d.Name, d.Label, d.Chords, d.Observe, d.DefaultOn, true, "", d.DefaultOn, false, null,
        [], true, true, "", null, d.Options.Select(o => new OptionView(o.Key, o.Label, o.Help ?? "", o.Kind.ToString().ToLowerInvariant(), FeatureOptions.DefaultValue(o), FeatureOptions.DefaultValue(o), true, null, o)).ToArray());
    static JsonObject Node(string json) => JsonNode.Parse(json)!.AsObject();
}
