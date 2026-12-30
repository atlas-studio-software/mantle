using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Microsoft.Win32;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>What Windows has: <paramref name="Data"/> is null for a value that exists but is not a number.</summary>
public sealed record RamValue(bool Exists, uint? Data, string? Error = null)
{
    public bool Ok => Error == null;
    public bool Holds(uint? data) => Ok && Exists && Data != null && Data == data;
    public static readonly RamValue None = new(false, null);
    public static RamValue Fail(string why) => new(false, null, why);
}

/// <summary>The registry as the engine sees it. Write and Remove return null when done, else the reason in words.</summary>
public interface IRamRegistry
{
    RamValue Read(string hive, string key, string name);
    string? Write(string hive, string key, string name, string type, uint data);
    string? Remove(string hive, string key, string name);
}

/// <summary>The one door to a registry: only HKCU, only DWORD, only a value in <see cref="RamPieces"/>. Anything else is
/// refused in words before the inner registry is asked. Windows' own registry can only be had behind it (<see cref="Windows"/>).</summary>
public sealed class RamGuard : IRamRegistry
{
    readonly IRamRegistry _inner;
    readonly Func<string?> _mayChange;

    /// <param name="mayChange">asked before every change: null = go ahead, else why not in words</param>
    public RamGuard(IRamRegistry inner, Func<string?>? mayChange = null) { _inner = inner; _mayChange = mayChange ?? (() => null); }

    /// The user's real registry. Made only in a --live run (RamReclaimFeature.RegistryFor), and changed only while that run is
    /// the only shell.
    public static IRamRegistry Windows(Func<string?> mayChange) => new RamGuard(new WindowsRamRegistry(), mayChange);

    /// True when Windows' own registry is behind this door (the live-only test asks).
    internal bool Real => _inner is WindowsRamRegistry;

    static string? Refuse(string hive, string key, string name, string type = RamPieces.Dword) =>
        hive != RamPieces.Hkcu ? "Mantle only changes your own settings (HKCU), never " + hive
        : type != RamPieces.Dword ? "Mantle only writes number (DWORD) values"
        : !RamPieces.Allowed(hive, key, name, type) ? "Mantle does not change that setting"
        : null;

    public RamValue Read(string hive, string key, string name) => Refuse(hive, key, name) is { } no ? RamValue.Fail(no) : _inner.Read(hive, key, name);
    public string? Write(string hive, string key, string name, string type, uint data) => Refuse(hive, key, name, type) ?? _mayChange() ?? _inner.Write(hive, key, name, type, data);
    public string? Remove(string hive, string key, string name) => Refuse(hive, key, name) ?? _mayChange() ?? _inner.Remove(hive, key, name);
}

/// <summary>Windows' registry, in process (Electron ran reg.exe for each step). A missing key or value is "not set"; a
/// refusal is never read as "not set". Every change is flushed, so a power cut cannot bring Mantle's value back after its undo
/// record is gone. Reached only through <see cref="RamGuard"/>; a test makes one only in the cloud, on a made-up key.</summary>
sealed class WindowsRamRegistry : IRamRegistry
{
    public RamValue Read(string hive, string key, string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, false);
            if (k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } v) return RamValue.None;
            return new(true, k.GetValueKind(name) == RegistryValueKind.DWord && v is int i ? unchecked((uint)i) : null);
        }
        catch (Exception e) when (Known(e)) { return RamValue.Fail(NotRead(e)); }
    }

    public string? Write(string hive, string key, string name, string type, uint data)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(key, true);
            k.SetValue(name, unchecked((int)data), RegistryValueKind.DWord);
            k.Flush();
            return null;
        }
        catch (Exception e) when (Known(e)) { return Refused(e); }
    }

    public string? Remove(string hive, string key, string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, true);
            k?.DeleteValue(name, false);
            k?.Flush();
            return null;
        }
        catch (Exception e) when (Known(e)) { return Refused(e); }
    }

    static bool Known(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException or ObjectDisposedException;
    internal static string NotRead(Exception e) => "Windows would not say what it is set to (" + RamWords.Of(e) + ")";
    internal static string Refused(Exception e) => "Windows refused the change (" + RamWords.Of(e) + ")";
}

/// <summary>A test run: reads go to the inner registry (or to nothing), writes stay in memory.</summary>
public sealed class DryRamRegistry : IRamRegistry
{
    readonly IRamRegistry _inner;
    readonly Dictionary<string, RamValue> _over = new(StringComparer.OrdinalIgnoreCase);
    public DryRamRegistry(IRamRegistry? inner = null) => _inner = inner ?? new Nothing();

    /// What would have been written: ("write" or "remove", key, name, data).
    public List<(string Op, string Key, string Name, uint? Data)> Writes { get; } = new();

    static string K(string hive, string key, string name) => $"{hive}\\{key}|{name}";
    public RamValue Read(string hive, string key, string name) => _over.TryGetValue(K(hive, key, name), out var v) ? v : _inner.Read(hive, key, name);
    public string? Write(string hive, string key, string name, string type, uint data)
    { Writes.Add(("write", key, name, data)); _over[K(hive, key, name)] = new(true, data); return null; }
    public string? Remove(string hive, string key, string name)
    { Writes.Add(("remove", key, name, null)); _over[K(hive, key, name)] = RamValue.None; return null; }

    sealed class Nothing : IRamRegistry
    {
        public RamValue Read(string hive, string key, string name) => RamValue.None;
        public string? Write(string hive, string key, string name, string type, uint data) => "a test run writes nothing";
        public string? Remove(string hive, string key, string name) => "a test run writes nothing";
    }
}

/// <summary>A failure in plain words: no path, no code (these reach the screen and the log).</summary>
public static class RamWords
{
    public static string Of(Exception e) => e switch
    {
        RamRefused r => r.Message,
        UnauthorizedAccessException or SecurityException => "access is denied",
        System.Text.Json.JsonException or FormatException => "it is not in a form Mantle can read",
        IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "another program has it open",
        IOException io when (io.HResult & 0xFFFF) is 39 or 112 => "the disk is full",
        IOException => "Windows did not allow it",
        _ => "something went wrong in Mantle",
    };
}

/// <summary>A refusal already in plain words.</summary>
public sealed class RamRefused : IOException, ISaid { public RamRefused(string words) : base(words) { } }
