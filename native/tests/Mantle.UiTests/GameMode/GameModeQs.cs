using FlaUI.Core.AutomationElements;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.GameMode;

/// <summary>Quick settings with "More settings" open, where the Game mode row is, used with the real mouse.</summary>
sealed class GameModeQs
{
    public readonly BarApp App;
    public readonly string Dir;
    public readonly IntPtr H;
    public readonly AutomationElement W;

    public GameModeQs(BarApp app, string dir)
    {
        App = app; Dir = dir;
        Click(app.Find("bar.volume"));
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Quick settings")), 3000), "quick settings did not open");
        H = h; W = Host.Uia.FromHandle(h);
        // the row takes a press only once the pop-up is on screen (a press before "shown at" can be lost)
        Has("pop-up Quick settings: shown at", "quick settings never said it was on screen");
        var row = El("qs.more.row");
        Host.Until(() => { var a = row.BoundingRectangle; Thread.Sleep(150); return a == row.BoundingRectangle; }, 3000);   // the entrance has ended
        QsClick.Until(row, () => Log.Contains("qs: the More settings view opened", StringComparison.Ordinal), 3000);
        Has("qs: the More settings view opened", "More settings did not open", 500);   // the failure, with the log's end
        Thread.Sleep(350);
    }

    public string Log => FrameProbe.Log(Dir);
    public void Has(string needle, string why, int ms = 8000) => Host.LogContains(() => Log, needle, why, ms);

    public int Count(string what)
    {
        string s = Log;
        int n = 0;
        for (int i = 0; (i = s.IndexOf(what, i, StringComparison.Ordinal)) >= 0; i += what.Length) n++;
        return n;
    }

    public static void Click(AutomationElement e) { var r = e.BoundingRectangle; ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2); Thread.Sleep(350); }
    public void Click(string id) => Click(El(id));
    public AutomationElement? Try(string id) => W.FindFirstDescendant(cf => cf.ByAutomationId(id));

    public AutomationElement El(string id, int ms = 3000)
    {
        var e = Host.Until(() => Try(id), ms);
        Assert.IsNotNull(e, $"no {id} in the quick-settings pop-up");
        return e!;
    }

    public string Status(string id) => El(id).Properties.ItemStatus.ValueOrDefault ?? "";

    public void Says(string id, string want, int ms = 8000) =>
        Assert.IsTrue(Host.Until(() => El(id).Name == want, ms), $"{id} says \"{El(id).Name}\", not \"{want}\"\n{(Log is { Length: > 1500 } l ? l[^1500..] : Log)}");
}
