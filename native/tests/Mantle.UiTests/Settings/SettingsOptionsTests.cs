using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>
/// Mantle Settings' own options under Screenshots, Screen recording and Clips (Surfaces/Settings/SettingsSurface.Options.cs),
/// changed as a person changes them: Win+I (a second start's --test-chord), the real wheel, the real mouse, the real
/// keyboard. What was pressed is read back from the TEST profile's features\*.json, never %APPDATA%\mantle. A test run never
/// opens Windows' folder dialog: Change… says so in the row, which is also how a refusal is proven to be seen.
/// </summary>
[TestClass]
public class SettingsOptionsTests
{
    const string Title = "Mantle Settings";

    sealed class Rig : IDisposable
    {
        public readonly BarApp App;
        public readonly string Ud, Folder;
        public AutomationElement W = null!;
        public IntPtr Hwnd;

        public Rig(string profile, string theme)
        {
            Ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
            Folder = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-shots");
            Directory.CreateDirectory(Folder);
            var f = Path.Combine(Ud, "features");
            if (Directory.Exists(f)) Directory.Delete(f, true);
            Directory.CreateDirectory(f);
            File.WriteAllText(Path.Combine(f, "screenshot.json"), "{\"saveDir\":" + JsonSerializer.Serialize(Folder) + "}");
            File.WriteAllText(Path.Combine(Ud, "features.json"), "{}");
            Mouse.Position = new Point(5, 700);
            App = BarApp.Launch(profile, theme);
        }

        public string Log
        {
            get
            {
                try
                {
                    using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    return new StreamReader(fs, Encoding.UTF8).ReadToEnd();
                }
                catch (IOException) { return ""; }
            }
        }

        public string Tail() { var l = Log; return l.Length > 1800 ? l[^1800..] : l; }

        /// Win+I, then the window with its rows.
        public void Open()
        {
            var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
            foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={Ud}", "--test-chord=Win+I" }) psi.ArgumentList.Add(a);
            psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
            using (var p = Process.Start(psi)!) Assert.IsTrue(p.WaitForExit(20000), "the second start did not exit in 20 s");
            Assert.IsTrue(Host.Until(() => (Hwnd = Win32.WindowsOf(App.Proc.Id, Title).FirstOrDefault()) != IntPtr.Zero, 15000), "Win+I opened no Mantle Settings:\n" + Tail());
            W = Host.Uia.FromHandle(Hwnd);
            El("settings.row.clips.winG", 8000);
            Thread.Sleep(700);                                             // the open motion ends
        }

        public AutomationElement? Try(string id) => W.FindFirstDescendant(cf => cf.ByAutomationId(id));

        public AutomationElement El(string id, int ms = 4000)
        {
            var e = Host.Until(() => Try(id), ms);
            if (e == null) Assert.Fail($"no {id} in Mantle Settings; its rows: {string.Join(", ", Ids())}\n{Tail()}");
            return e!;
        }

        IEnumerable<string> Ids() => W.FindAllDescendants().Select(e => e.Properties.AutomationId.ValueOrDefault ?? "").Where(s => s.StartsWith("settings.", StringComparison.Ordinal));

        /// The real wheel until the row is wholly between the field and the island's bottom.
        public AutomationElement See(string id)
        {
            var e = El(id);
            var isl = El("settings.island").BoundingRectangle;
            int top = El("settings.find").BoundingRectangle.Bottom + 6, bottom = isl.Bottom - 10;
            ShotApp.MoveTo(new Point(isl.Left + isl.Width / 2, (top + bottom) / 2));
            for (int i = 0; i < 80; i++)
            {
                var r = e.BoundingRectangle;
                bool under = r.Bottom > bottom || r.IsEmpty, over = r.Top < top;
                if (!under && !over) { Thread.Sleep(150); if (e.BoundingRectangle == r) return e; continue; }
                Mouse.Scroll(under ? -1 : 1);
                Thread.Sleep(140);
            }
            Assert.Fail($"the wheel never brought {id} into view: it is at {e.BoundingRectangle}, the list between {top} and {bottom}");
            return e;
        }

        public void Press(string row, string? control = null)
        {
            See(row);
            var r = El(control ?? row).BoundingRectangle;
            var p = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            ShotApp.MoveTo(p);
            Mouse.Click(p);
            ShotApp.MoveTo(new Point(p.X, p.Y + 1), 1);
        }

        /// A value of features\<name>.json as it is written in the file, "" = the key (or the file) is not there.
        public string Saved(string name, string key) => In(Path.Combine(Ud, "features", name + ".json"), key);
        public string Switch(string name) => In(Path.Combine(Ud, "features.json"), name);

        static string In(string file, string key)
        {
            try
            {
                using var d = JsonDocument.Parse(File.ReadAllText(file));
                return d.RootElement.TryGetProperty(key, out var v) ? v.GetRawText() : "";
            }
            catch (IOException) { return ""; }
            catch (JsonException) { return "(half written)"; }
        }

        public void Is(Func<string> read, string want, string what) =>
            Assert.IsTrue(Host.Until(() => read() == want, 5000), $"{what}: the file says \"{read()}\", not {want}\n{Tail()}");

        public string Status(string row) => El(row).Properties.ItemStatus.ValueOrDefault ?? "";
        public bool On(string id) => El(id).Patterns.Toggle.Pattern.ToggleState.Value == FlaUI.Core.Definitions.ToggleState.On;
        public void Says(string row, string want) => Assert.IsTrue(Host.Until(() => Status(row) == want, 4000), $"{row} says \"{Status(row)}\", not \"{want}\"\n{Tail()}");

        public void Dispose() => App.Dispose();
    }

    [TestMethod]
    public void Every_option_of_screenshots_recording_and_clips_is_changed_with_the_mouse_and_saved_as_Electron_saves_it()
    {
        using var k = new Rig("settings-options", "dark");
        k.Open();

        // screenshots: the mode, the switch, the folder
        k.See("settings.row.screenshot");
        Assert.IsTrue(k.On("settings.opt.screenshot.mode.rect"), "Start in does not begin at Rectangle");
        k.Press("settings.row.screenshot.mode", "settings.opt.screenshot.mode.window");
        k.Is(() => k.Saved("screenshot", "mode"), "\"window\"", "Start in");
        Assert.IsTrue(Host.Until(() => k.On("settings.opt.screenshot.mode.window") && !k.On("settings.opt.screenshot.mode.rect"), 3000), "the chosen mode is not the marked one");
        k.Press("settings.row.screenshot.mode", "settings.opt.screenshot.mode.window");
        Thread.Sleep(400);
        Assert.IsTrue(k.On("settings.opt.screenshot.mode.window"), "pressing the chosen mode took its mark away");
        Assert.IsFalse(k.On("settings.row.screenshot.autoSave"), "saving every screenshot is on by itself");
        k.Press("settings.row.screenshot.autoSave");
        k.Is(() => k.Saved("screenshot", "autoSave"), "true", "Also save every screenshot");

        k.Says("settings.row.screenshot.saveDir", k.Folder);
        k.Press("settings.row.screenshot.saveDir", "settings.opt.screenshot.saveDir.change");
        k.Says("settings.row.screenshot.saveDir", "Couldn't change it: a test run never opens a folder dialog");
        Host.Screenshot("settings-options-screenshot-dark");
        k.Press("settings.row.screenshot.saveDir", "settings.opt.screenshot.saveDir.reset");
        k.Is(() => k.Saved("screenshot", "saveDir") is "" or "null" ? "none" : k.Saved("screenshot", "saveDir"), "none", "Reset");
        k.Says("settings.row.screenshot.saveDir", "Windows' Screenshots folder");
        Assert.IsTrue(Host.Until(() => k.Try("settings.opt.screenshot.saveDir.reset") is null or { IsOffscreen: true }, 3000), "Reset is still there with nothing to reset");
        Assert.IsFalse(k.Log.Contains(k.Folder, StringComparison.OrdinalIgnoreCase), "the log names the folder");

        // recording: the frame rate is a NUMBER in the file
        k.Press("settings.row.screenrec.fps", "settings.opt.screenrec.fps.60");
        k.Is(() => k.Saved("screenrec", "fps"), "60", "Frame rate");
        k.Press("settings.row.screenrec.audio");
        k.Is(() => k.Saved("screenrec", "audio"), "false", "the PC's sound");
        k.Press("settings.row.screenrec.mic");
        k.Is(() => k.Saved("screenrec", "mic"), "true", "the microphone");
        k.Says("settings.row.screenrec.saveDir", "Videos\\Captures");
        Host.Screenshot("settings-options-screenrec-dark");

        // clips
        k.Press("settings.row.clips.winG");
        k.Is(() => k.Saved("clips", "winG"), "false", "Win+G");
        Host.Screenshot("settings-options-clips-dark");

        // a feature that is off keeps its options in sight, greyed; its switch gives them back
        k.Press("settings.row.screenrec");
        k.Is(() => k.Switch("screenrec"), "false", "Screen recording off");
        Assert.IsTrue(Host.Until(() => !k.El("settings.row.screenrec.mic").IsEnabled && !k.El("settings.opt.screenrec.fps.30").IsEnabled, 4000), "the options of a feature that is off can be pressed");
        Host.Screenshot("settings-options-off-dark");
        k.Press("settings.row.screenrec");
        k.Is(() => k.Switch("screenrec"), "true", "Screen recording on again");
        Assert.IsTrue(Host.Until(() => k.El("settings.row.screenrec.mic").IsEnabled, 4000), "the options did not come back with the feature");
        Assert.AreEqual("60", k.Saved("screenrec", "fps"), "off and on again lost the frame rate");
    }

    [TestMethod]
    public void The_keyboard_reaches_the_options_and_Search_and_Run_have_their_switches()
    {
        using var k = new Rig("settings-options-keys", "light");
        k.Open();

        // Win+S and Win+R are in the list, each with its own switch
        k.Press("settings.row.run");
        k.Is(() => k.Switch("run"), "false", "Run off");
        k.Press("settings.row.run");
        k.Is(() => k.Switch("run"), "true", "Run on again");
        k.Press("settings.row.search");
        k.Is(() => k.Switch("search"), "false", "Search off");
        k.Press("settings.row.search");
        k.Is(() => k.Switch("search"), "true", "Search on again");
        Host.Screenshot("settings-options-keys-light");

        // the keyboard: a press on Rectangle puts the focus in Start in, Right goes to the next choice, Space takes it
        k.Press("settings.row.screenshot.mode", "settings.opt.screenshot.mode.rect");
        if (!ZOrder.Foreground(k.Hwnd)) Assert.Inconclusive("Windows would not give the test's settings window the keyboard");
        Keyboard.Type(VirtualKeyShort.RIGHT); Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.SPACE);
        k.Is(() => k.Saved("screenshot", "mode"), "\"window\"", "Right then Space in Start in");
        // Enter does what Space does, on a choice and on a switch, once per press
        Keyboard.Type(VirtualKeyShort.RIGHT); Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.ENTER);
        k.Is(() => k.Saved("screenshot", "mode"), "\"full\"", "Right then Enter in Start in");
        Assert.IsTrue(Host.Until(() => k.On("settings.opt.screenshot.mode.full") && !k.On("settings.opt.screenshot.mode.window"), 3000), "Enter took Full screen, but it is not the marked one");
        // Down to the next setting, Space switches it
        Keyboard.Type(VirtualKeyShort.DOWN); Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.SPACE);
        k.Is(() => k.Saved("screenshot", "autoSave"), "true", "Down then Space");
        // held: four key-downs before the key comes up are one press (counted as four, the switch would be on again)
        for (int i = 0; i < 4; i++) { Keyboard.Press(VirtualKeyShort.ENTER); Thread.Sleep(60); }
        Keyboard.Release(VirtualKeyShort.ENTER);
        Thread.Sleep(400);
        Assert.IsFalse(k.On("settings.row.screenshot.autoSave"), "a held Enter did not switch it off exactly once:\n" + k.Tail());
        Assert.AreNotEqual("true", k.Saved("screenshot", "autoSave"), "a held Enter: the file still says on");
        // Down again: Change…, Left: Reset, Space: the folder goes back
        Keyboard.Type(VirtualKeyShort.DOWN); Thread.Sleep(150);
        Keyboard.Type(VirtualKeyShort.LEFT); Thread.Sleep(150);
        Host.Screenshot("settings-options-focus-light");
        Keyboard.Type(VirtualKeyShort.SPACE);
        k.Says("settings.row.screenshot.saveDir", "Windows' Screenshots folder");

        // a feature's own switch: a press puts the focus on it, Enter puts it back
        k.Press("settings.row.run");
        k.Is(() => k.Switch("run"), "false", "Run off, for Enter");
        Keyboard.Type(VirtualKeyShort.ENTER);
        k.Is(() => k.Switch("run"), "true", "Enter on Run's switch");
        foreach (var l in k.Log.Split('\n').Where(l => l.Contains("Enter on settings.", StringComparison.Ordinal))) Console.WriteLine(l.Trim());
    }
}
