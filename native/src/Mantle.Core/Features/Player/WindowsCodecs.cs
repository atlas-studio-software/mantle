using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Mantle.Core.Features.Player;

/// <summary>
/// Asks this Windows, once per codec and session: containers from Media Foundation's registered file handlers, decoders from its own list of
/// them (so a codec extension from the Store counts, and one that is not installed does not). Reads only; nothing is started or registered.
/// </summary>
public sealed unsafe partial class WindowsCodecs : IPlayerWindows
{
    const string Handlers = @"SOFTWARE\Microsoft\Windows Media Foundation\ByteStreamHandlers";
    const string WebMedia = "Microsoft.WebMediaExtensions_8wekyb3d8bbwe";
    readonly ConcurrentDictionary<string, bool?> _opens = new(), _decodes = new();

    static readonly Dictionary<string, string[]> Endings = new(StringComparer.Ordinal) {
        ["mp4"] = [".mp4"], ["mov"] = [".mov"], ["webm"] = [".webm"], ["mkv"] = [".mkv"], ["ogg"] = [".ogg", ".oga", ".opus"], ["mp3"] = [".mp3"], ["flac"] = [".flac"], ["wav"] = [".wav"], ["adts"] = [".aac", ".adts"],
        ["avi"] = [".avi"], ["asf"] = [".asf", ".wmv"], ["mpegts"] = [".ts", ".m2ts"], ["mpegps"] = [".mpg", ".mpeg"], ["flv"] = [".flv"], ["rm"] = [".rm"], ["aiff"] = [".aiff", ".aif"], ["ac3"] = [".ac3"],
        ["dts"] = [".dts"], ["ape"] = [".ape"], ["midi"] = [".mid"], ["amr"] = [".amr"] };

    public bool? Opens(string container) => _opens.GetOrAdd(container, static c => {
        if (!Endings.TryGetValue(c, out var ends)) return null;
        try {
            using var k = Registry.LocalMachine.OpenSubKey(Handlers);
            if (k is null) return null;
            foreach (string e in ends) { using var h = k.OpenSubKey(e); if (h is not null && h.ValueCount > 0) return true; }
            // The Store's Ogg reader belongs to its package and is not in that list.
            return c == "ogg" ? Installed(WebMedia) : false;
        } catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    });

    static bool? Installed(string family)
    {
        try {
            uint count = 0, len = 0;
            int r = GetPackagesByPackageFamily(family, &count, null, &len, null);
            return r is 0 or 122 ? count > 0 : null;                                    // 122: there are some, and no room was given for them
        } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    static Guid Tag(uint t) => new(t, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71);
    static Guid Cc(string s) => Tag((uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24));

    static readonly Dictionary<string, Guid[]> Kinds = new(StringComparer.Ordinal) {
        ["h264"] = [Cc("H264")], ["hevc"] = [Cc("HEVC")], ["av1"] = [Cc("AV01")], ["vp9"] = [Cc("VP90")], ["vp8"] = [Cc("VP80")], ["theora"] = [Cc("theo")], ["mpeg4"] = [Cc("MP4V"), Cc("XVID"), Cc("DIVX"), Cc("DX50")],
        ["mpeg2"] = [new("e06d8026-db46-11cf-b4d1-00805f6cbbea")], ["mpeg1"] = [Cc("MPG1")], ["mjpeg"] = [Cc("MJPG")], ["wmv"] = [Cc("WMV3"), Cc("WMV2"), Cc("WMV1")], ["vc1"] = [Cc("WVC1")],
        ["aac"] = [Tag(0x1610)], ["mp3"] = [Tag(0x55)], ["mp2"] = [Tag(0x50)], ["opus"] = [Tag(0x704f)], ["flac"] = [Tag(0xf1ac)], ["alac"] = [Tag(0x6c61)], ["wma"] = [Tag(0x161), Tag(0x162), Tag(0x163)],
        ["adpcm"] = [Tag(2), Tag(0x11)], ["amr"] = [Tag(0x7361)], ["dts"] = [Tag(8)], ["vorbis"] = [new("8d2fd10b-5841-4a6b-8905-588fec1aded9")],
        ["ac3"] = [new("e06d802c-db46-11cf-b4d1-00805f6cbbea")], ["eac3"] = [new("a7fb87af-2d02-42fb-a4d4-05cd93843bdd")] };
    static readonly HashSet<string> Pictures = ["h264", "hevc", "av1", "vp9", "vp8", "theora", "mpeg4", "mpeg2", "mpeg1", "mjpeg", "wmv", "vc1"];

    public bool? Decodes(string codec) => _decodes.GetOrAdd(codec, static c => {
        if (c == "pcm") return true;
        if (!Kinds.TryGetValue(c, out var kinds)) return false;                         // TrueHD, APE, ProRes, RealMedia, MIDI: Windows has no decoder to list
        bool? any = false;
        foreach (var k in kinds) {
            bool? r = HasDecoder(Pictures.Contains(c), k);
            if (r == true) return true;
            if (r is null) any = null;
        }
        return any;
    });

    static readonly Guid VideoDecoder = new("d6c02d4b-6833-45b4-971a-05a4b04bab91"), AudioDecoder = new("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7");
    static readonly Guid MajorVideo = Tag(0x73646976), MajorAudio = Tag(0x73647561);
    const uint Flags = 0x1 | 0x2 | 0x4 | 0x10 | 0x40;                                    // sync, async, hardware, local, sorted

    static bool? HasDecoder(bool video, Guid sub)
    {
        nint* list = null;
        uint n = 0;
        try {
            var input = new TypeInfo { Major = video ? MajorVideo : MajorAudio, Sub = sub };
            int hr = MFTEnumEx(video ? VideoDecoder : AudioDecoder, Flags, &input, null, &list, &n);
            return hr < 0 ? null : n > 0;
        } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }   // Windows N has no Media Foundation until its feature pack
        finally {
            if (list is not null) {
                for (uint i = 0; i < n; i++) if (list[i] != 0) Marshal.Release(list[i]);
                Marshal.FreeCoTaskMem((nint)list);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct TypeInfo { public Guid Major, Sub; }

    [LibraryImport("mfplat.dll")] private static partial int MFTEnumEx(Guid category, uint flags, TypeInfo* input, TypeInfo* output, nint** activate, uint* count);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GetPackagesByPackageFamily(string family, uint* count, char** names, uint* length, char* buffer);
}
