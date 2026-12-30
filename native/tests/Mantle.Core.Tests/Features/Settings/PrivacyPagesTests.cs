using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Privacy &amp; security on a made-up PC (Electron: ui/settings/sections/privacy.test.js).</summary>
public partial class PrivacyPagesTests
{
    static JsonNode J(string s) => JsonNode.Parse(s)!;
    const string Declined = """{"ok":false,"cancelled":true,"reason":"declined"}""", Broke = """{"ok":false,"reason":"the made-up store is locked"}""";

    // ---- the switches: a PC that remembers what it is told ----
    static JsonNode Switches() => J("""
        {"ok":true,"values":{"advertisingId":{"on":false,"set":true},"languageList":{"on":true,"set":true},"appLaunchTracking":{"on":true,"set":true},"suggestedContent":{"on":true,"set":true},
         "settingsNotifications":{"on":true,"set":true},"onlineSpeech":{"on":false,"set":true},"inkingDictionary":{"on":true,"set":true},"improveInking":{"on":false,"set":true},"tailored":{"on":false,"set":true},
         "cloudSearchMsa":{"on":true,"set":true},"cloudSearchWork":{"on":true,"set":true},"searchHistory":{"on":true,"set":true},"searchHighlights":{"on":true,"set":true},
         "voiceActivation":{"on":true,"set":true},"voiceLock":{"on":false,"set":true},"endTask":{"on":false,"set":true},"developerMode":{"on":false},
         "diagLevel":{"value":"required","why":"Windows keeps this for the whole PC"},"feedback":{"value":"auto"},"safeSearch":{"value":"moderate"},"activity":{"on":null,"why":"Windows keeps this itself"}}}
        """);

    static (PageTest T, FakeRoad Road, JsonNode Pc) Open(PageDef page, Action<JsonNode>? edit = null)
    {
        var pc = Switches(); edit?.Invoke(pc["values"]!);
        var road = new FakeRoad().Answer("privacy.settings", _ => pc.DeepClone()).Answer("privacy.set", a =>
        {
            string key = a["key"]!.GetValue<string>();
            pc["values"]![key]![key is "feedback" or "safeSearch" ? "value" : "on"] = a["value"]!.DeepClone();
            return J("""{"ok":true}""");
        }).Answer("privacy.developerMode", a => { pc["values"]!["developerMode"]!["on"] = a["on"]!.DeepClone(); return J("""{"ok":true}"""); });
        return (PageTest.Open("privacy", page, road), road, pc);
    }

    static readonly Dictionary<string, PageDef> SwitchPages = new()
    {
        ["general"] = PrivacyGeneralPage.Page, ["speech"] = PrivacySpeechPage.Page, ["inking"] = PrivacyInkingPage.Page, ["diagnostics"] = PrivacyDiagnosticsPage.Page,
        ["search"] = PrivacySearchPage.Page, ["voice-activation"] = PrivacyVoicePage.Page, ["developers"] = PrivacyDevelopersPage.Page,
    };

    [Theory]
    [InlineData("general", "advertising-id", "advertisingId", "Let apps show me personalized ads by using my advertising ID", "Apps see an ID Windows gives you instead of your name")]
    [InlineData("general", "language-list", "languageList", "Let websites show me locally relevant content by accessing my language list", "Websites read the languages you added to Windows")]
    [InlineData("general", "app-launch", "appLaunchTracking", "Let Windows improve Start and search results by tracking app launches", "Start and search list the apps you open most")]
    [InlineData("general", "suggested", "suggestedContent", "Show me suggested content in the Settings app", "Suggestions and tips in Windows Settings")]
    [InlineData("general", "notifications", "settingsNotifications", "Show me notifications in the Settings app", "Account notices in Windows Settings")]
    [InlineData("speech", "online", "onlineSpeech", "Online speech recognition", "Use your voice for apps that use Microsoft's cloud speech recognition")]
    [InlineData("inking", "dictionary", "inkingDictionary", "Custom inking and typing dictionary", "Uses your typing history and handwriting to make a personal dictionary for better suggestions")]
    [InlineData("diagnostics", "inking", "improveInking", "Improve inking and typing", "Send optional inking and typing diagnostic data to Microsoft")]
    [InlineData("diagnostics", "tailored", "tailored", "Tailored experiences", "Let Microsoft use your diagnostic data for tips, ads and recommendations")]
    [InlineData("search", "cloud-msa", "cloudSearchMsa", "Microsoft account", "Let search show results from OneDrive, Outlook and other Microsoft services")]
    [InlineData("search", "cloud-work", "cloudSearchWork", "Work or school account", "Let search show results from SharePoint, OneDrive for work and Outlook")]
    [InlineData("search", "history", "searchHistory", "Search history on this device", "Improves search results with your search history on this PC")]
    [InlineData("search", "highlights", "searchHighlights", "Show search highlights", "Content suggestions in the search box and search home")]
    [InlineData("voice-activation", "apps", "voiceActivation", "Let apps access voice activation services", "Apps can listen for their keyword, like \"Hey Copilot\"")]
    [InlineData("voice-activation", "locked", "voiceLock", "Let apps use voice activation when the device is locked", "Only while \"Let apps access voice activation services\" is on")]
    [InlineData("developers", "end-task", "endTask", "End task", "Show End task when you right-click an app on the taskbar")]
    public void A_switch_shows_what_windows_keeps_and_writes_its_own_key(string page, string row, string key, string label, string help)
    {
        string id = "privacy." + page + "." + row;
        var (t, road, pc) = Open(SwitchPages[page]); using var _ = t;
        bool was = pc["values"]![key]!["on"]!.GetValue<bool>();
        Assert.Equal((label, help, was, false, false), (t[id].Label, t[id].Help, t[id].Value.On, t[id].Disabled, t[id].Shield));
        int reads = road.Count("privacy.settings");
        t.Page.Change(id, !was);
        Assert.Equal("privacy.set " + new JsonObject { ["key"] = key, ["value"] = !was }.ToJsonString(), road.Last("privacy.set"));
        t.AdvanceMs(300);
        Assert.True(road.Count("privacy.settings") > reads);
        Assert.Equal((!was, 1), (t[id].Value.On, road.Count("privacy.set")));
    }

    [Theory]
    [InlineData("""{"on":true,"locked":"a policy on this PC sets it"}""", true, true, "Read only here: a policy on this PC sets it", null)]
    [InlineData("""{"on":null}""", false, false, null, "Not set yet: Windows stores a choice the first time it is switched")]
    [InlineData(null, false, true, "Windows did not report this switch", null)]
    public void A_switch_a_policy_holds_or_windows_never_stored_says_so(string? now, bool on, bool off, string? reason, string? info)
    {
        var (t, _, _) = Open(PrivacyGeneralPage.Page, v => { if (now == null) v.AsObject().Remove("advertisingId"); else v["advertisingId"] = J(now); }); using var _ = t;
        var row = t["privacy.general.advertising-id"];
        Assert.Equal((on, off, reason, info), (row.Value.On, row.Disabled, row.Reason, row.Info));
        Assert.False(t["privacy.general.language-list"].Disabled);
    }

    [Fact]
    public void A_refused_switch_springs_back_and_an_unread_page_is_greyed()
    {
        var (t, road, _) = Open(PrivacyGeneralPage.Page); using var _ = t;
        road.Answer("privacy.set", Broke);
        t.Page.Change("privacy.general.advertising-id", true);
        Assert.Equal((false, "the made-up store is locked"), (t["privacy.general.advertising-id"].Value.On, t["privacy.general.advertising-id"].Reason));
        using var u = PageTest.Open("privacy", PrivacySearchPage.Page, new FakeRoad().Answer("privacy.settings", Broke));
        foreach (string id in new[] { "safesearch", "cloud-msa", "cloud-work", "history", "highlights" })
            Assert.Equal((true, "These settings could not be read: the made-up store is locked"), (u["privacy.search." + id].Disabled, u["privacy.search." + id].Reason));
    }

    [Fact]
    public void The_locked_screen_switch_waits_for_voice_activation()
    {
        var (t, _, _) = Open(PrivacyVoicePage.Page); using var _ = t;
        const string A = "privacy.voice-activation.apps", L = "privacy.voice-activation.locked";
        Assert.False(t[L].Disabled);
        t.Page.Change(A, false); t.AdvanceMs(300);
        Assert.Equal((true, "Read only while \"Let apps access voice activation services\" is off"), (t[L].Disabled, t[L].Reason));
        t.Page.Change(A, true); t.AdvanceMs(300);
        Assert.False(t[L].Disabled);
    }

    [Theory]
    [InlineData("security", "Security only (Enterprise)")]
    [InlineData("required", "Required diagnostic data only")]
    [InlineData("optional", "Optional diagnostic data: sent")]
    [InlineData(null, "Not reported")]
    public void The_diagnostic_level_is_only_shown(string? level, string says)
    {
        var (t, _, _) = Open(PrivacyDiagnosticsPage.Page, v => v["diagLevel"] = new JsonObject { ["value"] = level, ["why"] = "a policy sets it" }); using var _ = t;
        Assert.Equal((says, "Read only here: a policy sets it"), (t["privacy.diagnostics.level"].Value.Text, t["privacy.diagnostics.level"].Info));
    }

    [Fact]
    public void Feedback_is_picked_from_windows_own_five_and_a_custom_one_is_named()
    {
        const string F = "privacy.diagnostics.feedback";
        var (t, road, _) = Open(PrivacyDiagnosticsPage.Page, v => v["feedback"]!["value"] = "custom"); using var _ = t;
        Assert.Equal("custom", t[F].Value.Text);
        Assert.Equal(["Automatically (Recommended)", "Always", "Once a day", "Once a week", "Never", "Custom (set by another program)"], t[F].Options.Select(o => o.Label));
        t.Page.Change(F, "never"); t.AdvanceMs(300);
        Assert.Equal("""privacy.set {"key":"feedback","value":"never"}""", road.Last("privacy.set"));
        Assert.Equal(("never", 5), (t[F].Value.Text, t[F].Options.Count));
        var (l, _, _) = Open(PrivacyDiagnosticsPage.Page, v => v["feedback"] = J("""{"value":"day","locked":"a policy on this PC sets it"}""")); using var _2 = l;
        Assert.Equal((true, "Read only here: a policy on this PC sets it", "day"), (l[F].Disabled, l[F].Reason, l[F].Value.Text));
        var (n, _, _) = Open(PrivacyDiagnosticsPage.Page, v => v["feedback"] = J("{}")); using var _3 = n;
        Assert.Equal((true, "Windows did not report it"), (n[F].Disabled, n[F].Reason));
    }

    [Fact]
    public void Safesearch_is_picked_from_three()
    {
        const string S = "privacy.search.safesearch";
        var (t, road, _) = Open(PrivacySearchPage.Page); using var _ = t;
        Assert.Equal(["Strict", "Moderate", "Off"], t[S].Options.Select(o => o.Label));
        t.Page.Change(S, "strict"); t.AdvanceMs(300);
        Assert.Equal(("""privacy.set {"key":"safeSearch","value":"strict"}""", "strict"), (road.Last("privacy.set"), t[S].Value.Text));
        var (n, _, _) = Open(PrivacySearchPage.Page, v => v.AsObject().Remove("safeSearch")); using var _2 = n;
        Assert.Equal((true, "Windows did not report SafeSearch"), (n[S].Disabled, n[S].Reason));
    }

    [Fact]
    public void Activity_history_and_automatic_downloads_are_only_shown()
    {
        const string A = "privacy.activity.store";
        var (t, _, _) = Open(PrivacyActivityPage.Page); using var _ = t;
        Assert.Equal(("Kept by Windows", "Read only here: Windows keeps this itself"), (t[A].Value.Text, t[A].Info));
        var (off, _, _) = Open(PrivacyActivityPage.Page, v => v["activity"] = J("""{"on":false,"why":"a policy turns it off"}""")); using var _2 = off;
        Assert.Equal(("Off", Tone.Warn, "Read only here: a policy turns it off"), (off[A].Value.Text, off[A].Tone, off[A].Info));
        using var bad = PageTest.Open("privacy", PrivacyActivityPage.Page, new FakeRoad().Answer("privacy.settings", Broke));
        Assert.Equal("It could not be read: the made-up store is locked", bad[A].Reason);
        var road = new FakeRoad();
        using var d = PageTest.Open("privacy", PrivacyFileDownloadsPage.Page, road);
        Assert.Equal("Kept by Windows", d["privacy.file-downloads.allow"].Value.Text);
        Assert.Equal("Read only here: Windows keeps the list of apps you blocked from downloading cloud files inside its own Settings, with no documented setting another program may read or change",
            d["privacy.file-downloads.allow"].Info ?? d["privacy.file-downloads.allow"].Reason);
        Assert.Empty(road.Calls);
    }

    [Fact]
    public void Developer_mode_asks_the_administrator_once_and_springs_back_when_declined()
    {
        const string D = "privacy.developers.mode";
        var (t, road, _) = Open(PrivacyDevelopersPage.Page); using var _ = t;
        Assert.Equal((false, true), (t[D].Value.On, t[D].Shield));
        t.Page.Change(D, true); t.AdvanceMs(300);
        Assert.Equal(("""privacy.developerMode {"on":true}""", true, 1), (road.Last("privacy.developerMode"), t[D].Value.On, road.Count("privacy.developerMode")));
        road.Answer("privacy.developerMode", Declined);
        t.Page.Change(D, false); t.AdvanceMs(300);
        Assert.Equal((true, "You said no to the administrator prompt; nothing changed."), (t[D].Value.On, t[D].Info?.Split('\n')[0]));
        var (n, _, _) = Open(PrivacyDevelopersPage.Page, v => v.AsObject().Remove("developerMode")); using var _2 = n;
        Assert.Equal((true, "Windows did not report developer mode"), (n[D].Disabled, n[D].Reason));
    }

    // ---- Windows Security, find my device, encryption, the indexer ----
    static JsonNode Security() => J("""
        {"ok":true,"antivirus":[{"name":"Microsoft Defender Antivirus","on":true,"upToDate":true,"defender":true},{"name":"Made-up Shield","on":false,"upToDate":false,"defender":false}],
         "defender":{"ok":true,"realTime":true,"tamper":false,"signaturesUpdated":1790000000000},
         "firewall":{"profiles":[{"profile":"domain","on":true},{"profile":"private","on":true,"policy":true},{"profile":"public","on":false}],"products":[{"name":"Made-up Wall","on":true}]},
         "findMyDevice":{"on":true,"locationOn":true},"encryption":{"kind":"device","state":"on","words":"on, the drive is encrypted","on":true,"prevented":false,"reason":"it needs an administrator and your recovery key"},
         "indexer":{"service":"running","startType":"Automatic","running":true,"reason":null}}
        """);
    static PageTest Sec(PageDef page, Action<JsonNode>? edit = null, FakeRoad? road = null)
    {
        var pc = Security(); edit?.Invoke(pc);
        return PageTest.Open("privacy", page, (road ?? new FakeRoad()).Answer("privacy.security", _ => pc.DeepClone()));
    }
    const string S0 = "privacy.security.";

    [Fact]
    public void Windows_security_lists_who_guards_the_pc_and_reads_again_every_half_minute()
    {
        var road = new FakeRoad();
        using var t = Sec(PrivacySecurityPage.Page, road: road);
        Assert.Equal(["Microsoft Defender Antivirus", "Made-up Shield"], t[S0 + "antivirus"].Items.Select(i => i.Item.Label));
        Assert.Equal(["Protected", "Needs attention"], t[S0 + "antivirus"].Items.Select(i => i.Item.Value));
        Assert.Equal("On · Up to date · Microsoft Defender", t[S0 + "antivirus"].Items[0].Item.Help);
        Assert.Equal(("On", Tone.Ok, "Off", Tone.Warn), (t[S0 + "realtime"].Value.Text, t[S0 + "realtime"].Tone, t[S0 + "tamper"].Value.Text, t[S0 + "tamper"].Tone));
        Assert.StartsWith("Updated ", t[S0 + "definitions"].Value.Text);
        Assert.Equal(["Domain network", "Private network", "Public network", "Made-up Wall"], t[S0 + "firewall"].Items.Select(i => i.Item.Label));
        Assert.Equal(["On", "On", "Off"], t[S0 + "firewall"].Items.Take(3).Select(i => i.Item.Value));
        Assert.Equal(("Microsoft Defender Firewall · set by a policy", "Another firewall, registered with Windows Security"), (t[S0 + "firewall"].Items[1].Item.Help, t[S0 + "firewall"].Items[3].Item.Help));
        Assert.Contains("changes belong to the Windows Security app", t[S0 + "why"].Label);
        t.AdvanceMs(30_000);
        Assert.Equal(2, road.Count("privacy.security"));
    }

    [Fact]
    public void Windows_security_says_what_defender_or_windows_did_not_report()
    {
        using var t = Sec(PrivacySecurityPage.Page, p => p["defender"] = J("""{"ok":false,"reason":"Defender is turned off"}"""));
        foreach (string id in new[] { "realtime", "tamper", "definitions" })
            Assert.Equal(("—", "Defender is turned off"), (t[S0 + id].Value.Text, t[S0 + id].Reason));
        using var n = Sec(PrivacySecurityPage.Page, p => p["defender"] = J("""{"ok":true}"""));
        foreach (string id in new[] { "realtime", "tamper", "definitions" }) Assert.Equal("Not reported", n[S0 + id].Value.Text);
        using var bad = PageTest.Open("privacy", PrivacySecurityPage.Page, new FakeRoad().Answer("privacy.security", Broke));
        foreach (string id in new[] { "antivirus", "realtime", "tamper", "definitions", "firewall" })
            Assert.Equal("Windows Security could not be read: the made-up store is locked", bad[S0 + id].Reason);
    }

    [Theory]
    [InlineData("""{"on":true,"locationOn":true}""", "On", null)]
    [InlineData("""{"on":true,"locationOn":false}""", "On", "Location is off for this PC, so Windows cannot say where it is")]
    [InlineData("""{"on":false,"locationOn":true}""", "Off", null)]
    [InlineData("""{"on":null,"locationOn":true}""", "Not set", null)]
    public void Find_my_device_is_only_shown(string now, string says, string? reason)
    {
        using var t = Sec(PrivacyFindMyDevicePage.Page, p => p["findMyDevice"] = J(now));
        var row = t["privacy.find-my-device.state"];
        Assert.Equal((says, reason), (row.Value.Text, row.Reason));
        Assert.StartsWith("Read only here: Windows keeps Find my device for the whole PC", row.Info);
    }

    [Fact]
    public void Encryption_and_the_indexer_are_only_shown()
    {
        const string E = "privacy.encryption.state", I = "privacy.searching.indexer";
        using var t = Sec(PrivacyEncryptionPage.Page);
        Assert.Equal(("Device encryption", "On, the drive is encrypted", Tone.Ok), (t[E].Label, t[E].Value.Text, t[E].Tone));
        Assert.StartsWith("Read only here: ", t[E].Info);
        using var b = Sec(PrivacyEncryptionPage.Page, p => p["encryption"] = J("""{"kind":"bitlocker","state":"off","words":"off","on":false,"prevented":true}"""));
        Assert.Equal(("BitLocker (system drive)", "Off", Tone.Warn, "Device encryption is turned off for this PC (PreventDeviceEncryption)"), (b[E].Label, b[E].Value.Text, b[E].Tone, b[E].Reason));
        using var i = Sec(PrivacyIndexerPage.Page);
        Assert.Equal(("Running", Tone.Ok, "Windows Search service · starts automatic"), (i[I].Value.Text, i[I].Tone, i[I].Help));
        using var s = Sec(PrivacyIndexerPage.Page, p => p["indexer"] = J("""{"service":"stopped","startType":"Manual","running":false}"""));
        Assert.Equal((Tone.Warn, "The Windows Search service is not running"), (s[I].Tone, s[I].Reason));
    }

    // ---- the permission pages ----
    static JsonNode Cap() => J("""
        {"ok":true,"present":true,"device":"Allow","user":"Allow","desktop":"Allow","hasDesktop":true,"policy":null,"hiddenApps":2,
         "apps":[{"app":"Made.CameraApp_abcdefghijklm","name":"Camera","value":"Allow","lastUsed":1790000000000,"inUse":false},{"app":"Made.Meetings_abcdefghijklm","name":"Made-up Meetings","value":"Allow","inUse":true},
                 {"app":"Made.PhotoBooth_abcdefghijklm","name":"Photo Booth","value":"Deny"},{"app":"Made.Reader_abcdefghijklm","name":"Reader","value":"Prompt"},{"app":"Made.Scanner_abcdefghijklm","name":"Document Scanner","value":null}],
         "desktopApps":[{"path":"C:\\Made\\Up\\chat.exe","app":"C:#Made#Up#chat.exe","name":"Made-up Chat"},{"path":"C:\\Made\\Up\\recorder.exe","app":"C:#Made#Up#recorder.exe","name":"Recorder","inUse":true}]}
        """);
    static (PageTest T, FakeRoad Road, JsonNode Pc) Camera(Action<JsonNode>? edit = null, PageDef? page = null)
    {
        var pc = Cap(); edit?.Invoke(pc);
        var road = new FakeRoad().Answer("privacy.cap", _ => pc.DeepClone()).Answer("privacy.capSet", a =>
        {
            string value = a["allow"]!.GetValue<bool>() ? "Allow" : "Deny", scope = a["scope"]!.GetValue<string>();
            if (scope == "app") pc["apps"]!.AsArray().Single(x => x!["app"]!.GetValue<string>() == a["app"]!.GetValue<string>())!["value"] = value; else pc[scope] = value;
            return J("""{"ok":true}""");
        }).Answer("privacy.deviceAccess", a => { pc["device"] = a["on"]!.GetValue<bool>() ? "Allow" : "Deny"; return J("""{"ok":true}"""); });
        return (PageTest.Open("privacy", page ?? PrivacyCameraPage.Page, road), road, pc);
    }
    const string C = "privacy.camera.";
    static string KeyOf(PageTest t, string row, string label) => t[row].Items.Single(i => i.Item.Label == label).Item.Key;

    [Fact]
    public void A_permission_page_shows_its_three_switches_and_every_app()
    {
        var (t, road, _) = Camera(); using var _ = t;
        Assert.Equal("""privacy.cap {"capability":"webcam"}""", road.Last("privacy.cap"));
        Assert.Equal(("Camera access", "Let apps access your camera", "Let desktop apps access your camera"), (t[C + "device"].Label, t[C + "user"].Label, t[C + "desktop"].Label));
        Assert.Equal("For everyone on this PC: when this is off, no app may use your camera", t[C + "device"].Help);
        Assert.Equal((true, false, false), (t[C + "device"].Shield, t[C + "user"].Shield, t[C + "desktop"].Shield));
        foreach (string id in new[] { "device", "user", "desktop" }) Assert.Equal((true, false, (string?)null), (t[C + id].Value.On, t[C + id].Disabled, t[C + id].Reason));
        Assert.False(t.Has(C + "blocked"));
        var apps = t[C + "apps"].Items;
        Assert.Equal(["Camera", "Made-up Meetings", "Photo Booth", "Reader", "Document Scanner"], apps.Select(i => i.Item.Label));
        Assert.Equal(["On", "On", "Off", "Asks each time", "Not chosen"], apps.Select(i => i.Item.Value));
        Assert.Equal(["Turn off", "Turn off", "Turn on", "Turn on", "Turn on"], apps.Select(i => i.Item.Actions[0].Text));
        Assert.StartsWith("Last accessed ", apps[0].Item.Help);
        Assert.Equal(("In use now", "Not used yet"), (apps[1].Item.Help, apps[2].Item.Help));
        Assert.Equal(["Not used yet · C:\\Made\\Up\\chat.exe", "In use now · C:\\Made\\Up\\recorder.exe"], t[C + "desktop-apps"].Items.Select(i => i.Item.Help));
        Assert.Equal("Windows lists the desktop apps that used your camera but has no switch per desktop app: \"Let desktop apps access\" covers them all.", t[C + "desktopWhy"].Label);
        t.AdvanceMs(120_000);
        Assert.Equal(1, road.Count("privacy.cap"));   // read when it opens, never on a clock
    }

    [Theory]
    [InlineData("user")]
    [InlineData("desktop")]
    public void A_switch_of_this_persons_writes_its_scope(string scope)
    {
        var (t, road, _) = Camera(); using var _ = t;
        t.Page.Change(C + scope, false); t.AdvanceMs(300);
        Assert.Equal("privacy.capSet {\"capability\":\"webcam\",\"scope\":\"" + scope + "\",\"allow\":false}", road.Last("privacy.capSet"));
        Assert.Equal((false, 0), (t[C + scope].Value.On, road.Count("privacy.deviceAccess")));
        Assert.True(road.Count("privacy.cap") > 1);
    }

    [Fact]
    public void An_app_is_switched_by_its_button()
    {
        var (t, road, _) = Camera(); using var _ = t;
        t.Page.Press(C + "apps", "deny", KeyOf(t, C + "apps", "Camera")); t.AdvanceMs(300);
        Assert.Equal("""privacy.capSet {"capability":"webcam","scope":"app","app":"Made.CameraApp_abcdefghijklm","allow":false}""", road.Last("privacy.capSet"));
        t.Page.Press(C + "apps", "allow", KeyOf(t, C + "apps", "Photo Booth")); t.AdvanceMs(300);
        Assert.Equal("""privacy.capSet {"capability":"webcam","scope":"app","app":"Made.PhotoBooth_abcdefghijklm","allow":true}""", road.Last("privacy.capSet"));
        Assert.Equal(["Off", "On", "On"], t[C + "apps"].Items.Take(3).Select(i => i.Item.Value));
    }

    [Fact]
    public void The_switch_for_everyone_asks_the_administrator_and_holds_the_rest_when_off()
    {
        var (t, road, _) = Camera(); using var _ = t;
        Assert.Equal("Windows will ask for administrator permission to change a privacy permission for everyone who uses this PC.", t[C + "device"].Info);
        road.Answer("privacy.deviceAccess", Declined);
        t.Page.Change(C + "device", false); t.AdvanceMs(300);
        Assert.Equal((true, "You said no to the administrator prompt; nothing changed."), (t[C + "device"].Value.On, t[C + "device"].Info?.Split('\n')[0]));
        Assert.Equal("""privacy.deviceAccess {"capability":"webcam","on":false}""", road.Last("privacy.deviceAccess"));

        var (o, _, _) = Camera(p => p["device"] = "Deny"); using var _2 = o;
        Assert.Equal((false, false), (o[C + "device"].Value.On, o[C + "device"].Disabled));
        Assert.Equal((true, "Read only while \"Camera access\" is off: Windows blocks every app on this PC"), (o[C + "user"].Disabled, o[C + "user"].Reason));
        Assert.Equal((true, "Read only while \"Camera access\" is off"), (o[C + "desktop"].Disabled, o[C + "desktop"].Reason));
        Assert.Equal("Every app is blocked while \"Camera access\" is off", o[C + "blocked"].Label);
        Assert.All(o[C + "apps"].Items, i => Assert.True(i.Item.Actions[0].Disabled));
        o.Page.Change(C + "device", true); o.AdvanceMs(300);
        Assert.False(o[C + "user"].Disabled);
        Assert.False(o.Has(C + "blocked"));

        var (u, _, _) = Camera(p => p["user"] = "Deny"); using var _3 = u;
        Assert.Equal("Every app is blocked while \"Let apps access your camera\" is off", u[C + "blocked"].Label);
        Assert.False(u[C + "user"].Disabled);
        Assert.All(u[C + "apps"].Items, i => Assert.True(i.Item.Actions[0].Disabled));
    }

    [Theory]
    [InlineData("deny", false, "Off (policy)")]
    [InlineData("allow", true, "On (policy)")]
    public void A_policy_decides_for_every_switch_and_app(string force, bool on, string says)
    {
        const string Words = "a policy on this PC sets it (AppPrivacy LetAppsAccessCamera = 2, Force Deny)";
        var (t, _, _) = Camera(p => { p["policy"] = new JsonObject { ["value"] = 2, ["force"] = force, ["words"] = Words }; p["user"] = on ? "Deny" : "Allow"; }); using var _ = t;
        foreach (string id in new[] { "device", "user", "desktop" })
            Assert.Equal((on, true, "Read only here: " + Words + ", so Windows ignores any other choice"), (t[C + id].Value.On, t[C + id].Disabled, t[C + id].Reason));
        Assert.False(t[C + "device"].Shield);
        Assert.All(t[C + "apps"].Items, i => Assert.Equal((says, true), (i.Item.Value, i.Item.Actions[0].Disabled)));
    }

    [Fact]
    public void A_permission_windows_has_no_store_for_or_never_set_or_cannot_be_read_says_so()
    {
        var (t, _, _) = Camera(p => { p["present"] = false; p["apps"] = new JsonArray(); p["hiddenApps"] = 0; p["device"] = p["user"] = p["desktop"] = null; }); using var _ = t;
        foreach (string id in new[] { "device", "user", "desktop" })
            Assert.Equal((true, "Read only here: Windows keeps no permission store for this yet"), (t[C + id].Disabled, t[C + id].Reason));

        var (n, _, _) = Camera(p => { p["user"] = null; p["userWhy"] = "nothing stored"; p["desktop"] = null; }); using var _2 = n;
        Assert.Equal((true, false, "Not set yet (nothing stored): Windows treats it as on"), (n[C + "user"].Value.On, n[C + "user"].Disabled, n[C + "user"].Reason));
        Assert.Equal("Not set yet (no value): Windows treats it as on", n[C + "desktop"].Reason);

        var (d, _, _) = Camera(p => { p.AsObject().Remove("device"); p["deviceWhy"] = "access denied"; }); using var _3 = d;
        Assert.Equal("The switch for everyone could not be read: access denied", d[C + "device"].Reason);

        using var bad = PageTest.Open("privacy", PrivacyCameraPage.Page, new FakeRoad().Answer("privacy.cap", Broke));
        Assert.False(bad[C + "device"].Shield);
        foreach (string id in new[] { "device", "user" })
            Assert.Equal((true, "This permission could not be read: the made-up store is locked"), (bad[C + id].Disabled, bad[C + id].Reason));
        Assert.Equal("This permission could not be read: the made-up store is locked", bad[C + "apps"].Reason);
    }

    [Fact]
    public void An_empty_list_says_whether_nobody_asked_or_it_could_not_be_read()
    {
        var (t, _, _) = Camera(p => { p["apps"] = new JsonArray(); p["desktopApps"] = new JsonArray(); }); using var _ = t;
        Assert.Equal(("No Store app has asked for your camera", "2 that are no longer installed are hidden, as Windows hides them"), (t[C + "apps"].Empty, t[C + "apps"].Info));
        Assert.Equal("No desktop app has used your camera yet", t[C + "desktop-apps"].Empty);
        var (b, _, _) = Camera(p => { p["apps"] = new JsonArray(); p["appsWhy"] = "access denied"; }); using var _2 = b;
        Assert.Equal("The apps could not be read: access denied", b[C + "apps"].Reason);
    }

    public static TheoryData<string, string, string, string, string, bool> Permissions => new()
    {
        { "location", "location", "Location", "your location", "privacy-location", true }, { "camera", "webcam", "Camera", "your camera", "privacy-webcam", true },
        { "microphone", "microphone", "Microphone", "your microphone", "privacy-microphone", true }, { "notifications", "userNotificationListener", "Notifications", "your notifications", "privacy-notifications", false },
        { "account-info", "userAccountInformation", "Account info", "your account info", "privacy-accountinfo", false }, { "contacts", "contacts", "Contacts", "your contacts", "privacy-contacts", false },
        { "calendar", "appointments", "Calendar", "your calendar", "privacy-calendar", false }, { "phone-calls", "phoneCall", "Phone calls", "phone calls", "privacy-phonecalls", false },
        { "call-history", "phoneCallHistory", "Call history", "your call history", "privacy-callhistory", false }, { "email", "email", "Email", "your email", "privacy-email", false },
        { "tasks", "userDataTasks", "Tasks", "your tasks", "privacy-tasks", false }, { "messaging", "chat", "Messaging", "messaging (text or MMS)", "privacy-messaging", false },
        { "radios", "radios", "Radios", "radios such as Bluetooth", "privacy-radios", false }, { "other-devices", "bluetoothSync", "Other devices", "unpaired wireless devices", "privacy-customdevices", false },
        { "app-diagnostics", "appDiagnostics", "App diagnostics", "diagnostic info about your other apps", "privacy-appdiagnostics", false },
        { "documents", "documentsLibrary", "Documents", "your Documents library", "privacy-documents", false }, { "downloads-folder", "downloadsFolder", "Downloads folder", "your Downloads folder", "privacy-downloadsfolder", false },
        { "music", "musicLibrary", "Music library", "your Music library", "privacy-musiclibrary", false }, { "pictures", "picturesLibrary", "Pictures", "your Pictures library", "privacy-pictures", false },
        { "videos", "videosLibrary", "Videos", "your Videos library", "privacy-videos", false }, { "file-system", "broadFileSystemAccess", "File system", "all your files", "privacy-broadfilesystemaccess", false },
        { "screenshots", "graphicsCaptureProgrammatic", "Screenshots and apps", "screenshots of other apps", "privacy-graphicscaptureprogrammatic", true },
        { "screenshot-borders", "graphicsCaptureWithoutBorder", "Screenshot borders", "screenshots without the yellow border", "privacy-graphicscapturewithoutborder", true },
        { "generative-ai", "systemAIModels", "Text and image generation", "Windows' generative AI", "privacy-systemaimodels", false }, { "presence", "humanPresence", "Presence sensing", "presence sensing", "privacy-presence", false },
    };

    static readonly PageDef[] PermissionPages =
    [
        PrivacyLocationPage.Page, PrivacyCameraPage.Page, PrivacyMicrophonePage.Page, PrivacyNotificationsPage.Page, PrivacyAccountInfoPage.Page, PrivacyContactsPage.Page, PrivacyCalendarPage.Page,
        PrivacyPhoneCallsPage.Page, PrivacyCallHistoryPage.Page, PrivacyEmailPage.Page, PrivacyTasksPage.Page, PrivacyMessagingPage.Page, PrivacyRadiosPage.Page, PrivacyOtherDevicesPage.Page,
        PrivacyAppDiagnosticsPage.Page, PrivacyDocumentsPage.Page, PrivacyDownloadsFolderPage.Page, PrivacyMusicPage.Page, PrivacyPicturesPage.Page, PrivacyVideosPage.Page, PrivacyFileSystemPage.Page,
        PrivacyScreenshotsPage.Page, PrivacyScreenshotBordersPage.Page, PrivacyGenerativeAiPage.Page, PrivacyPresencePage.Page,
    ];

    [Theory]
    [MemberData(nameof(Permissions))]
    public void Each_permission_page_is_about_its_own_permission(string id, string store, string title, string noun, string uri, bool desktop)
    {
        var page = PermissionPages.Single(p => p.Id == id);
        string p = "privacy." + id + ".";
        var (t, road, _) = Camera(c => c["hasDesktop"] = desktop, page); using var _ = t;
        Assert.Equal((title, "Which apps can access " + noun), (page.Title, page.Help));
        Assert.Equal("privacy.cap {\"capability\":\"" + store + "\"}", road.Last("privacy.cap"));
        Assert.Equal((title + " access", "Let apps access " + noun), (t[p + "device"].Label, t[p + "user"].Label));
        Assert.Contains("ms-settings:" + uri, page.Groups.SelectMany(g => g.Rows).SelectMany(r => r.Uris));
        Assert.Equal((desktop, desktop, desktop), (t.Has(p + "desktop"), t.Has(p + "desktop-apps"), t.Has(p + "desktopWhy")));
        t.Page.Change(p + "user", false);
        Assert.Equal("privacy.capSet {\"capability\":\"" + store + "\",\"scope\":\"user\",\"allow\":false}", road.Last("privacy.capSet"));
        t.Page.Change(p + "device", false);
        Assert.Equal("privacy.deviceAccess {\"capability\":\"" + store + "\",\"on\":false}", road.Last("privacy.deviceAccess"));
    }

    [Fact]
    public void The_section_has_its_38_pages_in_order()
    {
        PageDef[] all = [.. PermissionPages, .. SwitchPages.Values, PrivacyActivityPage.Page, PrivacyFileDownloadsPage.Page, PrivacySecurityPage.Page, PrivacyFindMyDevicePage.Page, PrivacyEncryptionPage.Page, PrivacyIndexerPage.Page];
        Assert.Equal(
        [
            "Windows Security", "Find my device", "Device encryption", "For developers", "General", "Speech", "Inking & typing personalization", "Diagnostics & feedback", "Activity history", "Search permissions", "Searching Windows",
            "Location", "Camera", "Microphone", "Voice activation", "Notifications", "Account info", "Contacts", "Calendar", "Phone calls", "Call history", "Email", "Tasks", "Messaging", "Radios", "Other devices", "App diagnostics",
            "Automatic file downloads", "Documents", "Downloads folder", "Music library", "Pictures", "Videos", "File system", "Screenshots and apps", "Screenshot borders", "Text and image generation", "Presence sensing",
        ], all.OrderBy(p => p.Order).Select(p => p.Title));
        Assert.Equal(("privacy", "Privacy & security", 100), (PrivacySection.Section.Id, PrivacySection.Section.Title, PrivacySection.Section.Order));
    }
}
