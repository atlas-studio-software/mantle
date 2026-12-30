// ShotFrameTests.cs - the pictures sidecar/Screenshot.cs makes, checked byte for byte: the frozen frame's file, what Copy
// builds and what Save writes. The native app reuses that file as source (PLAN A4), so this IS the native behaviour.
//
// Never the screen and never the clipboard: every grab here is `synthetic` (each pixel's colour is worked out from where
// it is, with junk in its fourth byte), and every copy is a `dryRun` that writes the block it would have handed over to a
// scratch folder under %TEMP%. Numbers go in as doubles, as Json.Parse hands them over.
// Parity rows: SHOT-006, 311, 316, 319, 375, 376, 382, 383, OCR-013.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Screenshot {
  [TestClass]
  [DoNotParallelize]   // the sidecar holds one frame at a time
  public class ShotFrameTests {
    string _root;

    [TestInitialize]
    public void Up() {
      _root = Path.Combine(Path.GetTempPath(), "mantle-shot-frames-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Down() {
      object r;
      InProcess.Run("shot.release", new Dictionary<string, object>(), out r);
      try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    static Dictionary<string, object> Args(params object[] kv) {
      var d = new Dictionary<string, object>();
      for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1] is int ? (double)(int)kv[i + 1] : kv[i + 1];
      return d;
    }

    static IDictionary Ok(string cmd, params object[] kv) {
      object r;
      Assert.IsNull(InProcess.Run(cmd, Args(kv), out r), cmd);
      return (IDictionary)r;
    }

    static string No(string cmd, params object[] kv) {
      object r;
      string err = InProcess.Run(cmd, Args(kv), out r);
      Assert.IsNotNull(err, cmd + " was not refused");
      return err;
    }

    IDictionary Grab() { return Ok("shot.grab", "dir", Path.Combine(_root, "frames"), "synthetic", true); }
    static int I(IDictionary d, string k) { return Convert.ToInt32(d[k]); }
    static IDictionary Main(IDictionary grab) { return ((IEnumerable)grab["monitors"]).Cast<IDictionary>().First(m => m["file"] != null); }

    /// Blue, green, red of the pattern at a virtual-screen pixel (FillSynthetic).
    static byte[] Want(int x, int y) { return new[] { (byte)(x & 255), (byte)(y & 255), (byte)((((x >> 8) & 15) << 4) | ((y >> 8) & 15)) }; }

    static void Is(byte[] want, byte b, byte g, byte r, string where) {
      Assert.AreEqual(want[0] + "," + want[1] + "," + want[2], b + "," + g + "," + r, where);
    }

    [TestMethod]
    public void The_frozen_frames_file_is_top_down_RGBA_and_opaque_whatever_was_in_the_fourth_byte() {
      IDictionary m = Main(Grab()), frame = (IDictionary)m["frame"], px = (IDictionary)m["pixels"];
      byte[] f = File.ReadAllBytes((string)m["file"]);
      int w = I(frame, "w"), h = I(frame, "h"), at = I(px, "offset");
      Assert.AreEqual("rgba", px["format"]);
      Assert.AreEqual("BM", "" + (char)f[0] + (char)f[1]);
      Assert.AreEqual(at, BitConverter.ToInt32(f, 10));
      Assert.AreEqual(w, BitConverter.ToInt32(f, 18));
      Assert.AreEqual(-h, BitConverter.ToInt32(f, 22));        // negative height: the first row is the top one
      Assert.AreEqual(32, BitConverter.ToInt16(f, 28));
      Assert.AreEqual(3, BitConverter.ToInt32(f, 30));         // BI_BITFIELDS
      Assert.AreEqual(0x000000FF, BitConverter.ToInt32(f, 54)); // red comes first in memory
      Assert.AreEqual(0x0000FF00, BitConverter.ToInt32(f, 58));
      Assert.AreEqual(0x00FF0000, BitConverter.ToInt32(f, 62));
      Assert.AreEqual((long)at + (long)w * h * 4, f.LongLength);
      foreach (var p in new[] { new Point(0, 0), new Point(w - 1, 0), new Point(3, h - 1), new Point(w / 2, h / 2) }) {
        int o = at + (p.Y * w + p.X) * 4;
        Is(Want(I(frame, "x") + p.X, I(frame, "y") + p.Y), f[o + 2], f[o + 1], f[o], "at " + p);
      }
      for (int o = at + 3; o < f.Length; o += 4) if (f[o] != 255) Assert.Fail("the byte at " + o + " is " + f[o] + ", so that pixel is see-through");
    }

    [TestMethod]
    public void The_grab_lists_windows_as_real_pixels_with_the_desktop_marked_and_never_the_ones_left_out() {
      IDictionary g = Grab();
      var wins = ((IEnumerable)g["windows"]).Cast<IDictionary>().ToList();
      IDictionary v = (IDictionary)g["virt"];
      var handles = new List<string>();
      foreach (IDictionary w in wins) {
        Assert.IsTrue(I(w, "w") > 0 && I(w, "h") > 0, "a window with no size was listed");
        Assert.IsTrue(I(w, "x") < I(v, "x") + I(v, "w") && I(w, "x") + I(w, "w") > I(v, "x"), "a window off the screens was listed");
        Assert.IsFalse(w.Contains("title"), "a window's title was handed over");
        string h = Convert.ToString(w["hwnd"]), cls = Mantle.Win32.GetClassName(new IntPtr(long.Parse(h)));
        if (!string.IsNullOrEmpty(cls)) Assert.AreEqual(cls == "Progman" || cls == "WorkerW" ? "desktop" : "window", w["kind"], cls);
        handles.Add(h);
      }
      if (handles.Count == 0) Assert.Inconclusive("this session has no window to list");
      object r;
      Assert.IsNull(InProcess.Run("shot.grab", Args("dir", Path.Combine(_root, "frames"), "synthetic", true, "exclude", new List<object> { handles[0] }), out r));
      Assert.IsFalse(((IEnumerable)((IDictionary)r)["windows"]).Cast<IDictionary>().Any(w => Convert.ToString(w["hwnd"]) == handles[0]), "a window Mantle left out was listed");
    }

    [TestMethod]
    public void A_new_grab_deletes_what_the_last_one_or_a_crash_left_and_nothing_else() {
      string dir = Path.Combine(_root, "frames");
      IDictionary one = Grab();
      string first = (string)Main(one)["file"];
      string left = Path.Combine(dir, Path.GetFileName(first).Replace("-" + I(one, "grab") + "-", "-99999-")), other = Path.Combine(dir, "holiday.bmp");
      File.WriteAllBytes(left, new byte[] { 1 });
      File.WriteAllBytes(other, new byte[] { 1 });
      IDictionary two = Grab();
      Assert.AreEqual(1, I(two, "staleDeleted"));
      Assert.IsFalse(File.Exists(first) || File.Exists(left));
      Assert.IsTrue(File.Exists(other));
      Assert.IsTrue(File.Exists((string)Main(two)["file"]));
      StringAssert.Contains(No("shot.save", "grab", I(one, "grab"), "dir", _root, "name", "a", "x", 0, "y", 0, "w", 5, "h", 5), "is gone");
      Ok("shot.release", "grab", I(two, "grab"));
      Assert.IsFalse(File.Exists((string)Main(two)["file"]));
      StringAssert.Contains(No("shot.copy", "grab", I(two, "grab"), "x", 0, "y", 0, "w", 5, "h", 5, "dryRun", true), "is gone");
      StringAssert.Contains(No("shot.ocr", "grab", I(two, "grab"), "x", 0, "y", 0, "w", 50, "h", 50), "is gone");
    }

    [TestMethod]
    public void Copy_builds_a_bottom_up_picture_every_app_reads_and_clips_a_box_that_hangs_off_the_screen() {
      IDictionary g = Grab(), v = (IDictionary)g["virt"];
      int vx = I(v, "x"), vy = I(v, "y"), id = I(g, "grab");
      IDictionary c = Ok("shot.copy", "grab", id, "x", vx - 30, "y", vy - 20, "w", 130, "h", 80, "dryRun", true, "dump", Path.Combine(_root, "clip"));
      Assert.AreEqual("100x60 at " + vx + "," + vy, I(c, "w") + "x" + I(c, "h") + " at " + I(c, "x") + "," + I(c, "y"));
      Assert.AreEqual("CF_DIB", c["format"]);
      byte[] f = File.ReadAllBytes((string)c["dumped"]);
      Assert.AreEqual(14 + 40 + 100 * 60 * 4, f.Length);
      Assert.AreEqual(40, BitConverter.ToInt32(f, 14));        // BITMAPINFOHEADER
      Assert.AreEqual(100, BitConverter.ToInt32(f, 18));
      Assert.AreEqual(60, BitConverter.ToInt32(f, 22));        // positive height: the last row comes first
      Assert.AreEqual(32, BitConverter.ToInt16(f, 28));
      Assert.AreEqual(0, BitConverter.ToInt32(f, 30));         // BI_RGB
      for (int y = 0; y < 60; y += 59) for (int x = 0; x < 100; x += 33) {
        int o = 54 + ((59 - y) * 100 + x) * 4;
        Is(Want(vx + x, vy + y), f[o], f[o + 1], f[o + 2], x + "," + y);
        Assert.AreEqual(255, f[o + 3]);
      }
      StringAssert.Contains(No("shot.copy", "grab", id, "x", vx - 500, "y", vy, "w", 100, "h", 100, "dryRun", true), "is outside the capture");
      StringAssert.Contains(No("shot.copy", "grab", id, "x", vx, "y", vy, "w", 0, "h", 100, "dryRun", true), "must be positive");
    }

    [TestMethod]
    public void Save_writes_an_opaque_picture_of_just_the_box_and_never_over_a_file_that_is_there() {
      IDictionary g = Grab(), v = (IDictionary)g["virt"];
      int x = I(v, "x") + 40, y = I(v, "y") + 30, id = I(g, "grab");
      string dir = Path.Combine(_root, "pics", "made on the way");
      Func<IDictionary> save = () => Ok("shot.save", "grab", id, "dir", dir, "name", "Shot", "x", x, "y", y, "w", 120, "h", 90);
      IDictionary one = save();
      byte[] was = File.ReadAllBytes((string)one["path"]);
      Assert.AreEqual(8, was[24]);                              // the PNG header: 8 bits a channel,
      Assert.IsTrue(was[25] == 2 || was[25] == 6, "colour type " + was[25]);   // red green blue, with or without a fourth channel
      using (var b = new Bitmap((string)one["path"])) {
        Assert.AreEqual(new Size(120, 90), b.Size);
        for (int py = 0; py < 90; py++) for (int px = 0; px < 120; px++) if (b.GetPixel(px, py).A != 255) Assert.Fail("the pixel at " + px + "," + py + " is see-through");
        foreach (var p in new[] { new Point(0, 0), new Point(119, 0), new Point(0, 89), new Point(119, 89), new Point(61, 47) }) {
          Color c = b.GetPixel(p.X, p.Y);
          Is(Want(x + p.X, y + p.Y), c.B, c.G, c.R, "at " + p);
        }
      }
      Assert.AreEqual("Shot (2).png", save()["name"]);
      Assert.AreEqual("Shot (3).png", save()["name"]);
      CollectionAssert.AreEqual(was, File.ReadAllBytes((string)one["path"]));

      for (int n = 4; n <= 999; n++) File.WriteAllBytes(Path.Combine(dir, "Shot (" + n + ").png"), new byte[0]);
      StringAssert.Contains(No("shot.save", "grab", id, "dir", dir, "name", "Shot", "x", x, "y", y, "w", 5, "h", 5), "999 screenshots with this name already exist");
      foreach (string bad in new[] { @"..\Shot", "a/b", @"C:\Shot", "" })
        StringAssert.Contains(No("shot.save", "grab", id, "dir", dir, "name", bad, "x", x, "y", y, "w", 5, "h", 5), "a plain file name without a folder");
      Assert.AreEqual(999, Directory.GetFiles(dir).Length);
      StringAssert.Contains(No("shot.save", "grab", id, "dir", dir, "name", "Shot", "x", I(v, "x") - 900, "y", y, "w", 5, "h", 5), "is outside the capture");
    }
  }
}
