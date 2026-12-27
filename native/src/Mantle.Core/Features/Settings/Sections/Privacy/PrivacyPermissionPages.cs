using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>One App permissions page (ui/settings/sections/privacy.js capPage): the switch for everyone on this PC, the one
/// for this person's Store apps, the one for all desktop apps, and the apps themselves.</summary>
/// <param name="Id">The page's id, which its row ids carry.</param>
/// <param name="Store">Windows' own name for the permission.</param>
/// <param name="Noun">What apps get: "access your camera".</param>
/// <param name="Desktop">Windows has a switch for desktop apps here.</param>
sealed record Permission(string Id, string Store, string Title, string Noun, string Uri, string Words, bool Desktop = false)
{
    const string Lead = "This permission";
    string R(string row) => "privacy." + Id + "." + row;

    public string Help => "Which apps can access " + Noun;
    public Read[] Reads => [Read.Verb("cap", "privacy.cap", 15000, _ => new JsonObject { ["capability"] = Store })];

    public IReadOnlyList<GroupDef> Groups =>
    [
        new("Access",
            new ToggleRow(R("device"), Title + " access")
            {
                Help = "For everyone on this PC: when this is off, no app may use " + Noun, From = "cap", ReadLead = Lead, Keywords = Words + " everyone this pc",
                Show = r => new Look
                {
                    Value = Shown(r, "device"), Disabled = Held(r) != null,
                    Reason = Held(r) ?? (r["cap"].Has("device") ? null : "The switch for everyone could not be read: " + (r["cap"].Text("deviceWhy") ?? "no reason came back")),
                },
                Write = Write.Elevated("privacy.deviceAccess", "change a privacy permission for everyone who uses this PC", v => new JsonObject { ["capability"] = Store, ["on"] = v.On }) with { AgainMs = [300] },
            },
            new ToggleRow(R("user"), "Let apps access " + Noun)
            {
                Help = "Store apps, each can be switched below", From = "cap", ReadLead = Lead, Keywords = Words + " " + Title.ToLowerInvariant() + " permission", Uris = [Uri],
                Show = r => Second(r, "user", "Read only while \"" + Title + " access\" is off: Windows blocks every app on this PC"),
                Write = Change("user"),
            },
            new ToggleRow(R("desktop"), "Let desktop apps access " + Noun)
            {
                Help = "Every desktop app at once: Windows has no switch per desktop app", From = "cap", ReadLead = Lead, Keywords = Desktop ? Words + " desktop apps" : null,
                Show = r => NoDesktop(r) ? Look.Hide : Second(r, "desktop", "Read only while \"" + Title + " access\" is off"),
                Write = Change("desktop"),
            }),
        new("Choose which apps can access " + Noun,
            new NoteRow(R("blocked"), "") { From = "cap", Show = r => r["cap"].Ok && Blocked(r) is { } why ? new Look { Label = why } : Look.Hide },
            new ListRow(R("apps"), "Choose which apps can access " + Noun)
            {
                From = "cap", ReadLead = Lead, SearchLabel = Title + ": app permissions", Keywords = Words + " apps allow deny", Empty = "No Store app has asked for " + Noun,
                Show = r =>
                {
                    var apps = r["cap"].List("apps");
                    string? why = apps.Count == 0 && r["cap"].Yes("present") ? r["cap"].Text("appsWhy") : null;
                    return new Look
                    {
                        Items = apps.Select(a => App(r, a)).ToArray(), Reason = why == null ? null : "The apps could not be read: " + why,
                        Info = apps.Count == 0 && r["cap"].Num("hiddenApps") is { } n and > 0 ? n + " that are no longer installed are hidden, as Windows hides them" : null,
                    };
                },
                Act = (item, action) => Write.Verb("privacy.capSet", (p, _) => new JsonObject
                {
                    ["capability"] = Store, ["scope"] = "app", ["app"] = p.Readings["cap"].List("apps").Select(a => a.Text("app") ?? "").FirstOrDefault(a => HashKey.Of(a) == item.Key), ["allow"] = action == "allow",
                }, timeoutMs: 10000) with { AgainMs = [300] },
            }),
        new("Desktop apps",
            new NoteRow(R("desktopWhy"), "Windows lists the desktop apps that used " + Noun + " but has no switch per desktop app: \"Let desktop apps access\" covers them all.")
            {
                From = "cap", Show = r => r["cap"].Ok && NoDesktop(r) ? Look.Hide : new Look(),
            },
            new ListRow(R("desktop-apps"), "Desktop apps")
            {
                From = "cap", ReadLead = Lead, Empty = "No desktop app has used " + Noun + " yet",
                Show = r => NoDesktop(r) ? Look.Hide : new Look
                {
                    Items = r["cap"].List("desktopApps").Select(a => new ListItem(HashKey.Of(a.Text("path") ?? a.Text("app") ?? ""), a.Text("name") ?? a.Text("path") ?? "") { Help = Used(a) + " · " + a.Text("path") }).ToArray(),
                },
            }),
    ];

    Write Change(string scope) => Write.Verb("privacy.capSet", v => new JsonObject { ["capability"] = Store, ["scope"] = scope, ["allow"] = v.On }, timeoutMs: 10000) with { AgainMs = [300] };

    static bool NoDesktop(Readings r) => !r["cap"].Yes("hasDesktop");
    static bool Off(Readings r, string which) => r["cap"].Text(which) == "Deny";
    /// A policy's value wins over what is stored: "allow", "deny" or null.
    static string? Forced(Readings r) => r["cap"].Text("policy.force") is { Length: > 0 } f ? f : null;
    static bool Shown(Readings r, string which) => Forced(r) is { } f ? f == "allow" : !Off(r, which);

    /// Why nothing on this page can be changed: a policy, or Windows knows no such permission yet.
    static string? Held(Readings r) => r["cap"].Has("policy") ? "Read only here: " + r["cap"].Text("policy.words") + ", so Windows ignores any other choice"
        : r["cap"].No("present") ? "Read only here: " + (r["cap"].Text("reason") ?? "Windows keeps no permission store for this yet") : null;

    static Look Second(Readings r, string which, string whileOff)
    {
        string? why = Held(r) ?? (Off(r, "device") ? whileOff : null);
        return new Look
        {
            Value = Shown(r, which), Disabled = why != null,
            Reason = why ?? (r["cap"].Yes("present") && !r["cap"].Has(which) ? "Not set yet (" + (r["cap"].Text(which + "Why") ?? "no value") + "): Windows treats it as on" : null),
        };
    }

    string? Blocked(Readings r) => Held(r) ?? (Off(r, "device") ? "Every app is blocked while \"" + Title + " access\" is off"
        : Off(r, "user") ? "Every app is blocked while \"Let apps access " + Noun + "\" is off" : null);

    ListItem App(Readings r, Reading a)
    {
        string? now = a.Text("value");
        bool blocked = Blocked(r) != null;
        return new(HashKey.Of(a.Text("app") ?? ""), a.Text("name") ?? a.Text("app") ?? "")
        {
            Help = Used(a),
            Value = Forced(r) is { } f ? (f == "allow" ? "On (policy)" : "Off (policy)") : now switch { "Allow" => "On", "Deny" => "Off", "Prompt" => "Asks each time", _ => "Not chosen" },
            Actions = [now == "Allow" ? new("deny", "Turn off") { Disabled = blocked } : new("allow", "Turn on") { Tone = Tone.Info, Disabled = blocked }],
        };
    }

    static string Used(Reading a) => a.Yes("inUse") ? "In use now" : a.Num("lastUsed") is { } at and > 0 ? "Last accessed " + ShortDate.Of(at) : "Not used yet";
}

[PageOf("privacy")]
public static class PrivacyLocationPage
{
    static readonly Permission It = new("location", "location", "Location", "your location", "ms-settings:privacy-location", "gps where place maps location services", Desktop: true);
    public static PageDef Page => new("location", "Location") { Order = 120, Icon = "location", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyCameraPage
{
    static readonly Permission It = new("camera", "webcam", "Camera", "your camera", "ms-settings:privacy-webcam", "webcam video camera access", Desktop: true);
    public static PageDef Page => new("camera", "Camera") { Order = 130, Icon = "camera", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyMicrophonePage
{
    static readonly Permission It = new("microphone", "microphone", "Microphone", "your microphone", "ms-settings:privacy-microphone", "mic audio record voice", Desktop: true);
    public static PageDef Page => new("microphone", "Microphone") { Order = 140, Icon = "microphone", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyNotificationsPage
{
    static readonly Permission It = new("notifications", "userNotificationListener", "Notifications", "your notifications", "ms-settings:privacy-notifications", "notification listener read toasts");
    public static PageDef Page => new("notifications", "Notifications") { Order = 150, Icon = "notifications", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyAccountInfoPage
{
    static readonly Permission It = new("account-info", "userAccountInformation", "Account info", "your account info", "ms-settings:privacy-accountinfo", "name picture account information");
    public static PageDef Page => new("account-info", "Account info") { Order = 160, Icon = "person", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyContactsPage
{
    static readonly Permission It = new("contacts", "contacts", "Contacts", "your contacts", "ms-settings:privacy-contacts", "people address book");
    public static PageDef Page => new("contacts", "Contacts") { Order = 170, Icon = "person", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyCalendarPage
{
    static readonly Permission It = new("calendar", "appointments", "Calendar", "your calendar", "ms-settings:privacy-calendar", "appointments events schedule");
    public static PageDef Page => new("calendar", "Calendar") { Order = 180, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyPhoneCallsPage
{
    static readonly Permission It = new("phone-calls", "phoneCall", "Phone calls", "phone calls", "ms-settings:privacy-phonecalls", "call dial phone");
    public static PageDef Page => new("phone-calls", "Phone calls") { Order = 190, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyCallHistoryPage
{
    static readonly Permission It = new("call-history", "phoneCallHistory", "Call history", "your call history", "ms-settings:privacy-callhistory", "calls log history");
    public static PageDef Page => new("call-history", "Call history") { Order = 200, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyEmailPage
{
    static readonly Permission It = new("email", "email", "Email", "your email", "ms-settings:privacy-email", "mail messages");
    public static PageDef Page => new("email", "Email") { Order = 210, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyTasksPage
{
    static readonly Permission It = new("tasks", "userDataTasks", "Tasks", "your tasks", "ms-settings:privacy-tasks", "to do todo");
    public static PageDef Page => new("tasks", "Tasks") { Order = 220, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyMessagingPage
{
    static readonly Permission It = new("messaging", "chat", "Messaging", "messaging (text or MMS)", "ms-settings:privacy-messaging", "sms mms text chat");
    public static PageDef Page => new("messaging", "Messaging") { Order = 230, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyRadiosPage
{
    static readonly Permission It = new("radios", "radios", "Radios", "radios such as Bluetooth", "ms-settings:privacy-radios", "bluetooth wifi radio control");
    public static PageDef Page => new("radios", "Radios") { Order = 240, Icon = "bluetooth", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyOtherDevicesPage
{
    static readonly Permission It = new("other-devices", "bluetoothSync", "Other devices", "unpaired wireless devices", "ms-settings:privacy-customdevices", "communicate unpaired devices sync beacons");
    public static PageDef Page => new("other-devices", "Other devices") { Order = 250, Icon = "bluetooth", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyAppDiagnosticsPage
{
    static readonly Permission It = new("app-diagnostics", "appDiagnostics", "App diagnostics", "diagnostic info about your other apps", "ms-settings:privacy-appdiagnostics", "diagnostic info other apps processes");
    public static PageDef Page => new("app-diagnostics", "App diagnostics") { Order = 260, Icon = "apps", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyDocumentsPage
{
    static readonly Permission It = new("documents", "documentsLibrary", "Documents", "your Documents library", "ms-settings:privacy-documents", "files documents library");
    public static PageDef Page => new("documents", "Documents") { Order = 270, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyDownloadsFolderPage
{
    static readonly Permission It = new("downloads-folder", "downloadsFolder", "Downloads folder", "your Downloads folder", "ms-settings:privacy-downloadsfolder", "downloads folder files");
    public static PageDef Page => new("downloads-folder", "Downloads folder") { Order = 280, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyMusicPage
{
    static readonly Permission It = new("music", "musicLibrary", "Music library", "your Music library", "ms-settings:privacy-musiclibrary", "songs music library");
    public static PageDef Page => new("music", "Music library") { Order = 290, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyPicturesPage
{
    static readonly Permission It = new("pictures", "picturesLibrary", "Pictures", "your Pictures library", "ms-settings:privacy-pictures", "photos pictures images library");
    public static PageDef Page => new("pictures", "Pictures") { Order = 300, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyVideosPage
{
    static readonly Permission It = new("videos", "videosLibrary", "Videos", "your Videos library", "ms-settings:privacy-videos", "movies video library");
    public static PageDef Page => new("videos", "Videos") { Order = 310, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyFileSystemPage
{
    static readonly Permission It = new("file-system", "broadFileSystemAccess", "File system", "all your files", "ms-settings:privacy-broadfilesystemaccess", "all files drive file system");
    public static PageDef Page => new("file-system", "File system") { Order = 320, Icon = "folder", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyScreenshotsPage
{
    static readonly Permission It = new("screenshots", "graphicsCaptureProgrammatic", "Screenshots and apps", "screenshots of other apps", "ms-settings:privacy-graphicscaptureprogrammatic", "screen capture recording screenshot", Desktop: true);
    public static PageDef Page => new("screenshots", "Screenshots and apps") { Order = 330, Icon = "display", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyScreenshotBordersPage
{
    static readonly Permission It = new("screenshot-borders", "graphicsCaptureWithoutBorder", "Screenshot borders", "screenshots without the yellow border", "ms-settings:privacy-graphicscapturewithoutborder", "capture border yellow outline", Desktop: true);
    public static PageDef Page => new("screenshot-borders", "Screenshot borders") { Order = 340, Icon = "display", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyGenerativeAiPage
{
    static readonly Permission It = new("generative-ai", "systemAIModels", "Text and image generation", "Windows' generative AI", "ms-settings:privacy-systemaimodels", "ai copilot generative models text image generation");
    public static PageDef Page => new("generative-ai", "Text and image generation") { Order = 350, Icon = "sparkle", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}

[PageOf("privacy")]
public static class PrivacyPresencePage
{
    static readonly Permission It = new("presence", "humanPresence", "Presence sensing", "presence sensing", "ms-settings:privacy-presence", "human presence sensor wake on approach");
    public static PageDef Page => new("presence", "Presence sensing") { Order = 360, Icon = "eye", Help = It.Help, Reads = It.Reads, Groups = It.Groups };
}
