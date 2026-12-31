using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Mantle.UiTests.Updates.UpdatesOnScreen;

namespace Mantle.UiTests.Updates;

/// <summary>
/// Mantle installs its own updates, in the real app: looked for, fetched, checked, started, and what the next start says of it.
/// GitHub is the test's own server and the installer is made-up bytes. A test copy starts no installer: it writes down what it
/// would have started (update-started.json), and the test plays the installer's part, its result file.
/// </summary>
[TestClass]
public class UpdatesInstallTests
{
    const string Tag = PretendGitHub.Tag, New = "9.0.0", Old = "0.1.0";
    const string Auto = "settings.row.about.updates.auto";
    const string WrongSum = "the file does not have the sum GitHub gave for it";

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot(TestContext.TestName ?? "updates-install");
        Host.KillAll();
    }

    [TestMethod]
    public void A_new_Mantle_is_fetched_and_starts_by_itself_and_the_new_one_says_so_once()
    {
        const string profile = "updates-itself";
        byte[] setup = Setup();
        using var hub = new PretendGitHub(profile, setup: setup);
        string id;
        using (var k = OpenAbout(hub, profile, "light"))
        {
            k.Turns(Auto, true, "at first");
            k.Press(Look);
            Assert.IsTrue(Host.Until(() => Help(k, OfferRow).StartsWith("Downloaded.", StringComparison.Ordinal), 20000), $"the new version's row reads \"{Help(k, OfferRow)}\"\n{k.Tail()}");
            CollectionAssert.AreEqual(new[] { "Mantle-Setup.exe" }, Left(profile), "in the update folder: " + string.Join(", ", Left(profile)));
            CollectionAssert.AreEqual(setup, File.ReadAllBytes(Path.Combine(FolderOf(profile), "Mantle-Setup.exe")), "the file is not the one GitHub gave");
            Assert.IsNull(CardId(k.App, "is out"), "a card asks although Mantle does it by itself");
            Assert.IsTrue(Tray(k.App).Contains(TrayRow), "the tray has no row for it");
            k.See(Named);
            Host.Screenshot("updates-itself-ready");

            // it looks for a quiet moment once a minute, and to a test copy nobody is at the PC
            id = Started(k.App, 100_000);
            Assert.AreEqual(1, hub.Fetched, "the installer was fetched more than once");
            Assert.IsTrue(Host.Until(() => Help(k, OfferRow).StartsWith("The installer is starting", StringComparison.Ordinal), 5000), $"after the start: \"{Help(k, OfferRow)}\"");
            Assert.IsFalse(k.El(Offer).IsEnabled, "it can be pressed again while the installer starts");
            Host.Kill(k.App.Proc);   // as the installer closes it
        }

        hub.Installed(New);
        using (var next = BarApp.Launch(profile, "light", env: Env(hub)))
        {
            Assert.IsTrue(Host.Until(() => File.Exists(Path.Combine(FolderOf(profile), "up-" + id)), 45000), "the new Mantle never says that it is up:\n" + Tail(next));
            NotQuiet(next);
            Assert.IsNull(CardId(next, "Mantle was updated"), "it says so before the installer is done");
            Result(profile, id, "ok");
            long card = Card(next, $"Mantle was updated to {New}");
            Assert.AreEqual("What's new", Text(next, $"act-{card}-page"));
            Host.Screenshot("updates-itself-done");
            Assert.IsTrue(Host.Until(() => CardId(next, "Mantle was updated") == null, 25000), "the card stays:\n" + Tail(next));
            Assert.IsTrue(Host.Until(() => Left(profile).Length == 0, 10000), "left in the update folder: " + string.Join(", ", Left(profile)));
            StringAssert.Contains(Log(next), $"Mantle was updated from {Old} to {New}");
        }
        Quiet_next_start(hub, profile, "Mantle was updated", New);
    }

    [TestMethod]
    public void Switched_off_nothing_is_fetched_until_Update_now_is_pressed_on_the_card()
    {
        const string profile = "updates-asked";
        using var hub = new PretendGitHub(profile, setup: Setup());
        using var k = OpenAbout(hub, profile, "dark");
        k.Press(Auto);
        k.Turns(Auto, false, "switched off");
        Assert.IsTrue(Host.Until(() => k.Saved("updates", "auto") == "false", 5000), "the switch is not saved: " + k.Saved("updates", "auto"));
        k.Press(Look);
        long id = Card(k.App, $"Mantle {Tag} is out");
        StringAssert.Contains(Text(k.App, "body-" + id), "Mantle can install it now. It closes and starts again, which takes about a minute.");
        foreach (var (act, says) in new[] { ("update", "Update now"), ("page", "What's new"), ("later", "Later") })
            Assert.AreEqual(says, Text(k.App, $"act-{id}-{act}"));
        Assert.IsTrue(Host.Until(() => Help(k, OfferRow) == "Press Update now to install it", 5000), $"the row reads \"{Help(k, OfferRow)}\"");
        Still(k.App, "toast-" + id);
        Host.Screenshot("updates-asked-card");
        Thread.Sleep(3000);
        Assert.AreEqual(0, hub.Fetched, "it was fetched although the switch is off");
        Assert.AreEqual(0, Left(profile).Length, "in the update folder: " + string.Join(", ", Left(profile)));

        El(k.App, $"act-{id}-update").AsButton().Invoke();
        Started(k.App, 20_000);
        Assert.AreEqual(1, hub.Fetched, "the installer was fetched more than once");
    }

    [TestMethod]
    public void A_file_with_another_sum_is_never_started_and_never_kept()
    {
        const string profile = "updates-sum";
        using var hub = new PretendGitHub(profile, setup: Setup(), sum: new string('a', 64));
        using var k = OpenAbout(hub, profile, "light");
        k.Press(Look);
        Assert.IsTrue(Host.Until(() => Help(k, OfferRow) == "The download failed: " + WrongSum, 20000), $"the row reads \"{Help(k, OfferRow)}\"\n{k.Tail()}");
        Assert.AreEqual(1, hub.Fetched);
        Nothing();
        k.Press(Offer);
        k.Says("about.updates.offer", WrongSum);
        Assert.AreEqual(2, hub.Fetched, "\"Update now\" did not try again");
        Nothing();

        // the third failure in a row: Mantle stops trying and offers it to be done by hand
        Assert.IsTrue(Host.Until(() => k.El(Look).IsEnabled, 5000), "Look now stays off");
        k.Press(Look);
        long id = Card(k.App, $"Mantle {Tag} is out");
        StringAssert.Contains(Text(k.App, "body-" + id), "Mantle did not install it by itself: the download failed three times in a row; the last time: " + WrongSum);
        Assert.IsNotNull(Find(k.App, $"act-{id}-download"), "there is no Download on the card");
        Assert.IsNull(Find(k.App, $"act-{id}-update"), "the card offers what does not work");
        Host.Screenshot("updates-sum-card");
        Assert.IsFalse(Host.Until(() => File.Exists(StartedOf(profile)), 65000, 500), "a file with the wrong sum was started");   // longer than the minute between two looks at the moment
        Nothing();

        void Nothing()
        {
            Assert.AreEqual(0, Left(profile).Length, "left in the update folder: " + string.Join(", ", Left(profile)));
            Assert.IsFalse(File.Exists(StartedOf(profile)), "a file with the wrong sum was started");
        }
    }

    [TestMethod]
    public void A_version_that_did_not_start_is_said_once_and_then_only_offered_by_hand()
    {
        const string profile = "updates-back", id = "0123456789abcdef";
        if (Host.Allowed && Directory.Exists(DataOf(profile))) Directory.Delete(DataOf(profile), true);
        using var hub = new PretendGitHub(profile, setup: Setup());
        Host.Guard();
        Directory.CreateDirectory(FolderOf(profile));
        File.WriteAllBytes(Path.Combine(FolderOf(profile), "Mantle-Setup.exe"), Setup());
        File.WriteAllText(Path.Combine(FolderOf(profile), "pending.json"), new JsonObject { ["id"] = id, ["from"] = Old, ["to"] = New, ["tag"] = Tag, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }.ToJsonString());
        Result(profile, id, "rolled-back");
        using (var app = BarApp.Launch(profile, "dark", env: Env(hub)))
        {
            NotQuiet(app, HeldMs);   // the card about the update came with the start, before "not quiet" was said, and is held
            long card = Card(app, $"Mantle {New} did not start");
            StringAssert.Contains(Text(app, "body-" + card), $"{Old} was put back and works as before.");
            Still(app, "toast-" + card);
            Host.Screenshot("updates-back-card");
            Assert.IsTrue(Host.Until(() => Left(profile).Length == 0, 10000), "left in the update folder: " + string.Join(", ", Left(profile)));
            El(app, $"act-{card}-ok").AsButton().Invoke();
            Assert.IsTrue(Host.Until(() => CardId(app, "did not start") == null, 5000), "OK left the card up:\n" + Tail(app));
        }

        // the next start finds the same version by itself: not a word of the failure on its own, and Mantle leaves it to the user
        hub.Installed(Old, firstMs: 3000);
        using var next = BarApp.Launch(profile, "dark", env: Env(hub));
        NotQuiet(next, HeldMs);   // this start's own look is 3 s in: when it comes first, its card is held as well
        long offer = Card(next, $"Mantle {Tag} is out");
        StringAssert.Contains(Text(next, "body-" + offer), $"Mantle did not install it by itself: it did not start, so {Old} was put back.");
        Assert.IsNull(CardId(next, "did not start"), "the failure is said again");
        Assert.IsNotNull(Find(next, $"act-{offer}-download"), "there is no Download on the card");
        Assert.AreEqual(0, hub.Fetched, "a version that did not start was fetched again");
        Assert.AreEqual(1, Regex.Matches(Log(next), $"Mantle {Regex.Escape(New)} did not start, so").Count, "said in the log more than once:\n" + Tail(next));
    }

    // ---- the installer's part ------------------------------------------------------------------------------------------------

    /// Made-up bytes, the same every time; no program.
    static byte[] Setup() { var b = new byte[300_000]; new Random(9).NextBytes(b); return b; }

    static string FolderOf(string profile) => Path.Combine(DataOf(profile), "Mantle Update");
    static string StartedOf(string profile) => Path.Combine(DataOf(profile), "update-started.json");
    static string[] Left(string profile) => Directory.Exists(FolderOf(profile)) ? Directory.GetFiles(FolderOf(profile)).Select(f => Path.GetFileName(f)).ToArray() : [];
    static void Result(string profile, string id, string says) => File.WriteAllText(Path.Combine(FolderOf(profile), $"result-{id}.txt"), says);

    /// Waits until the installer "was started" and answers the update's number.
    static string Started(BarApp app, int ms)
    {
        string path = StartedOf(app.Profile), folder = FolderOf(app.Profile);
        Assert.IsTrue(Host.Until(() => File.Exists(path), ms, 250), $"no installer was started in {ms / 1000} s:\n" + Tail(app));
        var o = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.AreEqual(Path.Combine(folder, "Mantle-Setup.exe"), (string?)o["file"], true);
        Assert.AreEqual(folder, (string?)o["folder"], true);
        var m = Regex.Match((string?)o["arguments"] ?? "", @"^/S /UPDATE=([0-9a-f]{16})\z");
        Assert.IsTrue(m.Success, "started with: " + (string?)o["arguments"]);
        var was = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "pending.json")))!;
        Assert.AreEqual($"{m.Groups[1].Value} {Old} {New} {Tag}", $"{was["id"]} {was["from"]} {was["to"]} {was["tag"]}", "pending.json");
        return m.Groups[1].Value;
    }

    /// One more start with nothing left to say: its own look finds nothing newer, and no card came.
    static void Quiet_next_start(PretendGitHub hub, string profile, string words, string version)
    {
        hub.Installed(version, firstMs: 3000);
        long before = BarApp.LogLength(profile);
        using var app = BarApp.Launch(profile, "light", env: Env(hub));
        NotQuiet(app);
        Assert.IsTrue(Host.Until(() => BarApp.LogSince(profile, before).Contains("looked: current", StringComparison.Ordinal), 20000), "it did not look by itself:\n" + Tail(app));
        Assert.IsNull(CardId(app, words), "it is said again at the next start");
        Assert.IsFalse(BarApp.LogSince(profile, before).Contains(words, StringComparison.Ordinal), "the log says it again");
    }
}
