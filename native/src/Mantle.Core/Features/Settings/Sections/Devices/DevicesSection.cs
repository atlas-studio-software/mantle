using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// Windows' "Bluetooth & devices" (Electron: ui/settings/sections/devices.js).
[Section]
public static class DevicesSection
{
    public static SectionDef Section => new("devices", "Bluetooth & devices")
    {
        Icon = "bluetooth", Order = 20, Help = "Bluetooth, printers, mouse, keyboard, cameras",
        Keywords = "bt devices paired headphones mouse keyboard printer camera usb autoplay touchpad pen",
    };
}
