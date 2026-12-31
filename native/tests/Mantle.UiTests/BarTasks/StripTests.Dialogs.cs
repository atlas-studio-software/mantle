using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarTasks;

/// <summary>
/// An app whose own dialog is in front is the app in front: its icon keeps the mark, and a click on it never puts the window away
/// under a question that waits (BAR-049, BAR-198). A box that lets the window be used (a Find box) goes down with it.
/// </summary>
public partial class StripTests
{
    [TestMethod]
    public void An_apps_own_dialog_keeps_its_icon_lit_and_a_click_brings_the_dialog_never_minimises_under_it()
    {
        const string profile = "uitest-strip-dialog";
        _profile = profile;
        string tag = Guid.NewGuid().ToString("N")[..6];
        var pins = PinFolder("dialog-" + tag, ("Alpha Shell", PowerShellExe));
        using var app = BarApp.Launch(profile, env: new Dictionary<string, string> { ["MANTLE_TEST_PINS_DIR"] = pins });
        using var other = new Host.Fixture($"Strip other {tag}", 560, 60, "pwsh.exe");

        // one window; over it a question of its own that blocks it, and once that is answered a box that doesn't
        string main = $"Strip owner {tag}", ask = $"Ask first {tag}", find = $"Find box {tag}";
        string Form(string v, string title, int x, int w) => $"${v} = New-Object System.Windows.Forms.Form; ${v}.Text = '{title}'; ${v}.StartPosition = 'Manual'; " +
            $"${v}.Location = New-Object System.Drawing.Point({x}, 160); ${v}.Size = New-Object System.Drawing.Size({w}, {w * 2 / 3}); ";
        string script = "Add-Type -AssemblyName System.Windows.Forms; Add-Type -AssemblyName System.Drawing; " + Form("m", main, 60, 420) + Form("d", ask, 120, 240) + Form("b", find, 160, 240) +
            "$m.Add_Shown({ [void]$d.ShowDialog($m); $b.Show($m) }); [System.Windows.Forms.Application]::Run($m)";
        var psi = new ProcessStartInfo(PowerShellExe) { UseShellExecute = false };
        foreach (var s in new[] { "-NoProfile", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) }) psi.ArgumentList.Add(s);
        var proc = Host.Track(Process.Start(psi)!);
        try {
            IntPtr hMain = IntPtr.Zero, hAsk = IntPtr.Zero, hFind = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => (hMain = Win32.WindowsOf(proc.Id, main).FirstOrDefault()) != IntPtr.Zero && (hAsk = Win32.WindowsOf(proc.Id, ask).FirstOrDefault()) != IntPtr.Zero, 30000, 200),
                $"in 30 s the made-up app did not show its window and its dialog ({hMain}, {hAsk})");

            var cs = new List<Cell>();
            Cell? Main() { cs = Cells(app); return Named(cs, main); }
            string Why() => $"{Describe(cs)} (in front: '{Win32.Title(Win32.GetForegroundWindow())}'; window minimised: {Win32.IsIconic(hMain)}); the app's click lines: {ClickLines(profile)}";
            void Lit(IntPtr front, string what) => Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == front && Main() is { Active: true } && !Win32.IsIconic(hMain), 6000, 150), $"{what}: {Why()}");
            void OtherInFront(string what)
            {
                Assert.IsTrue(Host.Until(() => Main() is { Open: true } && Named(cs, other.Title) is { Open: true }, 20000, 250), $"{what}: the strip does not show both apps: {Why()}");
                if (Win32.GetForegroundWindow() != other.Hwnd) Click(Named(cs, other.Title)!, app: app);
                Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == other.Hwnd && Main() is { Active: false } && Named(cs, other.Title) is { Active: true }, 6000, 150),
                    $"{what}: with another app in front the mark did not go to it: {Why()}");
            }

            OtherInFront("before the first click");
            Click(Main()!, app: app);
            Lit(hAsk, "a click on an app with a question up did not bring the question and the mark");
            Assert.AreEqual(1, cs.Count(c => c.Active), $"more than one icon is marked as in front: {Why()}");

            // the click on the lit icon: the question stays where it is, over its window
            Click(Main()!, app: app);
            for (int i = 0; i < 10; i++) {
                Assert.IsFalse(Win32.IsIconic(hMain), $"a click on the lit icon put the window away under its question: {Why()}");
                Thread.Sleep(100);
            }
            Assert.IsTrue(Win32.IsWindowVisible(hAsk), $"the question is gone after a click on the lit icon: {Why()}");
            Lit(hAsk, "after a click on the lit icon the question is not in front with the mark on its app");

            // answered: a box that leaves the window free. Its app is lit too, and now the click puts both away and brings both back
            Win32.PostMessageW(hAsk, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            Assert.IsTrue(Host.Until(() => (hFind = Win32.WindowsOf(proc.Id, find).FirstOrDefault()) != IntPtr.Zero, 10000, 150), $"the made-up app's second box did not come: {Why()}");
            Lit(hFind, "with a box of the app's own in front its icon is not lit");
            Click(Main()!, app: app);
            Assert.IsTrue(Host.Until(() => Win32.IsIconic(hMain) && !Win32.IsWindowVisible(hFind), 5000, 100), $"a click on the lit icon did not put the window and its box away: {Why()}, box still visible: {Win32.IsWindowVisible(hFind)}");
            Assert.IsTrue(Host.Until(() => Main() is { Active: false, Open: true }, 5000, 150), $"the app that was put away kept the mark: {Why()}");
            Click(Main()!, app: app);
            Assert.IsTrue(Host.Until(() => !Win32.IsIconic(hMain) && Win32.IsWindowVisible(hFind) && Main() is { Active: true }, 6000, 150), $"the next click did not bring the window and its box back: {Why()}");
            Assert.IsFalse(app.Proc.HasExited, "the app exited during the test");
        } finally { Host.Kill(proc); }
    }
}
