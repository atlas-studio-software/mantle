using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Mantle.UiTests.Files;
using Mantle.UiTests.ScreenRec;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Switcher;

/// <summary>Mantle's own app windows are windows like any app's: on the bar and in the switcher's list, while Mantle's bar and
/// panels are in neither.</summary>
[TestClass]
public class OwnWindowsListTests
{
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);

    /// A test run keeps its windows out of every list (WS_EX_TOOLWINDOW), so as not to be in the way of whoever is at the PC.
    /// This gives a window back the style it has in a real run.
    static void AsInARealRun(IntPtr h)
    {
        const int exStyle = -20; const long tool = 0x80;
        SetWindowLongPtrW(h, exStyle, new IntPtr(GetWindowLongPtrW(h, exStyle).ToInt64() & ~tool));
        Assert.AreEqual(0L, GetWindowLongPtrW(h, exStyle).ToInt64() & tool, "the window kept its tool-window style");
    }

    /// <summary>A second helper, passive, told Mantle's pid as the app tells its own: it answers with the same two lists the bar and
    /// the switcher are given.</summary>
    sealed class Helper : IDisposable
    {
        readonly Process _p;
        readonly BlockingCollection<string> _lines = new();
        int _id;

        public Helper(int mantle)
        {
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(BuiltSidecar.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
            psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + mantle);
            _p = Host.Track(Process.Start(psi)!);
            _p.OutputDataReceived += (_, e) => { if (e.Data != null) _lines.Add(e.Data); };
            _p.ErrorDataReceived += (_, _) => { };
            _p.BeginOutputReadLine(); _p.BeginErrorReadLine();
            if (Line(20000, o => o.TryGetProperty("ev", out var v) && v.GetString() == "ready") == null) { Dispose(); Assert.Fail("the helper did not start in 20 s"); }
        }

        JsonElement? Line(int ms, Func<JsonElement, bool> want)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
                if (_lines.TryTake(out string? l, 100) && l.StartsWith('{')) { var o = JsonDocument.Parse(l).RootElement; if (want(o)) return o; }
            return null;
        }

        JsonElement Ask(object args)
        {
            _p.StandardInput.WriteLine(JsonSerializer.Serialize(args)); _p.StandardInput.Flush();
            var r = Line(20000, o => !o.TryGetProperty("ev", out _) && o.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == _id)
                ?? throw new AssertFailedException("the helper gave no answer in 20 s");
            Assert.IsTrue(r.GetProperty("ok").GetBoolean(), r.ToString());
            return r.GetProperty("result");
        }

        static Dictionary<string, string> Rows(JsonElement list) => list.EnumerateArray().ToDictionary(w => w.GetProperty("hwnd").ToString(), w => w.GetProperty("title").GetString() ?? "");
        /// hwnd -> title, what the bar is given
        public Dictionary<string, string> Bar() => Rows(Ask(new { id = ++_id, cmd = "windows" }));
        /// hwnd -> title, what Alt+Tab and Task View are given
        public Dictionary<string, string> AltTab() => Rows(Ask(new { id = ++_id, cmd = "hotkey", op = "list" }).GetProperty("list"));
        public void Dispose() => Host.Kill(_p);
    }

    /// SWI-036, BAR-291, SETM-003
    [TestMethod]
    public void Files_and_Settings_are_on_the_bar_and_in_alt_tab_and_files_comes_back_from_the_bar()
    {
        using var r = new FilesRun("ownwin");
        r.Second("--test-chord=Win+I");
        object? found = null;
        Host.Until(() => (found = Win32.WindowsOf(r.App.Proc.Id, "Mantle Settings").Select(x => (object)x).FirstOrDefault()) != null, 15000);
        Assert.IsNotNull(found, "no \"Mantle Settings\" window after Win+I");
        var settings = (IntPtr)found!;
        AsInARealRun(r.Hwnd); AsInARealRun(settings);

        // --- the two lists ---
        using var helper = new Helper(r.App.Proc.Id);
        string files = r.Hwnd.ToInt64().ToString(), sets = settings.ToInt64().ToString();
        foreach (var (what, list) in new[] { ("the bar's list", helper.Bar()), ("the switcher's list", helper.AltTab()) })
        {
            string all = string.Join(" | ", list.Values);
            Assert.AreEqual(FilesRun.Title, list.GetValueOrDefault(files), what + " has no Mantle Files: " + all);
            Assert.AreEqual("Mantle Settings", list.GetValueOrDefault(sets), what + " has no Mantle Settings: " + all);
            // nothing else of Mantle's is a window to switch to: the bar, its pop-ups, a panel that is kept ready
            var own = Win32.WindowsOf(r.App.Proc.Id, hidden: true).Select(h => h.ToInt64().ToString()).Where(h => h != files && h != sets);
            var extra = own.Where(list.ContainsKey).Select(h => list[h]).ToList();
            Assert.AreEqual(0, extra.Count, what + " also has Mantle's own: " + string.Join(" | ", extra));
        }

        // --- the bar itself ---
        AutomationElement? Btn(string title) => Host.AppButtons(r.App.Window).FirstOrDefault(b => FilesRun.NameOf(b).Contains(title));
        string Names() => string.Join(" | ", Host.AppButtons(r.App.Window).Select(FilesRun.NameOf));
        Assert.IsTrue(Host.Until(() => Btn(FilesRun.Title) != null && Btn("Mantle Settings") != null, 15000), "the bar's apps: " + Names());
        Assert.AreNotEqual(Btn(FilesRun.Title)!.Properties.AutomationId.ValueOrDefault, Btn("Mantle Settings")!.Properties.AutomationId.ValueOrDefault, "one button for both");
        Host.Screenshot("ownwin-on-the-bar");

        void Click(string title)
        {
            AutomationElement? e = null;
            Host.Until(() => { var a = Btn(title)?.BoundingRectangle; Thread.Sleep(1200); e = Btn(title); return e != null && e.BoundingRectangle == a; }, 10000, 0);
            Assert.IsNotNull(e, title + "'s button is gone; the bar's apps: " + Names());
            var b = e!.BoundingRectangle;
            Mouse.Click(new Point(b.X + b.Width / 2, b.Y + b.Height / 2));
            Thread.Sleep(400);
        }
        bool InFront(IntPtr h) => !Win32.IsIconic(h) && Win32.GetForegroundWindow() == h;

        // --- Files, minimised by its own button, stays in both lists and comes back from the bar ---
        r.El("files-min").AsButton().Invoke();
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(r.Hwnd), 5000), "Files' own button did not minimise it");
        Assert.IsTrue(helper.Bar().ContainsKey(files), "minimised, Files is off the bar's list");
        Assert.IsTrue(helper.AltTab().ContainsKey(files), "minimised, Files is off the switcher's list");
        Click(FilesRun.Title);
        Assert.IsTrue(Host.Until(() => InFront(r.Hwnd), 5000), "the bar's button did not bring Files back; in front: " + Win32.Title(Win32.GetForegroundWindow()));

        // --- Settings, closed (Mantle may keep the window ready, hidden), is in neither ---
        Win32.PostMessageW(settings, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        Assert.IsTrue(Host.Until(() => !helper.Bar().ContainsKey(sets) && !helper.AltTab().ContainsKey(sets), 10000, 300), "closed, Mantle Settings is still listed");
        Assert.IsTrue(Host.Until(() => Btn("Mantle Settings") == null, 10000), "closed, Mantle Settings is still on the bar: " + Names());
        Assert.IsNotNull(Btn(FilesRun.Title), "Mantle Files left the bar with it: " + Names());
    }
}
