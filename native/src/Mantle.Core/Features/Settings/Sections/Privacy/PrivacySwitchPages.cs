using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>The switches Windows keeps for this person (ui/settings/sections/privacy.js switchesPage): one reading answers
/// them all, each is written by its own key.</summary>
static class PrivacySwitch
{
    public static Read[] Reads => [Read.Verb("all", "privacy.settings")];
    public const string Lead = "These settings";

    public static Write Set(string key) => Write.Verb("privacy.set", v => new JsonObject { ["key"] = key, ["value"] = v.Node }, timeoutMs: 10000) with { AgainMs = [300] };

    /// <param name="waits">Why it cannot be used just now, besides a policy.</param>
    public static ToggleRow Row(string key, string id, string label, string help, string? uri = null, System.Func<Readings, string?>? waits = null) => new(id, label)
    {
        Help = help, From = "all", ReadLead = Lead, Keywords = help.ToLowerInvariant(), Uris = uri == null ? [] : new[] { uri },
        Show = r =>
        {
            if (!r["all"].Has("values." + key)) return Look.Off("Windows did not report this switch");
            var v = r["all"].At("values." + key);
            string? why = Locked(v) ?? waits?.Invoke(r);
            return new Look
            {
                Value = v.Yes("on"), Disabled = why != null, Reason = why,
                Info = v.Has("on") ? null : "Not set yet: Windows stores a choice the first time it is switched",
            };
        },
        Write = Set(key),
    };

    public static string? Locked(Reading v) => v.Text("locked") is { Length: > 0 } why ? "Read only here: " + why : null;
}

/// <summary>Privacy &amp; security > General.</summary>
[PageOf("privacy")]
public static class PrivacyGeneralPage
{
    const string P = "privacy.general.";
    public static PageDef Page => new("general", "General")
    {
        Order = 50, Icon = "shield", Help = "Advertising ID, local content, app launch tracking, suggestions", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("Change privacy options",
                PrivacySwitch.Row("advertisingId", P + "advertising-id", "Let apps show me personalized ads by using my advertising ID", "Apps see an ID Windows gives you instead of your name", "ms-settings:privacy-general"),
                PrivacySwitch.Row("languageList", P + "language-list", "Let websites show me locally relevant content by accessing my language list", "Websites read the languages you added to Windows"),
                PrivacySwitch.Row("appLaunchTracking", P + "app-launch", "Let Windows improve Start and search results by tracking app launches", "Start and search list the apps you open most"),
                PrivacySwitch.Row("suggestedContent", P + "suggested", "Show me suggested content in the Settings app", "Suggestions and tips in Windows Settings"),
                PrivacySwitch.Row("settingsNotifications", P + "notifications", "Show me notifications in the Settings app", "Account notices in Windows Settings")),
        ],
    };
}

/// <summary>Privacy &amp; security > Speech.</summary>
[PageOf("privacy")]
public static class PrivacySpeechPage
{
    public static PageDef Page => new("speech", "Speech")
    {
        Order = 60, Icon = "microphone", Help = "Online speech recognition", Reads = PrivacySwitch.Reads,
        Groups = [new("Speech", PrivacySwitch.Row("onlineSpeech", "privacy.speech.online", "Online speech recognition", "Use your voice for apps that use Microsoft's cloud speech recognition", "ms-settings:privacy-speech"))],
    };
}

/// <summary>Privacy &amp; security > Inking &amp; typing personalization.</summary>
[PageOf("privacy")]
public static class PrivacyInkingPage
{
    public static PageDef Page => new("inking", "Inking & typing personalization")
    {
        Order = 70, Icon = "shortcuts", Help = "Custom inking and typing dictionary", Reads = PrivacySwitch.Reads,
        Groups = [new("Inking & typing personalization", PrivacySwitch.Row("inkingDictionary", "privacy.inking.dictionary", "Custom inking and typing dictionary", "Uses your typing history and handwriting to make a personal dictionary for better suggestions", "ms-settings:privacy-speechtyping"))],
    };
}

/// <summary>Privacy &amp; security > Diagnostics &amp; feedback. The level itself is Windows' own and only shown.</summary>
[PageOf("privacy")]
public static class PrivacyDiagnosticsPage
{
    const string P = "privacy.diagnostics.";
    static readonly Option[] Often =
        [new("auto", "Automatically (Recommended)"), new("always", "Always"), new("day", "Once a day"), new("week", "Once a week"), new("never", "Never")];

    public static PageDef Page => new("diagnostics", "Diagnostics & feedback")
    {
        Order = 80, Icon = "apps", Help = "Diagnostic data, tailored experiences, feedback frequency", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("Diagnostic data",
                new StatusRow(P + "level", "Diagnostic data")
                {
                    Help = "What Windows sends Microsoft about this PC", From = "all", ReadLead = PrivacySwitch.Lead, Keywords = "telemetry required optional diagnostic data", Uris = ["ms-settings:privacy-feedback"],
                    Show = r => new Look
                    {
                        Value = r["all"].Text("values.diagLevel.value") switch
                        {
                            "security" => "Security only (Enterprise)", "required" => "Required diagnostic data only", "optional" => "Optional diagnostic data: sent",
                            { Length: > 0 } other => other, _ => "Not reported",
                        },
                        Tone = Tone.Info, Info = "Read only here: " + (r["all"].Text("values.diagLevel.why") ?? "Windows keeps this for the whole PC"),
                    },
                }),
            new("Improve inking and typing", PrivacySwitch.Row("improveInking", P + "inking", "Improve inking and typing", "Send optional inking and typing diagnostic data to Microsoft")),
            new("Tailored experiences", PrivacySwitch.Row("tailored", P + "tailored", "Tailored experiences", "Let Microsoft use your diagnostic data for tips, ads and recommendations")),
            new("Feedback",
                new ChoiceRow(P + "feedback", "Feedback frequency")
                {
                    Help = "How often Windows asks for your feedback", From = "all", ReadLead = PrivacySwitch.Lead, Keywords = "feedback how often ask", Style = ChoiceStyle.Dropdown, Options = Often,
                    Show = r =>
                    {
                        var f = r["all"].At("values.feedback");
                        string? now = f.Text("value"), locked = PrivacySwitch.Locked(f);
                        return new Look
                        {
                            Value = now ?? "auto", Options = now == "custom" ? [.. Often, new("custom", "Custom (set by another program)")] : Often,
                            Disabled = locked != null || now == null, Reason = locked ?? (now == null ? "Windows did not report it" : null),
                        };
                    },
                    Write = PrivacySwitch.Set("feedback"),
                }),
        ],
    };
}

/// <summary>Privacy &amp; security > Activity history: shown with Windows' reason, never changed here.</summary>
[PageOf("privacy")]
public static class PrivacyActivityPage
{
    public static PageDef Page => new("activity", "Activity history")
    {
        Order = 90, Icon = "apps", Help = "Store my activity history on this device", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("Activity history",
                new StatusRow("privacy.activity.store", "Store my activity history on this device")
                {
                    Help = "The apps and files you used, for Timeline-style features", From = "all", ReadLead = "It", SearchLabel = "Activity history", Keywords = "timeline activity history", Uris = ["ms-settings:privacy-activityhistory"],
                    Show = r => new Look
                    {
                        Value = r["all"].No("values.activity.on") ? "Off" : "Kept by Windows", Tone = r["all"].No("values.activity.on") ? Tone.Warn : Tone.Info,
                        Info = "Read only here: " + (r["all"].Text("values.activity.why") ?? "Windows keeps this itself"),
                    },
                }),
        ],
    };
}

/// <summary>Privacy &amp; security > Search permissions.</summary>
[PageOf("privacy")]
public static class PrivacySearchPage
{
    const string P = "privacy.search.";
    public static PageDef Page => new("search-permissions", "Search permissions")
    {
        Order = 100, Icon = "search", Help = "SafeSearch, cloud content search, search history", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("SafeSearch",
                new ChoiceRow(P + "safesearch", "SafeSearch")
                {
                    Help = "Keeps adult text, images and videos out of web results in search", From = "all", ReadLead = PrivacySwitch.Lead, Keywords = "adult filter safe search strict moderate", Uris = ["ms-settings:search-permissions"],
                    Options = [new("strict", "Strict"), new("moderate", "Moderate"), new("off", "Off")],
                    Show = r => r["all"].Text("values.safeSearch.value") is { } now ? Look.Of(now) : new Look { Value = "moderate", Disabled = true, Reason = "Windows did not report SafeSearch" },
                    Write = PrivacySwitch.Set("safeSearch"),
                }),
            new("Cloud content search",
                PrivacySwitch.Row("cloudSearchMsa", P + "cloud-msa", "Microsoft account", "Let search show results from OneDrive, Outlook and other Microsoft services"),
                PrivacySwitch.Row("cloudSearchWork", P + "cloud-work", "Work or school account", "Let search show results from SharePoint, OneDrive for work and Outlook")),
            new("History", PrivacySwitch.Row("searchHistory", P + "history", "Search history on this device", "Improves search results with your search history on this PC")),
            new("More settings", PrivacySwitch.Row("searchHighlights", P + "highlights", "Show search highlights", "Content suggestions in the search box and search home")),
        ],
    };
}

/// <summary>Privacy &amp; security > Voice activation: the locked-screen switch waits for the first one, as in Windows.</summary>
[PageOf("privacy")]
public static class PrivacyVoicePage
{
    const string P = "privacy.voice-activation.";
    public static PageDef Page => new("voice-activation", "Voice activation")
    {
        Order = 145, Icon = "microphone", Help = "Apps that listen for a keyword", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("Voice activation",
                PrivacySwitch.Row("voiceActivation", P + "apps", "Let apps access voice activation services", "Apps can listen for their keyword, like \"Hey Copilot\"", "ms-settings:privacy-voiceactivation"),
                PrivacySwitch.Row("voiceLock", P + "locked", "Let apps use voice activation when the device is locked", "Only while \"Let apps access voice activation services\" is on",
                    waits: r => r["all"].No("values.voiceActivation.on") ? "Read only while \"Let apps access voice activation services\" is off" : null)),
        ],
    };
}

/// <summary>Privacy &amp; security > For developers. Developer mode is the whole PC's: one administrator prompt.</summary>
[PageOf("privacy")]
public static class PrivacyDevelopersPage
{
    public static PageDef Page => new("developers", "For developers")
    {
        Order = 40, Icon = "code", Help = "Developer Mode, End task", Reads = PrivacySwitch.Reads,
        Groups =
        [
            new("Developer Mode",
                new ToggleRow("privacy.developers.mode", "Developer Mode")
                {
                    Help = "Install apps from any source, including loose files, and create links without an administrator", From = "all", ReadLead = PrivacySwitch.Lead,
                    Keywords = "sideload developer mode dev", Uris = ["ms-settings:developers"],
                    Show = r => r["all"].Has("values.developerMode") ? Look.Of(r["all"].Yes("values.developerMode.on")) : Look.Off("Windows did not report developer mode"),
                    Write = Write.Elevated("privacy.developerMode", "turn developer mode on or off for this PC", v => new JsonObject { ["on"] = v.On }) with { AgainMs = [300] },
                }),
            new("Developer options", PrivacySwitch.Row("endTask", "privacy.developers.end-task", "End task", "Show End task when you right-click an app on the taskbar")),
        ],
    };
}

/// <summary>Privacy &amp; security > Automatic file downloads: Windows keeps the blocked apps in its own Settings.</summary>
[PageOf("privacy")]
public static class PrivacyFileDownloadsPage
{
    public static PageDef Page => new("automatic-file-downloads", "Automatic file downloads")
    {
        Order = 265, Icon = "folder", Help = "Apps that download online-only files",
        Groups =
        [
            new("Automatic file downloads",
                new StatusRow("privacy.file-downloads.allow", "Apps that download cloud files for you")
                {
                    Help = "When an app opens a OneDrive file that is only online, Windows downloads it and can ask first", SearchLabel = "Automatic file downloads", Keywords = "onedrive cloud files download block", Uris = ["ms-settings:privacy-automaticfiledownloads"],
                    Show = _ => new Look
                    {
                        Value = "Kept by Windows", Tone = Tone.Info,
                        Info = "Read only here: Windows keeps the list of apps you blocked from downloading cloud files inside its own Settings, with no documented setting another program may read or change",
                    },
                }),
        ],
    };
}
