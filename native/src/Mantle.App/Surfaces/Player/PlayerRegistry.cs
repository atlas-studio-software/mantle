using System;
using Microsoft.Win32;
using Mantle.Core.Features.Player;
using Mantle.Core.Features.RamReclaim;

namespace Mantle.App.Surfaces.Player;

/// <summary>The user's own registry (HKCU) for "Use Mantle Player for video and music". Made in a live run only (App.xaml.cs);
/// no test makes one. It changes only what <see cref="PlayerDefaults.MayWrite"/> and <see cref="PlayerDefaults.MayRemoveKey"/>
/// allow, asked here again whatever the caller worked out. A read that Windows refuses throws.</summary>
sealed class PlayerRegistry : IPlayerRegistry
{
    public bool HasKey(string key) { using var k = Registry.CurrentUser.OpenSubKey(key, false); return k is not null; }

    public bool HasValue(string key, string? name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key, false);
        return k is not null && Array.Exists(k.GetValueNames(), n => n.Equals(name ?? "", StringComparison.OrdinalIgnoreCase));
    }

    public string? Read(string key, string? name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(key, false);
        return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public bool IsEmpty(string key) { using var k = Registry.CurrentUser.OpenSubKey(key, false); return k is null || (k.ValueCount == 0 && k.SubKeyCount == 0); }

    public string? Write(RegistryWrite w) => !PlayerDefaults.MayWrite(w.Key, w.Name) ? PlayerDefaults.NotOurs : Try(() => {
        using var k = Registry.CurrentUser.CreateSubKey(w.Key, true);
        if (w.None) k.SetValue(w.Name, Array.Empty<byte>(), RegistryValueKind.None); else k.SetValue(w.Name, w.Data, RegistryValueKind.String);
    });

    public string? DeleteValue(string key, string? name) => !PlayerDefaults.MayWrite(key, name) ? PlayerDefaults.NotOurs : Try(() => {
        using var k = Registry.CurrentUser.OpenSubKey(key, true);
        k?.DeleteValue(name ?? "", false);
    });

    public string? DeleteKey(string key)
    {
        if (PlayerDefaults.MayRemoveKey(key, empty: false)) return Try(() => Registry.CurrentUser.DeleteSubKeyTree(key, false));
        // one that other apps use too: only when nothing is in it (DeleteSubKey itself refuses a key with keys in it)
        return PlayerDefaults.MayRemoveKey(key, empty: true) ? Try(() => { if (IsEmpty(key)) Registry.CurrentUser.DeleteSubKey(key, false); }) : PlayerDefaults.NotOurs;
    }

    static string? Try(Action change)
    {
        try { change(); return null; }
        catch (Exception e) when (PlayerDefaults.Refused(e) || e is InvalidOperationException) { return RamWords.Of(e); }
    }
}
