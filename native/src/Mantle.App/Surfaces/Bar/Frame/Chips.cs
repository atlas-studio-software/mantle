// Chips.cs - the bar's problem list on the native bar. The list itself, its words and its tooltip are Core's
// (Mantle.Core/Features/BarShell/BarProblems.cs, ui/bar/bar.js chipData / fail / renderChips); only what asks WinRT is here.
using Mantle.Core.Platform;
using System;
using Mantle.Core.Features.BarShell;

namespace Mantle.App.Surfaces.Bar.Frame;

internal sealed class Chips : ChipList
{
    /// notifications.js update(): the notification list could not be read -> 'notifications off' (warn). The
    /// sidecar's Notifications.cs words; the notification centre itself is a later round.
    internal static Chip? NotificationAccess()
    {
        try
        {
            var a = global::Windows.UI.Notifications.Management.UserNotificationListener.Current.GetAccessStatus();
            if (a == global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed) return null;
            return new Chip("notifs", "notifications off", a == global::Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Denied
                ? "Windows is not letting apps read your notifications (Settings > Privacy & security > Notifications > Let apps access your notifications is off)"
                : "Windows has not been asked whether Mantle may read your notifications, and Mantle never asks (it would pop a prompt): turn on Settings > Privacy & security > Notifications > Let apps access your notifications", "warn");
        }
        catch (Exception e)
        {
            return new Chip("notifs", "notifications off", "Windows would not say whether Mantle may read notifications (" + PlatformWords.Why(e) + ")", "warn");
        }
    }
}
