// SnapRefusalTests.cs (lane n-prove-snap) - what sidecar/Snap.cs says no to, and the name it calls an app by, through the
// sidecar's own dispatcher. Every case here ends before any window or display is looked at: a wrong direction, a wrong zone,
// a made-up window handle to the read-only `snap.info`. Nothing can be moved. Parity rows: SNAP-045, 046, 048.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Snap {
  [TestClass]
  public class SnapRefusalTests {
    const long NoWindow = 0x7FFFFFF2;   // never 0: that would mean the window in front

    static string Refused(string cmd, JsonObject args) {
      args["hwnd"] = NoWindow;
      object result;
      string err = InProcess.Run(cmd, (Dictionary<string, object>)Mantle.Json.Parse(args.ToJsonString()), out result);
      Assert.IsNull(result, cmd + " answered instead of refusing");
      return err;
    }

    [DataTestMethod]
    [DataRow("sideways")] [DataRow("")] [DataRow(null)]
    public void A_direction_that_is_none_is_refused_before_any_window(string dir) {
      var args = new JsonObject();
      if (dir != null) args["dir"] = dir;
      Assert.AreEqual("snap.move needs dir: left, right, up or down", Refused("snap.move", args));
    }

    [DataTestMethod]
    [DataRow("{\"grid\":[2,1],\"cell\":[1,0,2,1]}", "snap.zone: the zone's cells do not fit its 2x1 grid")]
    [DataRow("{\"grid\":[2,2],\"cell\":[0,0,0,1]}", "snap.zone: the zone's cells do not fit its 2x2 grid")]
    [DataRow("{\"grid\":[2],\"cell\":[0,0,1,1]}", "snap.zone: grid must be [cols,rows] and cell [x,y,w,h]")]
    [DataRow("{\"grid\":[2,1],\"cell\":[\"a\",0,1,1]}", "snap.zone: grid and cell must be whole numbers")]
    [DataRow("{\"zone\":\"nowhere\"}", "snap.zone: unknown zone \"nowhere\"")]
    [DataRow("{}", "snap.zone: needs grid:[cols,rows] and cell:[x,y,w,h] (or zone: left/right/tl/tr/bl/br)")]
    public void A_zone_that_makes_no_sense_is_refused_before_any_window(string args, string said) =>
      Assert.AreEqual(said, Refused("snap.zone", (JsonObject)JsonNode.Parse(args)));

    [DataTestMethod]
    [DataRow(13, 1)] [DataRow(1, 13)] [DataRow(0, 1)] [DataRow(1, 0)]
    public void A_grid_is_1_to_12_by_1_to_12(int cols, int rows) {
      string said = Refused("snap.zone", new JsonObject { ["grid"] = new JsonArray(cols, rows), ["cell"] = new JsonArray(0, 0, 1, 1) });
      StringAssert.StartsWith(said, "snap.zone: ");
      StringAssert.Contains(said, "12");
    }

    [TestMethod]
    public void A_window_that_is_gone_is_said_to_have_closed() =>
      Assert.AreEqual("that window has closed", Refused("snap.info", new JsonObject()));

    // ------------------------------------------------------------ the name in a notice

    static string Name(string path, string exe, string title) =>
      (string)typeof(Mantle.Json).Assembly.GetType("Mantle.Snap", true).GetMethod("AppNameOf", BindingFlags.Public | BindingFlags.Static)
        .Invoke(null, new object[] { path, exe, title });

    [TestMethod]
    public void An_app_is_called_what_its_file_says_it_is() {
      string path = Path.Combine(Environment.SystemDirectory, "notepad.exe"), says = FileVersionInfo.GetVersionInfo(path).FileDescription.Trim();
      Assert.AreNotEqual("", says);
      Assert.AreEqual(says, Name(path, "notepad.exe", "plan.txt"));
      Assert.AreEqual(says, Name(path, "notepad.exe", "another.txt"), "and the same the second time, from what was kept");
    }

    [TestMethod]
    public void Without_a_usable_description_it_is_the_exe_without_its_ending_and_a_Store_app_is_its_title() {
      string bare = Path.Combine(Path.GetTempPath(), "mantle-snap-name-" + Guid.NewGuid().ToString("N") + ".exe");
      File.WriteAllText(bare, "no version in here");
      try { Assert.AreEqual("sketchpad", Name(bare, "sketchpad.exe", "A drawing")); } finally { File.Delete(bare); }
      Assert.AreEqual("sketchpad", Name("", "sketchpad.exe", "A drawing"), "no path could be read");
      Assert.AreEqual("this window", Name("", "", "A drawing"));
      Assert.AreEqual("File Explorer", Name("", "explorer.exe", "Pictures"));
      Assert.AreEqual("Recipes", Name("", "ApplicationFrameHost.exe", "Recipes"));
      Assert.AreEqual("this app", Name("", "ApplicationFrameHost.exe", ""));
      Assert.AreEqual("this app", Name("", "ApplicationFrameHost.exe", new string('a', 61)), "a paragraph is no name");
    }
  }
}
