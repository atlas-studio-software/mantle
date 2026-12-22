// MediaVerbTests.cs (lane n-bar-1221) - the parts of sidecar/Media.cs that need no media session: the answer for an app
// that has none, and the art encoder through its own test op (made-up pictures, no player). The native app reuses that
// file as source (PLAN A4), so this IS the native behaviour. Parity rows: BAR-1014, 1015, 1016.
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Media {
  [TestClass]
  public class MediaVerbTests {
    static IDictionary Run(Dictionary<string, object> req) {
      object result;
      string err = InProcess.Run("media", req, out result);
      Assert.IsNull(err, err);
      var d = result as IDictionary;
      Assert.IsNotNull(d, "media answered with no object");
      return d;
    }
    static IDictionary Art(string kind, double w, double h) {
      return Run(new Dictionary<string, object> { { "op", "arttest" }, { "kind", kind }, { "w", w }, { "h", h }, { "artSize", 192.0 } });
    }

    [TestMethod]
    public void BAR_1014_an_app_with_no_session_is_answered_with_null_and_the_reason() {
      var d = Run(new Dictionary<string, object> { { "op", "get" }, { "aumid", "Mantle.Test.NoSuchApp" } });
      if (Equals(d["ok"], false)) Assert.Inconclusive("this machine has no media sessions service: " + d["reason"]);
      Assert.IsNull(d["session"]);
      Assert.AreEqual("no media session from Mantle.Test.NoSuchApp is open", d["sessionReason"]);
      if (Equals(d["count"], 0)) {
        Assert.AreEqual(false, d["present"]);
        Assert.AreEqual("nothing is playing: no app has a media session open", d["reason"]);
      }
    }

    [TestMethod]
    public void BAR_1015_artwork_is_a_192_px_data_url_jpeg_or_png_when_it_has_clear_parts() {
      foreach (string kind in new[] { "photo", "png" }) {
        var d = Art(kind, 600, 600);
        Assert.AreEqual(true, d["ok"], kind + ": " + d["reason"]);
        Assert.AreEqual(192, d["w"]);
        Assert.AreEqual(192, d["h"]);
        StringAssert.StartsWith((string)d["prefix"], "data:image/jpeg;base64,");
      }
      StringAssert.StartsWith((string)Art("alpha", 600, 600)["prefix"], "data:image/png;base64,");
      var wide = Art("photo", 1000, 200);
      Assert.AreEqual(192, wide["w"]);
      Assert.AreEqual(38, wide["h"]);
      var small = Art("photo", 64, 64);
      Assert.AreEqual(64, small["w"], "a small picture was scaled up");
    }

    [TestMethod]
    public void BAR_1016_a_picture_that_cannot_be_read_comes_back_as_null_with_a_reason() {
      foreach (string kind in new[] { "empty", "corrupt", "huge" }) {
        var d = Art(kind, 600, 600);
        Assert.AreEqual(false, d["ok"], kind + " was accepted");
        Assert.IsNull(d["prefix"], kind + " gave a picture");
        Assert.IsFalse(string.IsNullOrEmpty((string)d["reason"]), kind + " gave no reason");
      }
      Assert.AreEqual("the artwork stream was empty", Art("empty", 600, 600)["reason"]);
    }
  }
}
