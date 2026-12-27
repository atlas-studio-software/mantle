using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

[Section]
public static class NetworkSection
{
    public static SectionDef Section => new("internet", "Network & internet")
    {
        Icon = "network", Order = 30, Help = "Wi-Fi, Ethernet, VPN, proxy, airplane mode",
        Keywords = "network internet wifi wireless ethernet lan vpn proxy hotspot airplane dns adapter",
    };
}
