using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Accounts (ui/settings/sections/accounts.js). Everything about the account itself is only shown: Windows keeps
/// those changes to its own screens. The list keys are hashed, so no address or user name ends up in an accessibility id.</summary>
[Section]
public static class AccountsSection
{
    public static SectionDef Section => new("accounts", "Accounts")
    {
        Icon = "person", Order = 60, Help = "Your info, sign-in options, other users", Keywords = "account user profile microsoft account sign in login",
    };
}

static class Account
{
    public static Read Info => Read.Verb("info", "accounts.info", 10000);
    public static Read Linked => Read.Verb("linked", "accounts.linked", 10000);
    public const string People = "The accounts", Work = "Work or school access";

    public static string Many(int n) => n == 1 ? "1 account" : n + " accounts";

    /// A row that only shows.
    public static StatusRow Row(string id, string label, string from, string lead, string words, Func<Reading, Look> show) => new(id, label)
    {
        From = from, ReadLead = lead, Keywords = words, Show = r => show(r[from]),
    };

    public static ListRow List(string id, string label, string from, string lead, string words, string empty, Func<Reading, IEnumerable<ListItem>> items) => new(id, label)
    {
        From = from, ReadLead = lead, Keywords = words, Empty = empty, Show = r => new Look { Items = [.. items(r[from])] },
    };
}

[PageOf("accounts")]
public static class AccountInfoPage
{
    const string P = "accounts.info", Lead = "Your account";

    public static PageDef Page => new("info", "Your info")
    {
        Order = 0, Icon = "person", Help = "Name, picture, account type", Reads = [Account.Info],
        Groups =
        [
            new((string?)null, new PictureRow(P + ".face", "")
            {
                Show = r => r["info"].Some("picture") is { } src ? new Look { Data = new PictureData(src) } : Look.Hide,
            }),
            new((string?)null,
                Account.Row(P + ".name", "Name", "info", Lead, "account name profile", r => new Look
                {
                    Value = r.Some("name") ?? "—", Help = r.Some("user") is { } u && u != r.Some("name") ? "Signed in as " + u : null, Info = r.Some("readOnly"), Reason = r.Some("why"),
                }) with { SearchLabel = "Your name", Uris = ["ms-settings:yourinfo"] },
                Account.Row(P + ".kind", "Account type", "info", Lead, "microsoft account local account", r => new Look
                {
                    Value = r.Text("kind") switch
                    {
                        "microsoft" => "Microsoft account", "local" => "Local account", "domain" => "Domain account", "work" => "Work or school account", var other => other ?? "—",
                    },
                    Help = r.Some("email") ?? (r.Some("domain") is { } d ? "Domain " + d : null), Info = r.Some("readOnly"),
                }),
                Account.Row(P + ".role", "Administrator", "info", Lead, "admin administrator standard", r => new Look
                {
                    Value = r.Yes("admin") ? "Administrator" : "Standard user", Tone = r.Yes("admin") ? Tone.Info : null, Info = r.Some("readOnly"),
                    Help = !r.Yes("admin") ? null : r.Yes("elevated") ? "Mantle is running with administrator rights now" : "Windows asks before an app uses administrator rights (UAC)",
                }) with { SearchLabel = "Administrator or standard user" },
                Account.Row(P + ".picture", "Account picture", "info", Lead, "profile picture photo avatar", r => new Look
                {
                    Value = r.Has("picture") ? "Set" : "Default", Info = r.Some("pictureWhy") ?? r.Some("readOnly"),
                })),
        ],
    };
}

[PageOf("accounts")]
public static class SignInPage
{
    const string P = "accounts.signin", Lead = "The sign-in options";

    static ToggleRow Switch(string id, string name, string label, string help, string words) => new(id, label)
    {
        From = "signin", ReadLead = Lead, Help = help, Keywords = words,
        Write = Write.Verb("accounts.signinSet", v => new() { ["name"] = name, ["on"] = v.On }, r => r.Value("now"), 8000),
        Show = r => new Look
        {
            Value = r["signin"].Yes($"switches.{name}.on"), Info = r["signin"].Yes($"switches.{name}.set") ? null : "Not set yet: Windows' default (Off) applies",
        },
    };

    public static PageDef Page => new("signin", "Sign-in options")
    {
        Order = 1, Icon = "key", Help = "Windows Hello, password, dynamic lock", Reads = [Read.Verb("signin", "accounts.signin", 10000), Account.Info],
        Groups =
        [
            new("Ways to sign in",
                Account.Row(P + ".hello", "Windows Hello: face, fingerprint and PIN", "signin", Lead, "pin face fingerprint facial recognition biometric", r => new Look
                {
                    Value = r.Yes("hello.policyOff") ? "Turned off by a policy" : r.Num("hello.sensors") switch
                    {
                        > 0 and var n => Say.Plural((int)n, "sensor") + " on this PC", 0 => "No face or fingerprint sensor", _ => "Not known",
                    },
                    Help = "A PIN works on every PC; face and fingerprint need a sensor", Info = r.Some("hello.readOnly"),
                }) with { SearchLabel = "Windows Hello", Uris = ["ms-settings:signinoptions"] },
                new StatusRow(P + ".password", "Password")
                {
                    From = "signin", ReadLead = Lead, Keywords = "change password last set",
                    Show = r => new Look
                    {
                        Value = AppsText.Day(r["info"].Num("passwordSet")) is { } day ? "Last set " + day
                            : r["info"].Text("kind") == "microsoft" ? "Your Microsoft account password" : "—",
                        Info = r["signin"].Some("password"),
                    },
                }),
            new("Additional settings",
                Switch(P + ".dynamic-lock", "dynamicLock", "Dynamic lock", "Locks the PC when your paired phone goes out of range", "lock when away phone bluetooth") with
                { Uris = ["ms-settings:signinoptions-dynamiclock"] },
                Switch(P + ".restart-apps", "restartApps", "Restart apps", "Save my restartable apps and restart them when I sign back in", "restart apps sign back in") with
                { SearchLabel = "Restart apps after signing in" },
                Account.Row(P + ".finish-setup", "Use my sign-in info to finish setting up after an update", "signin", Lead, "arso automatic sign in after update", r => new Look
                {
                    Value = Say.OnOff(r.Yes("signinInfo.on")), Info = r.Some("signinInfo.readOnly"),
                })),
        ],
    };
}

[PageOf("accounts")]
public static class EmailAccountsPage
{
    public static PageDef Page => new("email", "Email & accounts")
    {
        Order = 2, Icon = "mail", Help = "Accounts used by apps", Reads = [Account.Linked],
        Groups =
        [
            new((string?)null, Account.Row("accounts.email", "Accounts used by email, calendar and contacts", "linked", Account.People, "email calendar contacts accounts used by other apps",
                r => new Look { Value = Account.Many(r.List("microsoftAccounts").Count), Info = r.Some("emailReadOnly") }) with
                { SearchLabel = "Email & accounts", Uris = ["ms-settings:emailandaccounts"] }),
            new("Microsoft accounts", Account.List("accounts.email.list", "", "linked", Account.People, "microsoft account outlook", "No Microsoft account is added to this PC",
                r => r.List("microsoftAccounts").Select(a => new ListItem(Perso.KeyOf(a.Text("") ?? ""), a.Text("") ?? "") { Value = "Microsoft account" })) with
                { SearchLabel = "Microsoft accounts on this PC" }),
        ],
    };
}

[PageOf("accounts")]
public static class FamilyPage
{
    public static PageDef Page => new("family", "Family")
    {
        Order = 3, Icon = "family", Help = "Family Safety", Reads = [Account.Linked],
        Groups =
        [
            new((string?)null, Account.Row("accounts.family", "Your family", "linked", "Family", "family safety parental controls child screen time",
                r => new Look { Value = "Managed online", Info = r.Some("familyReadOnly") }) with
                { SearchLabel = "Family", Help = "Screen time, content filters and activity for family members", Uris = ["ms-settings:family-group"] }),
        ],
    };
}

[PageOf("accounts")]
public static class WindowsBackupPage
{
    const string Lead = "Windows backup";

    public static PageDef Page => new("backup", "Windows backup")
    {
        Order = 4, Icon = "cloud", Help = "OneDrive folder backup", Reads = [Account.Linked],
        Groups =
        [
            new((string?)null, Account.Row("accounts.backup.onedrive", "OneDrive", "linked", Lead, "onedrive backup cloud sync", r => new Look
            {
                Value = r.Yes("backup.signedIn") ? "Signed in" : r.Yes("backup.oneDrive") ? "Installed, not signed in" : "Not installed",
                Tone = r.Yes("backup.signedIn") ? Tone.Ok : null, Help = r.Some("backup.account"), Info = r.Some("backup.readOnly"),
            }) with { Uris = ["ms-settings:backup"] }),
            new("OneDrive folder backup", Account.List("accounts.backup.folders", "", "linked", Lead, "desktop documents pictures backup", "Windows named no folders",
                r => r.List("backup.folders").Select(f => new ListItem(GroupDef.Key(f.Text("name") ?? ""), f.Text("name") ?? "") { Value = f.Yes("backedUp") ? "Backed up" : "Not backed up" })) with
                { SearchLabel = "Folders backed up to OneDrive" }),
        ],
    };
}

[PageOf("accounts")]
public static class OtherUsersPage
{
    const string Lead = "The accounts on this PC";

    public static PageDef Page => new("users", "Other users")
    {
        Order = 5, Icon = "people", Help = "Accounts on this PC", Reads = [Read.Verb("users", "accounts.users", 10000)],
        Groups =
        [
            new((string?)null, Account.Row("accounts.users", "Other users", "users", Lead, "add user family other people accounts", r =>
            {
                int others = r.List("items").Count(u => !u.Yes("you"));
                return new Look { Value = others == 1 ? "1 other account" : others + " other accounts", Info = r.Some("readOnly") };
            }) with { Uris = ["ms-settings:otherusers"] }),
            new("Accounts on this PC", Account.List("accounts.users.list", "", "users", Lead, "local accounts users administrator", "No other accounts",
                r => r.List("items").Select(u =>
                {
                    string name = u.Text("name") ?? "";
                    return new ListItem(Perso.KeyOf(name), (u.Some("fullName") ?? name) + (u.Yes("you") ? " (you)" : ""))
                    {
                        Help = AppsText.Dots(u.Some("fullName") is null ? null : name, u.Yes("admin") ? "Administrator" : "Standard user"), Value = u.Yes("enabled") ? "Enabled" : "Disabled",
                    };
                })) with { SearchLabel = "Accounts on this PC" }),
        ],
    };
}

[PageOf("accounts")]
public static class WorkAccessPage
{
    public static PageDef Page => new("work", "Access work or school")
    {
        Order = 6, Icon = "work", Help = "Entra ID, domain, device management", Reads = [Account.Linked],
        Groups =
        [
            new((string?)null, Account.Row("accounts.work", "Access work or school", "linked", Account.Work, "work school azure ad entra domain join mdm", r => new Look
            {
                Value = r.List("work").Count is > 0 and var n ? n + " connected" : "Not connected", Info = r.Some("workReadOnly"),
            }) with { Help = "Your organization's email, apps and network", Uris = ["ms-settings:workplace"] }),
            new((string?)null, Account.List("accounts.work.list", "", "linked", Account.Work, "organization managed", "No work or school account is connected",
                r => r.List("work").Select((w, i) => new ListItem("w" + i, w.Some("account") ?? w.Text("kind") ?? "") { Value = w.Text("kind") })) with
                { SearchLabel = "Connected work or school accounts" }),
        ],
    };
}
