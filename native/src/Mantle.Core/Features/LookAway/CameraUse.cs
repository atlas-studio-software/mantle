using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Mantle.Core.Features.LookAway;

/// <summary>How many other apps use the camera now, and whether this one does. Never which: only counts leave here.</summary>
/// <param name="Error">Why Windows' record could not be read, or null.</param>
public readonly record struct CameraUse(int Others, bool Self, string? Error = null)
{
    private const string Record = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam", Desktop = "NonPackaged";

    /// <summary>One app in Windows' record. A desktop app's key is its file path with # for \.</summary>
    internal readonly record struct Entry(string Key, bool Packaged, long Start, long Stop);

    /// <summary>In use = it was started and has not stopped (Electron's _lookaway-camera.js).</summary>
    internal static CameraUse Count(IEnumerable<Entry> entries, string? ownExe)
    {
        string? own = ownExe?.Replace('\\', '#');
        int others = 0;
        bool self = false;
        foreach (Entry e in entries)
        {
            if (e.Start <= 0 || e.Stop != 0) continue;
            if (!e.Packaged && own != null && string.Equals(e.Key, own, StringComparison.OrdinalIgnoreCase)) self = true; else others++;
        }
        return new(others, self);
    }

    /// <summary>Asks Windows' record. Only a live run may (the App passes this only then).</summary>
    public static CameraUse Read()
    {
        try
        {
            var all = new List<Entry>();
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(Record);
            if (root == null) return new(0, false, "Windows keeps no record of it");
            foreach (string name in root.GetSubKeyNames()) if (name != Desktop) Add(root, name, true);
            using RegistryKey? desktop = root.OpenSubKey(Desktop);
            if (desktop != null) foreach (string name in desktop.GetSubKeyNames()) Add(desktop, name, false);
            return Count(all, Environment.ProcessPath);

            void Add(RegistryKey under, string name, bool packaged)
            {
                using RegistryKey? app = under.OpenSubKey(name);
                if (app?.GetValue("LastUsedTimeStart") is long start) all.Add(new(name, packaged, start, app.GetValue("LastUsedTimeStop") is long stop ? stop : -1));
            }
        }
        catch (Exception e) when (e is IOException or SecurityException or UnauthorizedAccessException or ObjectDisposedException)
        {
            return new(0, false, "Windows did not let Mantle read its record");
        }
    }
}
