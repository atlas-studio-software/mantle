// FilesPane.cs - the words of the Preview and Properties panes. Port of ui/files/panes.js side.* (:508-662).
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Files.Model;

/// <summary>One line of the Properties pane. Quiet: said, but nothing to look at ("None").</summary>
public readonly record struct PaneRow(string Label, string Value, bool Quiet = false);

public static class FilesPane
{
    public const string PickOne = "Select a file to preview it", BinHasNone = "Items in the Recycle Bin have no preview; restore it first",
        Loading = "Loading the preview\u2026", Counting = "Counting\u2026", Reading = "Reading the file\u2026", NotYet = "Not computed yet";

    static readonly (int Bit, string Name)[] Attrs =
        { (1, "Read-only"), (2, "Hidden"), (4, "System"), (32, "Archive"), (0x400, "Link or junction"), (0x800, "Compressed"), (0x4000, "Encrypted"), (0x1000, "Offline") };
    public static readonly (string Key, string Label)[] Hashes = { ("sha256", "SHA-256"), ("sha1", "SHA-1"), ("sha512", "SHA-512"), ("md5", "MD5") };

    public static string AttrWords(long a) => string.Join(", ", Attrs.Where(x => (a & x.Bit) != 0).Select(x => x.Name));

    /// "1.2 MB (1,234,567 bytes)"; under a kilobyte the bytes alone, not the same number twice.
    public static string SizeWords(double bytes) => bytes < 1024 ? FilesModel.FmtBytes(bytes) : $"{FilesModel.FmtSize(bytes)} ({FilesModel.FmtBytes(bytes)})";

    /// While a folder is counted, and after.
    public static string FolderSize(double bytes, bool done) => SizeWords(bytes) + (done ? "" : " so far");
    public static string Contains(double files, double dirs, double denied, string? error) =>
        $"{FilesModel.Plural(files, "file")}, {FilesModel.Plural(dirs, "folder")}"
        + (denied > 0 ? $" \u00B7 {FilesModel.Plural(denied, "folder")} could not be read" : "")
        + (error != null ? $" \u00B7 stopped. {FilesModel.PlainReason(error)}" : "");

    public static string Cut(double shown, double size) => $"Showing the first {FilesModel.FmtSize(shown)}; the file is {FilesModel.FmtSize(size)}.";
    public static string NoneHere(int count) => $"{FilesModel.Plural(count, "item")} here. Select one to see its properties.";

    /// Several items: their kind in words, and what they add up to.
    public static (string Kind, List<PaneRow> Rows) Several(IEnumerable<FileItem> items)
    {
        var s = FilesModel.Summarize(items);
        return (s.Dirs > 0 && s.Files > 0 ? "Files and folders" : s.Dirs > 0 ? "Folders" : "Files", new()
        {
            new("Files", FilesModel.FmtCount(s.Files)), new("Folders", FilesModel.FmtCount(s.Dirs)),
            new("Size", FilesModel.FmtSize(s.Bytes) + (s.Dirs > 0 ? " (files only; folders are not counted)" : "")),
        });
    }

    /// What the Recycle Bin knows of an item.
    public static List<PaneRow> Binned(FileItem it) => Some(new("Original location", it.Loc ?? it.Orig ?? ""), new("Date deleted", FilesModel.FmtDate(it.Del)), new("Size", it.D ? "" : SizeWords(it.S)));

    public static List<PaneRow> Drive(string path, string? fs, double? free, double? total, bool ready, string? why)
    {
        bool ok = ready && total > 0 && free != null;
        return Some(new("Path", path), new("File system", fs ?? ""), new("Used", ok ? SizeWords(total!.Value - free!.Value) : ""), new("Free", ok ? SizeWords(free!.Value) : ""),
            new("Capacity", ok ? FilesModel.FmtSize(total) : ""), new("Problem", ready ? "" : FilesModel.PlainReason(why ?? "not ready")));
    }

    /// One file or folder, as the disk answered.
    public static List<PaneRow> One(string? type, string? location, bool dir, double size, long created, long modified, long opened, long attrs, string? target)
    {
        string a = AttrWords(attrs);
        return Some(new("Type", type ?? ""), new("Location", location ?? ""), new("Size", dir ? Counting : SizeWords(size)), new("Contains", dir ? Counting : ""),
            new("Created", FilesModel.FmtDate(created)), new("Modified", FilesModel.FmtDate(modified)), new("Accessed", FilesModel.FmtDate(opened)),
            new("Attributes", a.Length > 0 ? a : "None", a.Length == 0), new("Target", target ?? ""));
    }

    static List<PaneRow> Some(params PaneRow[] rows) => rows.Where(r => r.Value.Length > 0).ToList();
}
