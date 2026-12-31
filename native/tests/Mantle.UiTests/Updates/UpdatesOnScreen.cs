using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Updates;

/// <summary>Mantle's own banners, its tray rows and Settings > About Mantle, as the update tests read them.</summary>
static class UpdatesOnScreen
{
    public const string Banners = "Mantle notifications", TrayRow = "Update Mantle to " + PretendGitHub.Tag;
    public const string Last = "settings.group.about.updates.last", Named = "settings.group.about.updates.offer", Look = "settings.row.about.updates.look", Offer = "settings.row.about.updates.offer";

    /// The keys of the two rows whose help is read (Help).
    public const string LastRow = "about.updates.last", OfferRow = "about.updates.offer";
    /// A card posted before the test said "not quiet" is held, and so is every card after it, until Mantle tries again a minute later (ToastsFeature.OwnRetryMs).
    public const int HeldMs = 75_000;

    /// Where a test copy keeps everything (its --user-data).
    public static string DataOf(string profile) => Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
    public static string Log(BarApp app) => BarApp.LogSince(app.Profile, 0);
    public static string Tail(BarApp app) { string l = Log(app); return l.Length > 1800 ? l[^1800..] : l; }

    /// Settings open at About Mantle, with Windows' quiet state stood in for by a card of the test's own that is taken away again.
    public static SettingsRig OpenAbout(PretendGitHub hub, string profile, string theme)
    {
        var k = new SettingsRig(profile, theme, madeUp: false, env: Env(hub));
        try
        {
            NotQuiet(k.App);
            k.Open();
            k.Press("settings.side.about");
            k.Heading("About Mantle");
            k.El(Look, 8000);
            return k;
        }
        catch { k.Dispose(); throw; }
    }

    /// The environment of a copy that asks the pretend GitHub and has Windows' quiet state stood in for (<see cref="NotQuiet"/>).
    public static Dictionary<string, string> Env(PretendGitHub hub)
    {
        var env = hub.Env;
        env["MANTLE_TEST_TOASTS"] = """[{"cmd":"testOwn","key":"quiet","dnd":0,"quns":5,"title":"Not quiet"},{"cmd":"testOwn","key":"quiet","drop":true}]""";
        return env;
    }

    /// From here on Windows is "not quiet", whatever the runner is: said by a card of the test's own that is taken away again.
    public static void NotQuiet(BarApp app, int ms = 15_000)
    {
        Second(app, "--test-surface=show:toasts");
        Card(app, "Not quiet", ms);
        Second(app, "--test-surface=show:toasts");
        Assert.IsTrue(Host.Until(() => CardId(app, "Not quiet") == null, 8000), "the test's own card stays:\n" + Tail(app));
    }

    public static void Second(BarApp app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={DataOf(app.Profile)}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the second start (" + arg + ") did not exit in 20 s");
    }

    /// The tray's rows as the app has them now.
    public static string Tray(BarApp app)
    {
        int had = Count(Log(app));
        Second(app, "--test-tray");
        Assert.IsTrue(Host.Until(() => Count(Log(app)) > had, 5000), "the tray's rows were not said:\n" + Tail(app));
        return Regex.Matches(Log(app), TrayLine)[^1].Value;
    }
    /// The rows joined by " | ". The first one is Mantle's health, whose words are the machine's own: a runner may have something to look at.
    const string TrayLine = @"test-tray: [^\r\n]* \| [^\r\n]*";
    static int Count(string log) => Regex.Matches(log, TrayLine).Count;

    /// What a screen reader hears of a row (its key, "about.updates.offer"): on its control, or on the row itself when it has none.
    public static string Help(SettingsRig k, string row)
    {
        try { return (k.Try("settings.row." + row) ?? k.Try("settings.group." + row))?.Properties.HelpText.ValueOrDefault ?? ""; }
        catch (Exception e) when (BarApp.Gone(e)) { return ""; }
    }

    static AutomationElement? Window(BarApp app)
    {
        IntPtr h = Win32.WindowsOf(app.Proc.Id, Banners).Where(Win32.IsWindowVisible).FirstOrDefault();
        return h == IntPtr.Zero ? null : Host.Uia.FromHandle(h);
    }

    public static AutomationElement? Find(BarApp app, string id)
    {
        try { return Window(app)?.FindFirstDescendant(cf => cf.ByAutomationId(id)); }
        catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    public static AutomationElement El(BarApp app, string id)
    {
        AutomationElement? e = Host.Until(() => Find(app, id), 5000);
        Assert.IsNotNull(e, $"\"{id}\" is not on the banner:\n" + Tail(app));
        return e!;
    }

    public static string Text(BarApp app, string id) => El(app, id).Name;

    /// The number of the banner whose title has these words, null when there is none.
    public static object? CardId(BarApp app, string words)
    {
        try
        {
            foreach (var e in Window(app)?.FindAllDescendants() ?? [])
                if (e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("title-", StringComparison.Ordinal) && e.Name.Contains(words, StringComparison.Ordinal))
                    return long.Parse(id["title-".Length..], System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (BarApp.Gone(e)) { }
        return null;
    }

    public static long Card(BarApp app, string words, int ms = 15_000)
    {
        object? id = Host.Until(() => CardId(app, words), ms);
        Assert.IsNotNull(id, $"no banner says \"{words}\":\n" + Tail(app));
        return (long)id!;
    }

    public static Rectangle Still(BarApp app, string id)
    {
        Rectangle last = default;
        Assert.IsTrue(Host.Until(() => { Rectangle r = Find(app, id)?.BoundingRectangle ?? default; bool same = !r.IsEmpty && r == last; last = r; return same; }, 6000, 200), $"\"{id}\" does not come to rest:\n" + Tail(app));
        return last;
    }
}
