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
}
