using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Tests.Features.Toasts;
using Xunit;
using static Mantle.Core.Tests.Features.Toasts.ToastsFeatureTests;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Settings > Notifications against the REAL banner feature's own answers (toasts.state), on fakes: no notification is
/// read, no setting of Windows is touched.</summary>
public class NotificationsBannersTests
{
    const string B = "notifications.banners";

    static async Task<string> State(Rig r)
    {
        var a = await r.Bus.CallAsync("toasts.state");
        Assert.True(a.Ok, a.Error);
        return a.Result.GetRawText();
    }

    [Fact]
    public void The_rows_read_the_real_banner_features_answers() => T(async (r, w) =>
    {
        ToastsFeatureTests.Sidecar(r, w); w.Watch = "{\"ok\":true,\"watching\":true,\"coming\":true,\"changes\":\"event\"}";
        r.Host.Load(new[] { Desc(w) });
        await r.Host.Installed;
        r.Platform.Start();
        await Settle();

        // running: the switch is on and the page says whose banners
        var page = new SystemWorld { Toasts = await State(r) };
        using var t = PageTest.Open("system", NotificationsPage.Page, page.Road);
        Assert.True(t[B].Value.On);
        Assert.StartsWith("On", t[B + ".state"].Value.Text);
        Assert.StartsWith("Banners: Mantle", t[B + ".status"].Help);
        Assert.Null(t[B + ".status"].Reason);
        Assert.False(t.Has(B + ".access"));

        // the right to read is lost: Windows' own again, said with the way to the setting
        w.List = "{\"ok\":true,\"access\":\"Denied\",\"toasts\":[]}";
        r.Platform.Raise("notifications");
        await Settle();
        page.Toasts = await State(r);
        t.AdvanceMs(10_000);
        Assert.Equal("Waiting for access", t[B + ".state"].Value.Text);
        Assert.StartsWith("Banners: Windows' own", t[B + ".status"].Reason);
        t.Page.Press(B + ".access");
        Assert.Equal("""settings.openWindows {"uri":"ms-settings:privacy-notifications"}""", page.Road.Last("settings.openWindows"));
    }, test: false);
}
