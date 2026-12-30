using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Settings;

/// <summary>Every page of a section as a person has it, over a made-up PC (Machines/*.json): each row drawn with its words,
/// its value and whether it can be used, and a press of each kind reaching Windows with exactly what was pressed, a refusal
/// said with its reason. What is compared is in <see cref="PageWalk"/>; nothing of this PC is read or changed.</summary>
[TestClass]
public class SettingsWalkTests
{
    [TestMethod]
    public void The_display_sound_and_notification_pages_show_and_change_what_their_pc_has() =>
        PageWalk.Through("system", "dark", "-1", "display", "sound", "notifications");

    [TestMethod]
    public void The_power_storage_and_multitasking_pages_show_and_change_what_their_pc_has() =>
        PageWalk.Through("system", "light", "-2", "power", "storage", "multitasking", "clipboard", "nearby");

    [TestMethod]
    public void The_other_system_pages_show_and_change_what_their_pc_has() =>
        PageWalk.Through("system", "dark", "-3", "projecting", "remote", "aboutpc", "activation", "troubleshoot", "recovery");

    [TestMethod]
    public void The_network_pages_show_and_change_what_their_pc_has() => PageWalk.Through("internet", "light");

    [TestMethod]
    public void The_device_pages_show_and_change_what_their_pc_has() => PageWalk.Through("devices", "dark");

    [TestMethod]
    public void The_time_and_language_pages_show_and_change_what_their_pc_has() => PageWalk.Through("time", "light");

    [TestMethod]
    public void The_privacy_pages_show_and_change_what_their_pc_has() =>
        PageWalk.Through("privacy", "dark", "", "security", "find-my-device", "encryption", "general", "diagnostics", "search-permissions", "developers", "camera");

    [TestMethod]
    public void The_accessibility_pages_for_seeing_show_and_change_what_their_pc_has() =>
        PageWalk.Through("accessibility", "light", "-1", "text-size", "visual-effects", "mouse-pointer", "text-cursor", "magnifier", "color-filters", "contrast-themes");

    [TestMethod]
    public void The_text_size_preview_is_drawn_a_quarter_bigger_at_125_percent() =>
        Assert.AreEqual(1.25, PageWalk.Grows("accessibility", "text-size", "accessibility.text-size.size", "settings.value.accessibility.text-size.preview"), 0.1, "how much higher the words are");

    [TestMethod]
    public void The_accessibility_pages_for_hearing_and_input_show_and_change_what_their_pc_has() =>
        PageWalk.Through("accessibility", "dark", "-2", "narrator", "audio", "captions", "speech", "keyboard", "mouse", "eye-control");

    [TestMethod]
    public void The_windows_update_pages_show_and_change_what_their_pc_has() => PageWalk.Through("update", "light");
}
