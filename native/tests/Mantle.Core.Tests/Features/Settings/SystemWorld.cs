using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>A made-up Windows and Mantle for System's small pages. It remembers every change, as the real ones do.</summary>
sealed class SystemWorld
{
    public JsonObject Multi = Parse("""
        {"ok":true,"rows":{},"projecting":{"available":false,"writable":false,"why":"Wireless Display is not installed"},"remoteDesktop":{"on":false,"writable":true,"why":null}}
        """);
    public JsonObject Notify = Parse("""
        {"ok":true,"globals":{"toasts":{"on":true},"sound":{"on":true},"lockScreen":{"on":false},"criticalLock":{"on":true}},
         "dnd":{"on":false,"writable":true,"why":null},"rules":{"writable":false,"why":"the rules are kept where Mantle cannot read them"},
         "focus":{"active":false,"writable":true,"why":null},"appsWhy":null,
         "apps":[{"app":"Vendor.Mail","name":"Mail","enabled":true,"banner":true,"center":true,"priority":0,"sound":true},
                 {"app":"vendor.unnamed","name":null,"enabled":false,"banner":false,"center":false,"priority":99,"sound":null}]}
        """);
    public JsonObject Mantle = Parse("""
        {"ok":true,"features":[],"switcher":{"ok":true,"altTab":true,"altTabLive":true,"altTabReason":"Alt+Tab is Mantle's","winKeys":true,"winKeysLive":true,"winKeysReason":"Win+N opens Mantle's notifications"}}
        """);
    public string Toasts = """{"ok":true,"on":true,"accessOk":true,"covered":2,"status":{"line":"Banners: Mantle","why":"","tone":"ok"}}""";
    public FakeRoad Road { get; } = new();

    public SystemWorld()
    {
        foreach (var k in new[] { "snap", "snapFlyout", "snapBar", "snapAssist", "snapGroups", "snapFill", "jointResize", "shake", "clipboardHistory", "clipboardSync", "clipboardAutoSync" }) Row(k, true);
        Row("desktopsTaskbar", 1); Row("desktopsAltTab", 0); Row("altTabTabs", 3); Row("nearbySharing", 0);
        foreach (var f in new[] { "snap", "taskview", "clipboard", "toasts" }) Feature(f);
        Road.Answer("sysmulti.get", _ => Multi.ToJsonString()).Answer("sysnotify.get", _ => Notify.ToJsonString())
            .Answer("settings.mantle", _ => Mantle.ToJsonString()).Answer("toasts.state", _ => Toasts)
            .Answer("sysmulti.set", a => { ((JsonObject)Multi["rows"]![(string)a!["key"]!]!)["value"] = a["value"]!.DeepClone(); return new JsonObject { ["ok"] = true, ["value"] = a["value"]!.DeepClone() }.ToJsonString(); })
            .Answer("sysmulti.clearClipboard", """{"ok":true}""")
            .Answer("system.remoteDesktop", a => { Multi["remoteDesktop"]!["on"] = (bool)a!["on"]!; return Said("on", (bool)a["on"]!); })
            .Answer("settings.enable", a => { var f = FeatureNode((string)a!["feature"]!); f["enabled"] = (bool)a["on"]!; return new JsonObject { ["ok"] = true, ["feature"] = f.DeepClone() }.ToJsonString(); })
            .Answer("settings.switcher", a => { foreach (var (k, v) in a!) Mantle["switcher"]![k] = v!.DeepClone(); return new JsonObject { ["ok"] = true, ["switcher"] = Mantle["switcher"]!.DeepClone() }.ToJsonString(); })
            .Answer("settings.openWindows", """{"ok":true}""")
            .Answer("sysnotify.set", a => { Notify["globals"]![(string)a!["key"]!]!["on"] = (bool)a["on"]!; return Said("on", (bool)a["on"]!); })
            .Answer("sysnotify.dnd", a => { Notify["dnd"]!["on"] = (bool)a!["on"]!; return Said("on", (bool)a["on"]!); })
            .Answer("sysnotify.focus", a => { Notify["focus"]!["active"] = (bool)a!["on"]!; return Said("active", (bool)a["on"]!); })
            .Answer("sysnotify.app", a => { App((string)a!["app"]!)[(string)a["key"]!] = a["value"]!.DeepClone(); return """{"ok":true}"""; });
    }

    public JsonObject App(string app) => (JsonObject)((JsonArray)Notify["apps"]!).First(x => (string)x!["app"]! == app)!;
    public JsonObject FeatureNode(string name) => (JsonObject)((JsonArray)Mantle["features"]!).First(x => (string)x!["name"]! == name)!;
    public void Row(string key, JsonNode value, string? why = null)
        => Multi["rows"]![key] = new JsonObject { ["value"] = value, ["writable"] = why == null, ["why"] = why };
    public void Feature(string name, bool ok = true, string? reason = null)
        => ((JsonArray)Mantle["features"]!).Add(new JsonObject { ["name"] = name, ["label"] = name, ["enabled"] = true, ["ok"] = ok, ["running"] = true, ["reason"] = reason });
    static string Said(string key, bool value) => new JsonObject { ["ok"] = true, [key] = value }.ToJsonString();
    public static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;
}
