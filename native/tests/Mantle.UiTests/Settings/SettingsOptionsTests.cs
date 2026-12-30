using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>The Mantle page as a person has it: the real features' own settings, changed with the real mouse and keyboard and
/// saved in the test profile the way Electron saves them. No made-up pages here.</summary>
[TestClass]
public class SettingsOptionsTests
{
    const string Shot = "settings.row.mantle.option.screenshot.", ShotMode = "settings.opt.mantle.option.screenshot.mode.";
    const string Rec = "settings.row.mantle.option.screenrec.", RecFps = "settings.opt.mantle.option.screenrec.fps.";
    const string SaveDir = Shot + "saveDir", RecFeature = "settings.row.mantle.feature.screenrec";

    static SettingsRig Open(string profile, string theme)
    {
        var k = new SettingsRig(profile, theme, madeUp: false, shots: true);
        try
        {
            k.Open();
            Assert.IsNull(k.Try("settings.side.kinds"), "the made-up pages are in a window that did not ask for them");
            k.Press("settings.side.mantle");
            k.Heading("Mantle");
            k.El("settings.row.mantle.feature.screenshot", 8000);
            return k;
        }
        catch { k.Dispose(); throw; }
    }

    static string Shows(SettingsRig k, string id) => k.El(id).Properties.FullDescription.ValueOrDefault ?? "";
    static string SavedDir(SettingsRig k) => k.Saved("screenshot", "saveDir") is "" or "null" ? "none" : k.Saved("screenshot", "saveDir");

    [TestMethod]
    public void Every_option_of_screenshots_recording_and_clips_is_changed_with_the_mouse_and_saved_as_Electron_saves_it()
    {
        using var k = Open("settings-options", "dark");

        // screenshots: the mode, the switch, the folder
        k.See(ShotMode + "rect");
        Assert.IsTrue(k.On(ShotMode + "rect"), "Start in does not begin at Rectangle");
        Assert.IsNull(k.Try(Shot + "mode.reset"), "there is a Reset with nothing to reset");
        k.Press(ShotMode + "window");
        k.Is(() => k.Saved("screenshot", "mode"), "\"window\"", "Start in");
        k.Turns(ShotMode + "window", true, "the chosen mode");
        k.Turns(ShotMode + "rect", false, "the mode it was");
        k.Press(ShotMode + "window");
        Thread.Sleep(400);
        Assert.IsTrue(k.On(ShotMode + "window"), "pressing the chosen mode took its mark away");
        Assert.IsFalse(k.On(Shot + "autoSave"), "saving every screenshot is on by itself");
        k.Press(Shot + "autoSave");
        k.Is(() => k.Saved("screenshot", "autoSave"), "true", "Also save every screenshot");

        k.Is(() => Shows(k, SaveDir), k.Folder, "Save screenshots to");
        k.Press(SaveDir);
        Assert.IsTrue(Host.Until(() => k.Name("settings.why.mantle.option.screenshot.saveDir").Contains("a test run never opens a folder dialog", StringComparison.Ordinal), 4000),
            $"the folder row says \"{k.Name("settings.why.mantle.option.screenshot.saveDir")}\"");
        Host.Screenshot("settings-options-screenshot-dark");
        k.Press(SaveDir + ".reset");
        k.Is(() => SavedDir(k), "none", "Reset");
        k.Is(() => Shows(k, SaveDir), "Windows' Screenshots folder", "after Reset");
        Assert.IsTrue(Host.Until(() => k.Try(SaveDir + ".reset") is null or { IsOffscreen: true }, 3000), "Reset is still there with nothing to reset");
        Assert.IsFalse(k.Log.Contains(Path.GetFileName(k.Folder), StringComparison.OrdinalIgnoreCase), "the log names the folder");

        // recording: the frame rate is a NUMBER in the file
        k.Press(Rec + "fps");
        k.Press(RecFps + "60");
        k.Is(() => k.Saved("screenrec", "fps"), "60", "Frame rate");
        k.Press(Rec + "audio");
        k.Is(() => k.Saved("screenrec", "audio"), "false", "the PC's sound");
        k.Press(Rec + "mic");
        k.Is(() => k.Saved("screenrec", "mic"), "true", "the microphone");
        k.Is(() => Shows(k, Rec + "saveDir"), "Videos\\Captures", "Save recordings to");
        Host.Screenshot("settings-options-screenrec-dark");

        // clips
        k.Press("settings.row.mantle.option.clips.winG");
        k.Is(() => k.Saved("clips", "winG"), "false", "Win+G");
        Host.Screenshot("settings-options-clips-dark");

        // a feature that is off keeps its options in sight, greyed; its switch gives them back
        k.Press(RecFeature);
        k.Is(() => k.Switch("screenrec"), "false", "Screen recording off");
        Assert.IsTrue(Host.Until(() => !k.El(Rec + "mic").IsEnabled && !k.El(Rec + "fps").IsEnabled, 4000), "the options of a feature that is off can be pressed");
        Host.Screenshot("settings-options-off-dark");
        k.Press(RecFeature);
        k.Is(() => k.Switch("screenrec"), "true", "Screen recording on again");
        Assert.IsTrue(Host.Until(() => k.El(Rec + "mic").IsEnabled && k.El(Rec + "fps").IsEnabled, 4000), "the options did not come back with the feature");
        Assert.AreEqual("60", k.Saved("screenrec", "fps"), "off and on again lost the frame rate");
    }

    [TestMethod]
    public void The_keyboard_reaches_the_options_and_Search_and_Run_have_their_switches()
    {
        using var k = Open("settings-options-keys", "light");

        // Win+R and Win+S are in the list, each with its own switch
        foreach (var name in new[] { "run", "search" })
        {
            k.Press("settings.row.mantle.feature." + name);
            k.Is(() => k.Switch(name), "false", name + " off");
            k.Press("settings.row.mantle.feature." + name);
            k.Is(() => k.Switch(name), "true", name + " on again");
        }
        Host.Screenshot("settings-options-keys-light");

        // a press on Rectangle puts the focus in Start in, Right goes to the next choice, Space takes it
        k.Front();
        k.Press(ShotMode + "rect");
        k.Key(VirtualKeyShort.RIGHT);
        k.Focused(ShotMode + "window", "Right in Start in");
        k.Key(VirtualKeyShort.SPACE);
        k.Is(() => k.Saved("screenshot", "mode"), "\"window\"", "Right then Space in Start in");
        // Enter does what Space does, on a choice and on a switch, once per press
        k.Key(VirtualKeyShort.RIGHT);
        k.Focused(ShotMode + "full", "Right in Start in, again");
        k.Key(VirtualKeyShort.ENTER);
        k.Is(() => k.Saved("screenshot", "mode"), "\"full\"", "Right then Enter in Start in");
        k.Turns(ShotMode + "full", true, "Enter on Full screen");
        k.Turns(ShotMode + "window", false, "the mode it was");
        // it is no longer the default, so its Reset is next; Down once more is the next setting, and Space switches it
        k.El(Shot + "mode.reset");
        k.Key(VirtualKeyShort.DOWN);
        k.Focused(Shot + "mode.reset", "Down from Start in");
        k.Key(VirtualKeyShort.DOWN);
        k.Focused(Shot + "autoSave", "Down from its Reset");
        k.Key(VirtualKeyShort.SPACE);
        k.Is(() => k.Saved("screenshot", "autoSave"), "true", "Down then Space");
        // held: four key-downs before the key comes up are one press (counted as four, the switch would be on again)
        for (int i = 0; i < 4; i++) { Keyboard.Press(VirtualKeyShort.ENTER); Thread.Sleep(60); }
        Keyboard.Release(VirtualKeyShort.ENTER);
        Thread.Sleep(400);
        Assert.IsFalse(k.On(Shot + "autoSave"), "a held Enter did not switch it off exactly once:\n" + k.Tail());
        Assert.AreNotEqual("true", k.Saved("screenshot", "autoSave"), "a held Enter: the file still says on");
        // Down again: Choose, then Reset; Space: the folder goes back
        k.Key(VirtualKeyShort.DOWN);
        k.Focused(SaveDir, "Down to the folder");
        k.Key(VirtualKeyShort.DOWN);
        k.Focused(SaveDir + ".reset", "Down to its Reset");
        Host.Screenshot("settings-options-focus-light");
        k.Key(VirtualKeyShort.SPACE);
        k.Is(() => SavedDir(k), "none", "Space on Reset");
        k.Is(() => Shows(k, SaveDir), "Windows' Screenshots folder", "after Reset");

        // a feature's own switch: a press puts the focus on it, Enter puts it back
        k.Press("settings.row.mantle.feature.run");
        k.Is(() => k.Switch("run"), "false", "Run off, for Enter");
        k.Key(VirtualKeyShort.ENTER);
        k.Is(() => k.Switch("run"), "true", "Enter on Run's switch");
    }
}
