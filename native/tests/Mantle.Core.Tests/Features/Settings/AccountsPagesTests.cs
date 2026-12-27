using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Accounts: what each page shows, the two switches, and that no address gets into an id. Made-up people only.
public class AccountsPagesTests
{
    const string Ai = "accounts.info.", Si = "accounts.signin.", Mail = "someone@example.com";
    static PageTest Open(PageDef page, FakeRoad road) => PageTest.Open("accounts", page, road);
    static FakeRoad Linked(string body) => new FakeRoad().Answer("accounts.linked", "{\"ok\":true," + body + "}");
    static void NoAddressInIds(PageTest t)
    {
        foreach (var r in t.Page.View.Rows) { Assert.DoesNotContain("@", r.Id); Assert.All(r.Items, i => Assert.DoesNotContain("someone", i.Item.Key)); }
    }

    [Fact]
    public void Your_info_shows_the_name_kind_role_and_picture()
    {
        using var t = Open(AccountInfoPage.Page, new FakeRoad().Answer("accounts.info",
            """{"ok":true,"name":"Some One","user":"someone","kind":"microsoft","email":"someone@example.com","admin":true,"elevated":false,"picture":"data:image/png;base64,AAAA","readOnly":"Windows changes this on its own screen"}"""));
        Assert.Equal("Some One", t[Ai + "name"].Value.Text); Assert.Equal("Signed in as someone", t[Ai + "name"].Help);
        Assert.Equal("Microsoft account", t[Ai + "kind"].Value.Text); Assert.Equal(Mail, t[Ai + "kind"].Help);
        Assert.Equal("Administrator", t[Ai + "role"].Value.Text); Assert.StartsWith("Windows asks before", t[Ai + "role"].Help);
        Assert.Equal("Set", t[Ai + "picture"].Value.Text); Assert.True(t.Has(Ai + "face"));
        foreach (var id in new[] { "name", "kind", "role", "picture" }) Assert.StartsWith("Windows changes this on its own screen", t[Ai + id].Info);
        NoAddressInIds(t);
    }

    [Fact]
    public void A_plain_account_and_one_that_cannot_be_read_say_so()
    {
        using var t = Open(AccountInfoPage.Page, new FakeRoad().Answer("accounts.info", """{"ok":true,"name":"pc","user":"pc","kind":"domain","domain":"CLUB","admin":false,"pictureWhy":"No picture is set"}"""));
        Assert.Null(t[Ai + "name"].Help); Assert.Equal("Domain account", t[Ai + "kind"].Value.Text); Assert.Equal("Domain CLUB", t[Ai + "kind"].Help);
        Assert.Equal("Standard user", t[Ai + "role"].Value.Text); Assert.Equal("Default", t[Ai + "picture"].Value.Text); Assert.False(t.Has(Ai + "face"));
        using var bad = Open(AccountInfoPage.Page, new FakeRoad().Answer("accounts.info", """{"ok":false,"reason":"Windows did not answer"}"""));
        Assert.StartsWith("Your account could not be read: Windows did not answer", bad[Ai + "name"].Reason);
    }

    static readonly string Me = """{"ok":true,"kind":"microsoft"}""";

    [Fact]
    public void Sign_in_options_show_and_the_two_switches_are_sent()
    {
        var sw = JsonNode.Parse("""{"dynamicLock":{"on":false},"restartApps":{"on":true,"set":true}}""")!;
        var road = new FakeRoad().Answer("accounts.info", Me)
            .Answer("accounts.signin", _ => """{"ok":true,"hello":{"sensors":1,"readOnly":"Set up in Windows"},"password":"Changed online","signinInfo":{"on":true,"readOnly":"Windows keeps it"},"switches":""" + sw.ToJsonString() + "}")
            .Answer("accounts.signinSet", a => { sw[(string)a!["name"]!] = new JsonObject { ["on"] = a["on"]!.DeepClone(), ["set"] = true }; return new JsonObject { ["ok"] = true, ["now"] = a["on"]!.DeepClone() }.ToJsonString(); });
        using var t = Open(SignInPage.Page, road);
        Assert.Equal("1 sensor on this PC", t[Si + "hello"].Value.Text); Assert.StartsWith("Set up in Windows", t[Si + "hello"].Info);
        Assert.Equal("Your Microsoft account password", t[Si + "password"].Value.Text); Assert.StartsWith("Changed online", t[Si + "password"].Info);
        Assert.Equal("On", t[Si + "finish-setup"].Value.Text);
        Assert.StartsWith("Not set yet: Windows' default (Off) applies", t[Si + "dynamic-lock"].Info); Assert.Null(t[Si + "restart-apps"].Info);
        t.Page.Change(Si + "dynamic-lock", true);
        Assert.Equal("""accounts.signinSet {"name":"dynamicLock","on":true}""", road.Last("accounts.signinSet"));
        Assert.True(t[Si + "dynamic-lock"].Value.On); Assert.Null(t[Si + "dynamic-lock"].Info);
        t.Page.Change(Si + "restart-apps", false);
        Assert.Equal("""accounts.signinSet {"name":"restartApps","on":false}""", road.Last("accounts.signinSet"));
    }

    [Theory]
    [InlineData("""{"policyOff":true,"sensors":2}""", "Turned off by a policy")]
    [InlineData("""{"sensors":2}""", "2 sensors on this PC")]
    [InlineData("""{"sensors":0}""", "No face or fingerprint sensor")]
    [InlineData("{}", "Not known")]
    public void Windows_Hello_says_what_this_PC_has(string hello, string says)
    {
        using var t = Open(SignInPage.Page, new FakeRoad().Answer("accounts.info", """{"ok":true,"kind":"local","passwordSet":1700000000000}""").Answer("accounts.signin", "{\"ok\":true,\"hello\":" + hello + "}"));
        Assert.Equal(says, t[Si + "hello"].Value.Text); Assert.StartsWith("Last set ", t[Si + "password"].Value.Text);
    }

    [Fact]
    public void A_refused_switch_goes_back_and_says_why()
    {
        using var t = Open(SignInPage.Page, new FakeRoad().Answer("accounts.info", Me).Answer("accounts.signin", """{"ok":true,"switches":{"dynamicLock":{"on":false}}}""").Answer("accounts.signinSet", """{"ok":false,"reason":"no phone is paired"}"""));
        t.Page.Change(Si + "dynamic-lock", true);
        Assert.False(t[Si + "dynamic-lock"].Value.On); Assert.Contains("no phone is paired", t[Si + "dynamic-lock"].Reason, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Email_accounts_are_listed_by_name_and_keyed_without_the_address()
    {
        using var t = Open(EmailAccountsPage.Page, Linked("""  "microsoftAccounts":["someone@example.com"],"emailReadOnly":"Windows adds and removes these" """));
        Assert.Equal("1 account", t["accounts.email"].Value.Text); Assert.StartsWith("Windows adds and removes these", t["accounts.email"].Info);
        Assert.Equal(Mail, t["accounts.email.list"].Items.Single().Item.Label); NoAddressInIds(t);
        using var none = Open(EmailAccountsPage.Page, Linked("\"microsoftAccounts\":[]"));
        Assert.Equal("0 accounts", none["accounts.email"].Value.Text); Assert.Equal("No Microsoft account is added to this PC", none["accounts.email.list"].Empty);
    }

    [Fact]
    public void Family_and_Windows_backup_show_what_Windows_says()
    {
        var road = Linked("""  "familyReadOnly":"Microsoft keeps it online","backup":{"oneDrive":true,"signedIn":true,"account":"someone@example.com","readOnly":"OneDrive changes it","folders":[{"name":"Desktop","backedUp":true},{"name":"Music","backedUp":false}]} """);
        using var f = Open(FamilyPage.Page, road);
        Assert.Equal("Managed online", f["accounts.family"].Value.Text); Assert.StartsWith("Microsoft keeps it online", f["accounts.family"].Info);
        using var b = Open(WindowsBackupPage.Page, road);
        Assert.Equal("Signed in", b["accounts.backup.onedrive"].Value.Text); Assert.Equal(Mail, b["accounts.backup.onedrive"].Help);
        Assert.Equal(["Backed up", "Not backed up"], b["accounts.backup.folders"].Items.Select(i => i.Item.Value));
        using var out1 = Open(WindowsBackupPage.Page, Linked("\"backup\":{\"oneDrive\":true}")); Assert.Equal("Installed, not signed in", out1["accounts.backup.onedrive"].Value.Text);
        using var out2 = Open(WindowsBackupPage.Page, Linked("\"backup\":{}")); Assert.Equal("Not installed", out2["accounts.backup.onedrive"].Value.Text);
    }

    [Fact]
    public void Other_users_leave_you_out_of_the_count_and_mark_you_in_the_list()
    {
        using var t = Open(OtherUsersPage.Page, new FakeRoad().Answer("accounts.users",
            """{"ok":true,"readOnly":"Only shown","items":[{"name":"someone","fullName":"Some One","you":true,"admin":true,"enabled":true},{"name":"guest","enabled":false}]}"""));
        Assert.Equal("1 other account", t["accounts.users"].Value.Text);
        var all = t["accounts.users.list"].Items;
        Assert.Equal(["Some One (you)", "guest"], all.Select(i => i.Item.Label)); Assert.Equal(["someone · Administrator", "Standard user"], all.Select(i => i.Item.Help));
        Assert.Equal(["Enabled", "Disabled"], all.Select(i => i.Item.Value)); NoAddressInIds(t);
    }

    [Fact]
    public void Work_access_lists_what_is_connected()
    {
        using var t = Open(WorkAccessPage.Page, Linked("""  "work":[{"account":"someone@example.com","kind":"Work account"},{"kind":"Domain"}],"workReadOnly":"Windows connects these" """));
        Assert.Equal("2 connected", t["accounts.work"].Value.Text); Assert.Equal([Mail, "Domain"], t["accounts.work.list"].Items.Select(i => i.Item.Label)); NoAddressInIds(t);
        using var none = Open(WorkAccessPage.Page, Linked("\"work\":[]"));
        Assert.Equal("Not connected", none["accounts.work"].Value.Text); Assert.Equal("No work or school account is connected", none["accounts.work.list"].Empty);
    }
}
