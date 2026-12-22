// ClipCaptureTests.Rest.cs - the parts of the capture, limit and paste rows ClipCaptureTests.cs leaves out: rich text,
// the thumbnail's form, more than 20 files, unreadable privacy flags, the REAL limits (4 MB, 96 MB, 64 MB), and what a
// paste of a long, a rich or a two-in-one item carries. Same fixtures, same rules: no clipboard, no profile, no text printed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.ClipEmoji {
  public partial class ClipCaptureTests {
    static Dictionary<string, object> Rtf(string r) { return Req("name", "Rich Text Format", "rtf", r); }
    static Dictionary<string, object> Long(string t, double times) { return Req("name", "CF_UNICODETEXT", "text", t, "repeat", times); }

    /// A dry paste of an item: format name -> bytes. The round trip must hold.
    static Dictionary<string, int> DryPaste(IDictionary item) {
      IDictionary r = Ok("clip.paste", Req("item", item["id"], "hwnd", "0", "dryRun", true));
      Assert.AreEqual(true, r["roundTrip"], "the formats do not decode back: " + r["roundTripError"]);
      return ((IList)r["formats"]).Cast<IDictionary>().ToDictionary(f => (string)f["name"], f => N(f, "bytes"));
    }

    // CLIP-021, CLIP-050: the line count, and both rich forms: RTF alone, and HTML with RTF in one paste
    [TestMethod]
    public void Rich_text_keeps_its_HTML_and_its_RTF_and_the_lines_are_counted() {
      Copy(Text("one\r\ntwo\r\nthree"));
      Assert.AreEqual(3, N(Items()[0], "lines"));
      Copy(Text("rtf only"), Rtf("{\\rtf1 rtf only}"));
      Assert.AreEqual(true, Items()[0]["rich"], "RTF alone marks the item formatted");
      Copy(Text("both forms"), Html("<b>both</b> forms"), Rtf("{\\rtf1 both forms}"));
      Dictionary<string, int> f = DryPaste(Items()[0]);
      CollectionAssert.IsSubsetOf(new[] { "CF_UNICODETEXT", "HTML Format", "Rich Text Format" }, f.Keys.ToArray());
    }

    // CLIP-022: the thumbnail is a JPEG, and a picture that came as a DIB is kept (and pasted) as a PNG
    [TestMethod]
    public void The_thumbnail_is_a_JPEG_and_a_DIB_copy_is_kept_as_a_PNG() {
      Copy(Pic("CF_DIBV5", "#AA5522", 30, 20));
      IDictionary i = Items()[0];
      Assert.AreEqual(30, N(i, "w"));
      Assert.AreEqual(20, N(i, "h"));
      StringAssert.StartsWith((string)i["thumb"], "data:image/jpeg;base64,");
      CollectionAssert.Contains(DryPaste(i).Keys.ToArray(), "PNG");
    }

    // CLIP-023: 25 files: the first 20 are listed, the count is the true one
    [TestMethod]
    public void Of_25_copied_files_20_are_listed_and_25_are_counted() {
      Copy(Drop(Enumerable.Range(1, 25).Select(k => @"D:\made-up\file-" + k + ".txt").ToArray()));
      IDictionary f = Items()[0];
      Assert.AreEqual(25, N(f, "fileCount"));
      var files = ((IList)f["files"]).Cast<IDictionary>().ToList();
      Assert.AreEqual(20, files.Count);
      Assert.AreEqual("file-1.txt", files[0]["name"]);
      Assert.AreEqual(@"D:\made-up\file-20.txt", files[19]["path"]);
    }

    // CLIP-024, CLIP-050: a paste of a picture that carries its file puts both back
    [TestMethod]
    public void A_paste_of_a_picture_with_its_file_carries_both() {
      Copy(Pic("PNG", "#336699"));
      Copy(Pic("PNG", "#336699"), Drop(@"D:\made-up\shot.png"));
      CollectionAssert.IsSubsetOf(new[] { "PNG", "CF_DIB", "CF_HDROP" }, DryPaste(Items().Single()).Keys.ToArray());
    }

    // CLIP-029: a flag that is there but cannot be read, or is shorter than a number, counts as "no"
    [TestMethod]
    public void A_privacy_flag_that_is_short_or_unreadable_counts_as_private() {
      Assert.AreEqual("skipped:private:canInclude", Copy(Text(Secret), Req("name", "CanIncludeInClipboardHistory", "b64", "AQA=")));
      Assert.AreEqual("skipped:private:canInclude", Copy(Text(Secret), Req("name", "CanIncludeInClipboardHistory", "nodata", true)));
      Assert.AreEqual("skipped:private:canUpload", Copy(Text(Secret), Req("name", "CanUploadToCloudClipboard", "b64", "AQA=")));
      Assert.AreEqual("skipped:private:canUpload", Copy(Text(Secret), Req("name", "CanUploadToCloudClipboard", "nodata", true)));
      Assert.AreEqual(0, Items().Count);
    }

    // CLIP-032, CLIP-033, CLIP-034: the limits a real history runs with, and copies just under and just over them
    [TestMethod]
    public void The_real_limits_are_25_items_4_MB_a_copy_96_MB_a_picture_and_64_MB_in_all() {
      const long MB = 1048576;
      IDictionary lim = Ok("clip.limits", Req());
      Assert.AreEqual(25, N(lim, "maxItems"));
      Assert.AreEqual(4 * MB, Convert.ToInt64(lim["maxItemBytes"]));
      Assert.AreEqual(96 * MB, Convert.ToInt64(lim["maxImageSourceBytes"]));
      Assert.AreEqual(64 * MB, Convert.ToInt64(lim["memoryBudget"]));
      Assert.AreEqual("added", Copy(Long("0123456789", 209000)));              // 4.18 million bytes
      Assert.AreEqual("skipped:tooLarge", Copy(Long("0123456789", 210000)));   // 4.20 million, over 4 x 1,048,576
      Assert.AreEqual("skipped:tooLarge", Copy(Req("name", "CF_DIB", "size", 97.0 * MB)));
      for (int i = 0; i < 17; i++) Copy(Long("budget-" + i.ToString("00") + "-", 200000));   // 4.0 million bytes each
      Assert.IsTrue(Convert.ToInt64(Ok("clip.status", Req())["bytes"]) <= 64 * MB, "the history is over 64 MB");
      List<IDictionary> items = Items();
      Assert.AreEqual(16, items.Count, "16 of 4.0 million bytes fit in 64 MB, a 17th does not");
      StringAssert.StartsWith((string)items[0]["text"], "budget-16-");
      StringAssert.StartsWith((string)items[15]["text"], "budget-01-");
    }

    // CLIP-035: the page has 2,000 characters; the paste has them all
    [TestMethod]
    public void A_long_text_is_pasted_in_full() {
      Copy(Long("abcdefghij", 220));
      Assert.AreEqual(2000, ((string)Items()[0]["text"]).Length);
      Assert.AreEqual((2200 + 1) * 2, DryPaste(Items()[0])["CF_UNICODETEXT"]);
    }

    // CLIP-041: the words with the real limit in them
    [TestMethod]
    public void An_item_over_4_MB_is_refused_a_pin_with_both_sizes() {
      Ok("clip.seed", Req("items", L(Req("kind", "text", "text", new string('x', 2200000))), "reset", true));
      Assert.AreEqual("too large to pin (4.2 MB, the limit is 4 MB)", Err("clip.pin", Req("item", Items()[0]["id"], "pinned", true)));
      Assert.AreEqual(false, Items()[0]["pinned"]);
    }
  }
}
