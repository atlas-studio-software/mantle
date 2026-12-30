// OcrReadTests.cs - what Copy text really reads: made-up lines are drawn into a synthetic frame (never the screen) and
// go through Windows' own reader, the way sidecar/test-ocr.js does it, with that test's bars.
// A PC with no language that can read says so (Inconclusive): then this proves nothing.
// Parity rows: OCR-002, OCR-008, OCR-011, OCR-012, OCR-013.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Ocr {
  [TestClass]
  [DoNotParallelize]   // the sidecar holds one frame at a time
  public class OcrReadTests {
    string _root;

    [TestInitialize]
    public void Up() {
      _root = Path.Combine(Path.GetTempPath(), "mantle-ocr-read-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Down() {
      object r;
      InProcess.Run("shot.release", new Dictionary<string, object>(), out r);
      try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static IDictionary Ok(string cmd, params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1] is int ? (double)(int)kv[i + 1] : kv[i + 1];
      object r;
      Assert.IsNull(InProcess.Run(cmd, d, out r), cmd);
      return (IDictionary)r;
    }

    static int I(IDictionary d, string k) { return Convert.ToInt32(d[k]); }

    static IDictionary Reader() {
      IDictionary s = Ok("ocr.status");
      if (!(bool)s["available"]) Assert.Inconclusive("nothing on this PC can read text: " + s["why"]);
      return s;
    }

    /// The share of characters that are right: 1 minus the edits between the two over the longer one.
    static double Right(string got, string want) {
      var row = Enumerable.Range(0, want.Length + 1).ToArray();
      for (int i = 1; i <= got.Length; i++) {
        int diag = row[0];
        row[0] = i;
        for (int j = 1; j <= want.Length; j++) {
          int up = row[j];
          row[j] = Math.Min(Math.Min(up, row[j - 1]) + 1, diag + (got[i - 1] == want[j - 1] ? 0 : 1));
          diag = up;
        }
      }
      return 1 - row[want.Length] / (double)Math.Max(1, Math.Max(got.Length, want.Length));
    }

    /// Draws the lines, reads them back, and gives the reply.
    IDictionary Read(int px, string[] lines, double bar) {
      IDictionary g = Ok("shot.grab", "dir", Path.Combine(_root, "frames"), "synthetic", true, "text", lines.Cast<object>().ToList(),
        "textAt", new Dictionary<string, object> { { "x", 60.0 }, { "y", 60.0 } }, "textPx", px, "textPad", 60), b = (IDictionary)g["textBox"];
      IDictionary r = Ok("shot.ocr", "grab", I(g, "grab"), "x", I(b, "x") + 30, "y", I(b, "y") + 30, "w", I(b, "w") - 60, "h", I(b, "h") - 60);
      var read = ((IEnumerable)r["lines"]).Cast<IDictionary>().ToList();
      var drawn = lines.Where(l => l.Length > 0).ToArray();
      Assert.AreEqual(drawn.Length, read.Count, px + " px: the number of lines");
      double right = Right(string.Join("\n", read.Select(l => (string)l["text"])), string.Join("\n", drawn));
      Assert.IsTrue(right >= bar, px + " px: " + right.ToString("P1") + " of the characters are right, not " + bar.ToString("P0"));
      double last = -1;
      foreach (IDictionary l in read) {
        double y = Convert.ToDouble(l["y"]), x = Convert.ToDouble(l["x"]), w = Convert.ToDouble(l["w"]), h = Convert.ToDouble(l["h"]);
        Assert.IsTrue(y > last && x >= 0 && w > 0 && h > 0 && x + w <= I(r, "w") + 1 && y + h <= I(r, "h") + 1, px + " px: a line's box is out of order or outside the area");
        last = y;
      }
      return r;
    }

    [TestMethod]
    public void The_reader_is_one_of_the_languages_installed_and_a_missing_one_is_asked_for_again_within_a_minute() {
      IDictionary s = Ok("ocr.status");
      Assert.IsTrue(I(s, "retryMs") > 0 && I(s, "retryMs") <= 60000, "asked again after " + s["retryMs"] + " ms");
      s = Reader();
      CollectionAssert.Contains(((IEnumerable)s["langs"]).Cast<object>().ToList(), s["lang"]);
    }

    [TestMethod]
    public void Drawn_text_is_read_back_nearly_letter_for_letter_line_by_line() {
      IDictionary s = Reader();
      IDictionary r = Read(16, new[] { "Question 7: A train leaves the station at 3:45 PM", "traveling 62 miles per hour. How far has it gone", "by 6:15 PM? Show your work (round to 0.1 mi)." }, .97);
      Assert.AreEqual(s["lang"], r["lang"]);
      Assert.AreEqual(2, I(r, "scale"), "small text is read at twice its size");
      Assert.IsTrue(Convert.ToDouble(((IDictionary)r["ms"])["ocr"]) > 0, "no time was measured");
      Read(13, new[] { "Which is a prime number?", "", "A) 21", "B) 23", "C) 25" }, .95);
      Read(20, new[] { "Caf\u00e9 cr\u00e8me, d\u00e9j\u00e0 vu, na\u00efve fa\u00e7ade", "Gr\u00f6\u00dfe: 12 \u00c4pfel f\u00fcr J\u00fcrgen" }, .80);
    }

    [TestMethod]
    public void A_whole_screen_is_read_in_under_3_seconds_and_a_speck_or_a_place_off_the_screen_is_refused() {
      Reader();
      IDictionary g = Ok("shot.grab", "dir", Path.Combine(_root, "frames"), "synthetic", true, "text", new List<object> { "Harbor lane 12" },
        "textAt", new Dictionary<string, object> { { "x", 60.0 }, { "y", 60.0 } }, "textPx", 16, "textPad", 60);
      IDictionary m = (IDictionary)((IEnumerable)g["monitors"]).Cast<IDictionary>().First(x => x["file"] != null)["frame"];
      IDictionary r = Ok("shot.ocr", "grab", I(g, "grab"), "x", I(m, "x"), "y", I(m, "y"), "w", I(m, "w"), "h", I(m, "h"));
      double ms = Convert.ToDouble(((IDictionary)r["ms"])["total"]);
      Assert.IsTrue(ms < 3000, "a whole screen took " + ms.ToString("N0") + " ms");
      foreach (var (x, w, why) in new[] { (I(m, "x"), 5.0, "too small"), (-1000000, 50.0, "outside the capture") }) {
        object no;
        string err = InProcess.Run("shot.ocr", new Dictionary<string, object> { { "grab", (double)I(g, "grab") }, { "x", (double)x }, { "y", (double)I(m, "y") }, { "w", w }, { "h", w } }, out no);
        StringAssert.Contains(err, why);
      }
    }
  }
}
