// WindowTopRulesTests.cs - which windows "Keep on top" refuses, in which words, and what it answers about a window. The windows are
// made-up facts; the only real one is the
// screen's own desktop window, which is read and never changed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class WindowTopRulesTests {
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Type Top = typeof(Mantle.Json).Assembly.GetType("Mantle.WindowTop", true);

    /// A window that may be pinned, with the named facts changed.
    static object Facts(params (string Field, object Value)[] with) {
      Type t = Top.GetNestedType("Facts", Any);
      object f = Activator.CreateInstance(t, true);
      foreach (var (k, v) in new (string, object)[] { ("Hwnd", new IntPtr(77)), ("Pid", 5), ("AppPid", 6), ("Exe", "editor.exe"), ("Name", "Editor"),
        ("Cls", "EditorWindow"), ("Visible", true) }.Concat(with)) t.GetField(k, Any).SetValue(f, v);
      return f;
    }
    static string Refusal(params (string, object)[] with) => (string)Top.GetMethod("Refusal", Any).Invoke(null, new[] { Facts(with) });

    [TestMethod]
    public void A_window_that_cannot_be_kept_on_top_says_why_ONTOP_013_015_016_017() {
      Assert.IsNull(Refusal());
      Assert.IsNull(Refusal(("Minimized", true)), "a minimised window is still showing");
      Assert.AreEqual("that is one of Mantle's own windows", Refusal(("Self", true)));
      Assert.AreEqual("that is part of Windows' desktop, taskbar or Start, which Mantle leaves where Windows puts it", Refusal(("Shell", true)));
      Assert.AreEqual("Editor is not showing (hidden, or on another desktop)", Refusal(("Visible", false)));
      Assert.AreEqual("Editor is not showing (hidden, or on another desktop)", Refusal(("Cloaked", true)));
      Assert.AreEqual("Editor is not responding, so Windows cannot move it right now", Refusal(("Hung", true)));
      Assert.AreEqual("Editor runs as administrator, so Windows doesn't let Mantle keep it on top", Refusal(("Elevation", 1)));
      Assert.IsNull(Refusal(("Elevation", -1)), "a token that cannot be read is not a refusal");
    }

    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

    [TestMethod]
    public void The_desktop_and_a_window_of_Mantles_own_process_are_known_for_what_they_are_ONTOP_013_014() {
      IntPtr desk = GetDesktopWindow();
      GetWindowThreadProcessId(desk, out int pid);
      Assert.AreNotEqual(0, pid);
      string Ask() {
        Assert.IsNull(InProcess.Run("ontop.info", new Dictionary<string, object> { ["hwnd"] = desk.ToInt64().ToString() }, out object r));
        return (string)((IDictionary)r)["refuse"];
      }
      FieldInfo parent = typeof(Mantle.Json).Assembly.GetType("Mantle.Program", true).GetField("ParentPid", Any);
      object was = parent.GetValue(null);
      try {
        parent.SetValue(null, 0);
        StringAssert.StartsWith(Ask(), "that is part of Windows' desktop, taskbar or Start");
        parent.SetValue(null, pid);   // as if Mantle itself owned it
        Assert.AreEqual("that is one of Mantle's own windows", Ask());
      } finally { parent.SetValue(null, was); }
    }

    [TestMethod]
    public void The_parts_of_Windows_it_leaves_alone_ONTOP_014() {
      CollectionAssert.AreEquivalent(new[] { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow", "Windows.UI.Core.CoreWindow", "ForegroundStaging",
        "MultitaskingViewFrame", "TaskListThumbnailWnd" }, (string[])Top.GetField("ShellClasses", Any).GetValue(null));
      CollectionAssert.AreEquivalent(new[] { "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe",
        "ShellHost.exe", "LockApp.exe", "TextInputHost.exe" }, (string[])Top.GetField("ShellExes", Any).GetValue(null));
    }

    [TestMethod]
    public void An_app_whose_file_says_no_name_is_called_by_its_file_ONTOP_012() {
      string Name(string exe) => (string)Top.GetMethod("ExeName", Any).Invoke(null, new object[] { exe });
      Assert.AreEqual("made-up-app", Name(@"Z:\nowhere\made-up-app.exe"));
      Assert.AreEqual("", Name(""));
    }

    [TestMethod]
    public void What_it_answers_about_a_window_and_a_wrong_question_ONTOP_049() {
      var o = (IDictionary)Top.GetMethod("Obj", Any).Invoke(null, new[] { Facts(("Topmost", true), ("Cloaked", true), ("Elevation", -1), ("Refuse", "why")) });
      CollectionAssert.AreEquivalent(new[] { "hwnd", "pid", "appPid", "exe", "name", "cls", "topmost", "visible", "minimized", "self", "shell",
        "hung", "fixture", "elevated", "refuse" }, o.Keys.Cast<string>().ToArray());
      Assert.AreEqual("77", o["hwnd"]); Assert.AreEqual(5, o["pid"]); Assert.AreEqual(6, o["appPid"]);
      Assert.AreEqual(true, o["topmost"]); Assert.AreEqual("why", o["refuse"]);
      Assert.AreEqual(false, o["visible"], "a window on another desktop is not showing");
      Assert.IsNull(o["elevated"], "not known is not a no");

      Assert.AreEqual("ontop.check needs hwnds: [{hwnd, pid}]", InProcess.Run("ontop.check", null, out _));
      Assert.AreEqual("that window has closed", InProcess.Run("ontop.set", new Dictionary<string, object> { ["hwnd"] = "0", ["on"] = true }, out _));
      Assert.AreEqual("that window has closed", InProcess.Run("ontop.info", new Dictionary<string, object> { ["hwnd"] = "0" }, out _));
    }
  }
}
