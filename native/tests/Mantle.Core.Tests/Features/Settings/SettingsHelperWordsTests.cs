using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Tests.Features.Wallpapers;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The helper's own sentences on the pages of System, Network and Devices. The page tests give them in a made-up answer; here
/// the helper's source has to have them still, and they have to come out for a person whole (every reason goes through
/// <see cref="PlainWords"/>). <c>~</c> stands for what the helper fills in.
public class SettingsHelperWordsTests
{
    static readonly string Root = WallKit.RepoRoot();

    /// The words of one file, with a sentence over several lines put together again.
    static string Source(string file) =>
        Regex.Replace(string.Join("\n", File.ReadLines(Path.Combine(Root, "sidecar", file)).Where(l => !l.TrimStart().StartsWith("//"))), @"""\s*\+\s*""", "").Replace("\\\"", "\"");

    static void Has(string file, string words)
    {
        string source = Source(file);
        Assert.All(words.Split('~').Where(p => p.Trim().Length > 0), p => Assert.True(source.Contains(p), file + " no longer says: " + p));
    }

    [Theory]
    // System
    [InlineData("SysNotify.cs", "the change was sent but could not be read back: ~")]
    [InlineData("SysNotify.cs", "Windows still reports Do not disturb ~")]
    [InlineData("SysNotify.cs", "Windows keeps the automatic Do not disturb rules in a settings blob Mantle does not parse yet")]
    [InlineData("SysNotify.cs", "Windows says focus sessions are not supported on this PC")]
    [InlineData("SysNotify.cs", "Windows' focus sessions did not answer: ~")]
    [InlineData("SysNotify.cs", "Windows did not start a focus session (another may be running)")]
    [InlineData("SysNotify.cs", "Windows keeps this only in its notification service's own database, which no other program can safely write and which has no API")]
    [InlineData("SysNotify.cs", "that app is not in Windows' notification list any more; refresh the page")]
    [InlineData("SysMulti.cs", "Windows did not clear its clipboard history (it answered false)")]
    [InlineData("SysMulti.cs", "Projecting to this PC needs Windows' optional Wireless Display feature; Mantle cannot install optional features yet")]
    [InlineData("SysMulti.cs", "Windows 11 Home cannot host Remote Desktop: Microsoft only licenses the Remote Desktop host in Pro, Enterprise and Education. This PC can still connect OUT to other PCs.")]
    [InlineData("SysMulti.cs", "Windows did not say which edition this is")]
    [InlineData("Elevate.cs", "a PC name cannot be empty")]
    [InlineData("Elevate.cs", "a PC name can be at most 15 characters (this one has ~)")]
    [InlineData("Elevate.cs", "a PC name cannot contain spaces")]
    [InlineData("Elevate.cs", "a PC name can only use letters (A-Z), numbers and hyphens, not \"~\"")]
    [InlineData("Elevate.cs", "a PC name cannot be only numbers")]
    [InlineData("Elevate.cs", "a PC name cannot start or end with a hyphen")]
    [InlineData("Elevate.cs", "Windows did not rename this PC (~, error ~)")]
    [InlineData("SysAbout.cs", "64-bit operating system, ~x64-based processor")]
    [InlineData("SysAbout.cs", "32-bit operating system, ~ARM-based processor")]
    [InlineData("SysAbout.cs", "Windows Feature Experience Pack ~")]
    [InlineData("SysAbout.cs", "No Windows product key is installed")]
    [InlineData("SysAbout.cs", "a product key is needed")]
    [InlineData("SysAbout.cs", "a product key is 25 letters and numbers in five groups of five, like XXXXX-XXXXX-XXXXX-XXXXX-XXXXX")]
    [InlineData("SysAbout.cs", "Windows did not accept that product key (~)")]
    [InlineData("SysAbout.cs", "Linking a digital licence to a Microsoft account happens in Microsoft's activation service; Windows gives other programs no way to do it")]
    [InlineData("SysAbout.cs", "Network adapters were reset. Restart the PC to finish.")]
    [InlineData("SysAbout.cs", "Windows' network configuration tool is missing, so nothing was reset")]
    [InlineData("SysAbout.cs", "Windows' network reset did not finish in 60 s; it may still be running")]
    [InlineData("SysAbout.cs", "Windows' network reset failed (exit ~)")]
    [InlineData("SysPower.cs", "that is not one of the choices Windows offers for this setting")]
    [InlineData("SysPower.cs", "the lowest value Windows allows is ~")]
    [InlineData("SysPower.cs", "the highest value Windows allows is ~")]
    [InlineData("SysPower.cs", "a percentage goes up to 100")]
    [InlineData("SysPower.cs", "; nothing was changed")]
    [InlineData("SysPower.cs", "saved, but Windows did not re-apply the plan (error ~); it takes effect at the next plan change")]
    [InlineData("SysPower.cs", "Windows did not turn hibernation ~")]
    [InlineData("SysPower.cs", "Windows accepted the change but still reports hibernation ~")]
    [InlineData("SysAbout.cs", "Restarting into the boot options menu now.")]
    [InlineData("SysAbout.cs", "Windows RE is not turned on, so there is no boot options menu to restart into")]
    [InlineData("SysAbout.cs", "Windows did not restart: ~")]
    [InlineData("SysAbout.cs", "Windows did not restart (error ~)")]
    // Network & internet
    [InlineData("Wlan.cs", "the Wi-Fi radio is off, so there is nothing to scan with")]
    [InlineData("Wlan.cs", "Windows refused to scan (~)")]
    [InlineData("Wlan.cs", "Windows did not report the scan finished within ~ s, so this is the list as it stood")]
    [InlineData("Wlan.cs", "Windows' scan notifications were unavailable (~), so Mantle waited 4 s and read the list")]
    [InlineData("Wlan.cs", "it uses enterprise (802.1X) sign-in - a user name and password or a certificate - which Windows' own Wi-Fi list asks for")]
    [InlineData("Wlan.cs", "Windows says it cannot connect to this network: ~")]
    [InlineData("NetWifi.cs", "Wi-Fi is not connected to a network")]
    [InlineData("NetWifi.cs", "Windows gave a profile Mantle could not read")]
    [InlineData("NetWifi.cs", "Windows did not hand over this saved network")]
    [InlineData("NetWifi.cs", "your organization's policy set up this network, so only it can change it")]
    [InlineData("NetWifi.cs", "Windows does not let this account change this saved network (it belongs to another user or an administrator)")]
    [InlineData("NetWifi.cs", "change metered on its own (Windows keeps it apart from the profile)")]
    [InlineData("NetWifi.cs", "forget this saved network~: its password is deleted and it no longer connects by itself")]
    [InlineData("NetWifi.cs", "change nothing: the saved network already has these settings")]
    [InlineData("NetWifi.cs", "Windows has no saved network with that profile name")]
    [InlineData("NetWifi.cs", "Windows refused the changed profile (error ~, ~)")]
    [InlineData("NetMisc.cs", "Mantle cannot switch airplane mode on this PC")]
    [InlineData("Wlan.cs", "\"~\" needs its password")]
    [InlineData("Wlan.cs", "Windows refused the network profile (~)")]
    [InlineData("NetAdapters.cs", "\"~\" is not an IP address (like 1.1.1.1 or 2606:4700:4700::1111)")]
    [InlineData("NetAdapters.cs", "at most 4 IPv4 DNS servers")]
    [InlineData("NetAdapters.cs", "at most 4 IPv6 DNS servers")]
    [InlineData("NetAdapters.cs", "at most 8 DNS servers")]
    [InlineData("NetAdapters.cs", "which adapter? (adapter: its {GUID})")]
    [InlineData("NetAdapters.cs", "Windows has no network adapter with that GUID")]
    [InlineData("NetAdapters.cs", "that adapter is not plugged in")]
    [InlineData("NetAdapters.cs", "change nothing: ~ is already ~")]
    [InlineData("NetMisc.cs", "the VPN refused the saved user name or password (error 691)")]
    [InlineData("NetMisc.cs", "this VPN needs a sign-in typed in each time, which Mantle cannot do yet (error 703)")]
    [InlineData("NetMisc.cs", "Windows could not ~ (RAS error ~)")]
    [InlineData("NetMisc.cs", "Windows did not finish within 60 s")]
    [InlineData("NetMisc.cs", "Windows has no VPN connection with that name")]
    [InlineData("NetMisc.cs", "Mantle cannot dial a connection whose name has a quote or backslash in it")]
    [InlineData("NetMisc.cs", "Windows' dialer (rasdial) is missing")]
    // Bluetooth & devices
    [InlineData("DevPair.cs", "Bluetooth is off, so no device can be found: turn it on first")]
    [InlineData("DevPair.cs", "this machine has no Bluetooth radio")]
    [InlineData("DevPair.cs", "the Bluetooth radio could not be read (~); scanning anyway")]
    [InlineData("DevPair.cs", "leaseMs must be a whole number from ~ to ~")]
    [InlineData("DevPair.cs", "the scan lapsed: nothing renewed it for ~ s")]
    [InlineData("DevPair.cs", "Windows aborted the scan (the radio may have switched off)")]
    [InlineData("DevPair.cs", "no value stored: Windows' default, on")]
    [InlineData("DevPrinters.cs", "an IPv6 address is not supported here: use the printer's IPv4 address or host name")]
    [InlineData("DevPrinters.cs", "pick a driver: one of drivers (Windows' own wizard asks the same)")]
    [InlineData("DevInput.cs", "this touchpad is not a precision touchpad, so Windows offers none of its settings (its maker's own app sets it)")]
    [InlineData("DevInput.cs", "this PC has no touchpad")]
    [InlineData("DevMisc.cs", "AutoPlay's switch could not be read (~)")]
    [InlineData("DevMisc.cs", "on must be true or false")]
    [InlineData("DevPair.cs", "the device is not ready to pair: put it in pairing mode and try again")]
    [InlineData("DevPair.cs", "the check failed (a wrong PIN, or the codes did not match)")]
    [InlineData("DevPair.cs", "the device is paired with something else")]
    [InlineData("DevPair.cs", "the pairing was cancelled")]
    [InlineData("DevPair.cs", "Windows is already pairing this device")]
    public void The_helper_still_says_it_and_a_person_sees_all_of_it(string file, string words)
    {
        Has(file, words);
        string said = words.Replace("~", "5");
        Assert.Equal(said, PlainWords.Of(said));
        Assert.Equal(said, PlainWords.Of("some.verb: " + said));   // a command's name in front of it is not for a person
    }

    /// The states of Windows' activation, in the order of its own numbers.
    [Fact]
    public void Activation_has_a_word_for_each_state_Windows_has()
    {
        Has("SysAbout.cs", "\"Not activated\", \"Activated\", \"Grace period (out of box)\", \"Grace period (hardware changed)\"");
        Has("SysAbout.cs", "\"Grace period (not genuine)\", \"Not activated (notification mode)\", \"Grace period (extended)\"");
        Has("SysAbout.cs", "\"Unknown (\"");
    }

    /// The few with a code or an inner word: what is left of them for a person.
    [Theory]
    [InlineData("SysNotify.cs", "Windows refused the change (0x~)", "80004005", "Windows refused the change")]
    [InlineData("DevInput.cs", "Windows did not answer the touchpad query (~); it exists from Windows 11 24H2", "Win32 error 87", "Windows did not answer the touchpad query; it exists from Windows 11 24H2")]
    [InlineData("SysNotify.cs", "this sidecar was built without WinRT (see build.ps1), so focus sessions cannot be reached", "", "This sidecar was built without WinRT (see build.ps1), so focus sessions cannot be reached")]
    [InlineData("SysMulti.cs", "this sidecar was built without WinRT (see build.ps1), so Windows' clipboard history cannot be reached", "", "This sidecar was built without WinRT (see build.ps1), so Windows' clipboard history cannot be reached")]
    public void A_code_goes_and_the_sentence_stays(string file, string words, string filled, string seen)
    {
        Has(file, words);
        Assert.Equal(seen, PlainWords.Of(words.Replace("~", filled)));
    }
}
