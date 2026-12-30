// LayoutsRulesTests.cs (lane n-prove-snap) - what sidecar/Layouts.cs refuses, and in which words. Every `layouts.place` here
// ends before a display is read or a window is asked for anything: a made-up handle, or the desktop window's handle with a
// state or a frame that makes no sense. Nothing can be moved. Parity rows: SNAP-143, 161.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests.Layouts {
  [TestClass]
  public class LayoutsRulesTests {
    const long NoWindow = 0x7FFFFFF2;
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

    static string Refused(long hwnd, string args) {
      var a = (JsonObject)JsonNode.Parse(args);
      a["hwnd"] = hwnd;
      object result;
      string err = InProcess.Run("layouts.place", (Dictionary<string, object>)Mantle.Json.Parse(a.ToJsonString()), out result);
      Assert.IsNull(result, "layouts.place answered instead of refusing");
      return err;
    }

    [TestMethod]
    public void A_window_that_is_gone_is_said_to_have_closed() =>
      Assert.AreEqual("that window has closed", Refused(NoWindow, "{\"state\":\"normal\",\"frame\":{\"x\":0,\"y\":0,\"w\":400,\"h\":300}}"));

    [TestMethod]
    public void A_state_that_is_none_is_refused_before_the_window_is_touched() =>
      Assert.AreEqual("layouts.place state must be 'normal', 'max' or 'min'", Refused(GetDesktopWindow().ToInt64(), "{\"state\":\"wide\",\"frame\":{\"x\":0,\"y\":0,\"w\":400,\"h\":300}}"));

    [DataTestMethod]
    [DataRow("{\"state\":\"normal\"}")]
    [DataRow("{\"state\":\"normal\",\"frame\":[0,0,400,300]}")]
    [DataRow("{\"state\":\"normal\",\"frame\":{\"x\":0,\"y\":0,\"w\":400}}")]
    [DataRow("{\"state\":\"normal\",\"frame\":{\"x\":\"0\",\"y\":0,\"w\":400,\"h\":300}}")]
    [DataRow("{\"state\":\"normal\",\"frame\":{\"x\":0,\"y\":0,\"w\":0,\"h\":300}}")]
    [DataRow("{\"state\":\"max\",\"frame\":{\"x\":0,\"y\":0,\"w\":400,\"h\":32001}}")]
    public void A_frame_that_is_none_is_refused_before_the_window_is_touched(string args) =>
      Assert.AreEqual("layouts.place needs frame {x, y, w, h} in physical pixels", Refused(GetDesktopWindow().ToInt64(), args));

    // ------------------------------------------------------------ the windows it leaves alone (made-up windows)

    static readonly Type L = typeof(Mantle.Json).Assembly.GetType("Mantle.Layouts", true);
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    static object Win(string name, params (string Field, object Value)[] set) {
      Type t = L.GetNestedType("Win", BindingFlags.NonPublic);
      object w = Activator.CreateInstance(t, true);
      t.GetField("Name", Any).SetValue(w, name);
      foreach (var (f, v) in set) t.GetField(f, Any).SetValue(w, v);
      return w;
    }

    static string Said(string rule, object win) => (string)L.GetMethod(rule, Any).Invoke(null, new[] { win });

    [TestMethod]
    public void Mantles_own_and_Windows_own_windows_and_a_hung_or_administrator_one_are_left_alone_in_plain_words() {
      Assert.IsNull(Said("Refusal", Win("Notes")));
      Assert.AreEqual("that is one of Mantle's own windows", Said("Refusal", Win("Mantle", ("Self", true))));
      Assert.AreEqual("that is part of Windows' desktop, taskbar or Start, which Mantle leaves where Windows puts it", Said("Refusal", Win("Explorer", ("Shell", true))));
      Assert.AreEqual("Notes is not responding, so it was left where it is", Said("Refusal", Win("Notes", ("Hung", true))));
      Assert.AreEqual("Notes runs as administrator, so Windows doesn't let Mantle move it", Said("Refusal", Win("Notes", ("Elevation", 1))));
    }

    [TestMethod]
    public void A_minimized_window_counts_as_minimized_even_when_it_was_maximized() {
      Assert.AreEqual("normal", Said("StateOf", Win("Notes")));
      Assert.AreEqual("max", Said("StateOf", Win("Notes", ("Max", true))));
      Assert.AreEqual("min", Said("StateOf", Win("Notes", ("Min", true), ("Max", true))));
    }
  }
}
