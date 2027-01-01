// FilesPreview.cs - what the preview pane can show of a file: the kind by its extension, or by a look at the bytes, and
// the first 256 KB of a text file. Port of _files-core.js previewKind/noPreviewWhy and files.js preview (:1131-1160).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Files;

public static class FilesPreview
{
    public const int TextMax = 256 * 1024, Sniff = 8192;
    public const long SniffMax = 8L * 1024 * 1024;
    public const string Nothing = "nothing to preview", NoKind = "no preview for this kind of file", IsBinary = "a binary file: no text to show",
        IsFolder = "Folders have no preview; Properties (Alt+Enter) shows what is inside";

    static readonly Dictionary<string, string> Kinds = Make(
        ("image", "png jpg jpeg jfif gif webp bmp svg ico avif apng"),
        ("video", "mp4 webm mkv mov m4v ogv"),
        ("audio", "mp3 wav ogg oga flac m4a aac opus weba"),
        ("pdf", "pdf"),
        ("text", "txt md markdown log csv tsv json jsonc json5 xml yml yaml toml ini cfg conf env js mjs cjs ts tsx jsx css scss less html htm vue svelte py rb go rs "
            + "c h cpp hpp cc cs java kt swift php sh bash zsh ps1 psm1 bat cmd sql lua r dart gradle properties gitignore gitattributes editorconfig dockerfile "
            + "makefile srt vtt reg nfo tex rst diff patch"));
    /// Kinds Mantle has no viewer for: named, so the pane says why.
    static readonly Dictionary<string, string> Never = Make(("video", "avi wmv flv"), ("audio", "wma"), ("image", "heic heif tif tiff psd raw"));

    static Dictionary<string, string> Make(params (string Kind, string Exts)[] rows)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (kind, exts) in rows) foreach (string e in exts.Split(' ')) d[e] = kind;
        return d;
    }

    public static string Ext(string path)
    {
        string n = FilesPaths.Name(path);
        int i = n.LastIndexOf('.');
        return i >= 0 ? n[(i + 1)..].ToLowerInvariant() : "";
    }
    /// image, video, audio, pdf, text, none, or sniff (unknown: look at the bytes).
    public static string Kind(string path) => Ext(path) is var e && Kinds.TryGetValue(e, out string? k) ? k : Never.ContainsKey(e) ? "none" : "sniff";
    public static string WhyNot(string path) => Ext(path) is var e && Never.TryGetValue(e, out string? k) ? $"Mantle cannot preview .{e} {k} files yet; open it in its app" : NoKind;

    static JsonObject None(string why) => new() { ["kind"] = "none", ["why"] = why };

    /// <summary>What to say when a picture, a PDF or a film stopped because its file or drive went away. Null when it is the format's own fault.</summary>
    public static string? Lost(Exception e) => FilesWords.Of(e) is var w && w is FilesWords.Gone or FilesWords.NoDrive or FilesWords.Unreachable ? $"it cannot be read: {w}" : null;

    /// <summary>Reads the disk: never call it on the host thread.</summary>
    public static JsonObject Of(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) { var o = None(IsFolder); o["folder"] = true; return o; }
            long size = new FileInfo(path).Length;
            string k = Kind(path);
            if (k is "image" or "video" or "audio" or "pdf") return new JsonObject { ["kind"] = k, ["url"] = PictureSource.AddressOf(path), ["size"] = size };
            if (k == "none") return None(WhyNot(path));
            if (k == "sniff" && size > SniffMax) return None(NoKind);
            byte[] b;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                size = f.Length;
                b = new byte[(int)Math.Min(size, TextMax)];
                int n = f.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
                if (n < b.Length) Array.Resize(ref b, n);
            }
            string encoding = "empty";
            string? text = b.Length == 0 ? "" : FilesGrep.Decode(b, Sniff, out encoding);
            if (text == null) return None(IsBinary);
            bool cut = size > b.Length;
            if (cut) text = text.TrimEnd('\uFFFD');                 // the cut may fall inside a character
            return new JsonObject { ["kind"] = "text", ["text"] = text, ["encoding"] = encoding, ["truncated"] = cut, ["size"] = size };
        }
        catch (Exception e) { return None($"it cannot be read: {FilesWords.Of(e)}"); }
    }
}
