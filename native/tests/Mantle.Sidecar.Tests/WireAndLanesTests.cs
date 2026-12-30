// WireAndLanesTests.cs - the helper program as a platform: how a request line is read, answered, given to a lane, refused, merged or
// let go, and the recovery note. The program's own code is called in this process with its output on a tape; passive is always on, so
// nothing here can touch the shell. The lanes are given their own `exec` where a test has to hold one still (a gate, never a sleep).
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class WireAndLanesTests {
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
    static readonly Type Prog = typeof(Mantle.Json).Assembly.GetType("Mantle.Program", true);
    static readonly FieldInfo Out = Prog.GetField("_out", Hidden);
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

    sealed class Tape : MemoryStream {
      readonly StringBuilder _text = new StringBuilder();
      public override void Write(byte[] b, int at, int n) { lock (_text) _text.Append(Encoding.UTF8.GetString(b, at, n)); }
      public override void Write(ReadOnlySpan<byte> b) { lock (_text) _text.Append(Encoding.UTF8.GetString(b)); }
      public string All { get { lock (_text) return _text.ToString(); } }
    }

    Tape _said; object _was; ManualResetEventSlim _gate;

    [TestInitialize]
    public void Quiet() {
      object _;
      InProcess.Run("ping", null, out _);   // sets Passive
      Assert.IsNotNull(Out, "Mantle.Program._out is gone");
      _was = Out.GetValue(null);
      _said = new Tape();
      Out.SetValue(null, new StreamWriter(_said, new UTF8Encoding(false)) { AutoFlush = true });
      _gate = new ManualResetEventSlim(false);
    }

    [TestCleanup]
    public void Back() {
      _gate.Set();
      ((IDictionary)typeof(Lanes).GetField("_workers", Hidden).GetValue(null)).Clear();
      Lanes.UiQueued = 0; Lanes.ResetHeld();
      ShellState.Configure(null);
      Out.SetValue(null, _was);
    }

    // ---- small helpers

    static object Call(string name, params object[] args) {
      var m = Prog.GetMethod(name, Hidden);
      Assert.IsNotNull(m, "Mantle.Program." + name + " is gone");
      return m.Invoke(null, args);
    }
    static void Line(string json, long? at = null) { Call("Route", json, at ?? Stopwatch.GetTimestamp()); }

    /// One request run where it stands (what a lane does with it), its answer read back from the tape.
    JsonElement Ask(string json) {
      var req = (Dictionary<string, object>)Mantle.Json.Parse(json);
      var r = new Request { Cmd = (string)req["cmd"], Req = req, Lane = Lanes.Slow };
      object id; req.TryGetValue("id", out id);
      r.Waiters.Add(new Waiter { Id = id, ArrivedTs = Stopwatch.GetTimestamp() });
      int before = Lines().Count;
      Call("ExecuteCore", r);
      return Lines().Skip(before).Single(l => l.TryGetProperty("id", out _));
    }
    List<JsonElement> Lines() {
      return _said.All.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
    }
    JsonElement? Answer(int id) {
      foreach (var l in Lines()) if (l.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id) return l;
      return null;
    }
    static void Until(Func<bool> f, string why) { Assert.IsTrue(SpinWait.SpinUntil(f, 10000), why); }
    static string Err(JsonElement? a) { Assert.IsFalse(a.Value.GetProperty("ok").GetBoolean(), a.Value.GetRawText()); return a.Value.GetProperty("error").GetString(); }

    /// The lanes, with `held` standing still at the gate and every other lane doing its real work.
    void StartLanes(string held, ConcurrentQueue<Request> ran = null) {
      var exec = (Action<Request>)Delegate.CreateDelegate(typeof(Action<Request>), Prog.GetMethod("Execute", Hidden));
      Lanes.Start(r => { if (r.Lane == held) _gate.Wait(20000); ran?.Enqueue(r); exec(r); });
    }

    // ---- lines

    [TestMethod]
    public void Lines_from_many_threads_never_mix_and_each_is_one_whole_message() {
      var ts = Enumerable.Range(0, 8).Select(n => new Thread(() => {
        for (int k = 0; k < 200; k++) Call("Emit", Mantle.Json.Obj("ev", "t", "n", n, "k", k, "pad", new string('x', 300)));
      })).ToList();
      ts.ForEach(t => t.Start()); ts.ForEach(t => t.Join());
      string all = _said.All;
      Assert.AreEqual('{', all[0], "something stands before the first message");
      Assert.IsFalse(all.Contains('\r'), "lines end in more than a line feed");
      Assert.AreEqual(1600, Lines().Select(l => l.GetProperty("n").GetInt32() * 1000 + l.GetProperty("k").GetInt32()).Distinct().Count());
    }

    [TestMethod]
    public void A_line_that_is_not_a_request_is_still_answered_in_words() {
      Line("{\"id\":1,\"cmd\":"); Line("[1,2]"); Line("{\"id\":1} {\"id\":2}"); Line("{\"id\":+1}"); Line("{\"id\":1,\"s\":\"\\u12\"}");
      Line(string.Concat(Enumerable.Repeat("[", 200000)));
      Line("{\"id\":\"a7\"}");
      var said = Lines();
      Assert.AreEqual(7, said.Count, _said.All.Substring(0, Math.Min(600, _said.All.Length)));
      foreach (var l in said.Take(6)) {
        Assert.AreEqual(JsonValueKind.Null, l.GetProperty("id").ValueKind);
        StringAssert.StartsWith(Err(l), "bad request: ");
      }
      Assert.AreEqual("bad request: expected one JSON object per line", Err(said[1]));
      StringAssert.Contains(Err(said[5]), "too deeply nested");
      Assert.AreEqual("a7", said[6].GetProperty("id").GetString());
      Assert.AreEqual("bad request: no cmd field", Err(said[6]));
      Assert.AreEqual("unknown command: no-such-thing", Err(Ask("{\"id\":3,\"cmd\":\"no-such-thing\"}")));
    }

    [TestMethod]
    public void A_line_over_16_MB_is_dropped_and_the_next_one_is_read() {
      const int cap = 16 * 1024 * 1024;
      var bytes = new byte[cap + 1 + 1 + 5 + 2 + 4];
      Array.Fill(bytes, (byte)'x', 0, cap + 1);
      Encoding.ASCII.GetBytes("\nnext1\r\nlast").CopyTo(bytes, cap + 1);
      using var r = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false));
      var m = Prog.GetMethod("ReadLineCapped", Hidden);
      var read = new List<string>();
      var args = new object[] { r, new StringBuilder(), false };
      string line;
      while ((line = (string)m.Invoke(null, args)) != null) read.Add(((bool)args[2] ? "over:" : "") + line);
      CollectionAssert.AreEqual(new[] { "over:", "next1", "last" }, read);
    }

    [TestMethod]
    public void Answers_keep_the_id_and_whole_numbers_and_what_cannot_be_written_is_said() {
      var a = Ask("{\"id\":3,\"cmd\":\"selftest\",\"op\":\"echo\",\"value\":\"half \\ud83d done\",\"num\":\"NaN\"}");
      Assert.AreEqual("3", a.GetProperty("id").GetRawText());
      Assert.AreEqual(JsonValueKind.Null, a.GetProperty("result").GetProperty("num").ValueKind);
      StringAssert.Contains(a.GetRawText().ToLowerInvariant(), "half \\ud83d done", "half a character is not written as its own escape");
      Assert.AreEqual(JsonValueKind.Null, Ask("{\"id\":4,\"cmd\":\"selftest\",\"op\":\"echo\",\"num\":\"-Infinity\"}").GetProperty("result").GetProperty("num").ValueKind);
      Assert.AreEqual("x-1", Ask("{\"id\":\"x-1\",\"cmd\":\"selftest\",\"op\":\"echo\"}").GetProperty("id").GetString());
      StringAssert.StartsWith(Err(Ask("{\"id\":5,\"cmd\":\"selftest\",\"op\":\"unwritable\"}")), "the answer could not be written (");
    }

    [TestMethod]
    public void Numbers_are_kept_in_range_and_a_window_handle_is_whole() {
      var req = (Dictionary<string, object>)Mantle.Json.Parse("{\"big\":1e12,\"small\":-1e12,\"h\":\"9007199254740993\"}");
      Assert.AreEqual(int.MaxValue, Mantle.Json.GetInt(req, "big", 0));
      Assert.AreEqual(int.MinValue, Mantle.Json.GetInt(req, "small", 0));
      Assert.AreEqual(9007199254740993L, Mantle.Json.GetHwnd(req, "h").ToInt64(), "a handle past 2^53 lost its last digit");
    }

    [TestMethod]
    public void A_command_that_throws_is_an_answer_and_the_program_goes_on() {
      // a word where the test verb wants a number: double.Parse throws FormatException inside the command
      StringAssert.StartsWith(Err(Ask("{\"id\":1,\"cmd\":\"selftest\",\"op\":\"echo\",\"num\":\"seven\"}")), "bad request: ");
      // the program's own words come through as they are, any other exception with its kind
      var table = (IDictionary)typeof(FeatureTable).GetField("_cmds", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(Features.Table);
      var add = typeof(FeatureTable).GetMethod("Add");
      Type fn = add.GetParameters()[2].ParameterType;
      table["wiretest.throw"] = Delegate.CreateDelegate(fn, typeof(WireAndLanesTests).GetMethod(nameof(Throws), Hidden));
      try {
        string e = Err(Ask("{\"id\":2,\"cmd\":\"wiretest.throw\"}"));
        StringAssert.Contains(e, "failed: ApplicationException: made-up trouble");
      } finally { table.Remove("wiretest.throw"); }
      Assert.IsTrue(Ask("{\"id\":3,\"cmd\":\"selftest\",\"op\":\"echo\"}").GetProperty("ok").GetBoolean());
    }
    static string Throws(Dictionary<string, object> req, ref object result) { throw new ApplicationException("made-up trouble"); }

    [TestMethod]
    public void Ping_says_what_the_program_can_do_and_how_its_lanes_are() {
      StartLanes(null);
      var p = Ask("{\"id\":1,\"cmd\":\"ping\"}").GetProperty("result");
      Assert.AreEqual(Environment.ProcessId, p.GetProperty("pid").GetInt32());
      Assert.IsTrue(p.GetProperty("passive").GetBoolean());
      foreach (string k in new[] { "version", "dpiAware", "dpiMode", "selfHwnd", "caches", "watches" }) Assert.IsTrue(p.TryGetProperty(k, out _), "ping has no " + k);
      CollectionAssert.Contains(p.GetProperty("commands").EnumerateArray().Select(c => c.GetString()).ToList(), "quit");
      Assert.IsTrue(p.GetProperty("features").GetProperty("commands").GetArrayLength() > 50);
      CollectionAssert.AreEquivalent(new[] { "ui", "capture", "slow", "audio", "qs", "focus", "scan", "notif" },
        p.GetProperty("load").GetProperty("lanes").EnumerateArray().Select(l => l.GetProperty("name").GetString()).ToList());
    }

    // ---- what is refused

    [TestMethod]
    public void A_window_that_is_not_Mantles_is_left_alone() {
      long h = GetDesktopWindow().ToInt64();   // Windows' own
      foreach (string cmd in new[] { "glass", "corners", "region", "morph", "place", "raise", "traywatch" })
        Assert.AreEqual(cmd + ": window " + h + " is not one of Mantle's own windows, so it was left alone",
          Err(Ask("{\"id\":1,\"cmd\":\"" + cmd + "\",\"hwnd\":\"" + h + "\"}")));
    }

    [TestMethod]
    public void The_removed_forms_say_why_and_a_test_run_refuses_what_changes_the_shell() {
      StringAssert.Contains(Err(Ask("{\"id\":1,\"cmd\":\"taskbar\",\"show\":false}")), "SW_HIDE was removed on 2026-09-21 after it left the taskbar stuck");
      StringAssert.Contains(Err(Ask("{\"id\":1,\"cmd\":\"workarea\",\"bottom\":40}")), "setting the work area was removed on 2026-09-21; use appbar");
      foreach (string args in new[] { "focus\",\"hwnd\":\"0", "minimize\",\"hwnd\":\"0", "close\",\"hwnd\":\"0", "toggle\",\"hwnd\":\"0", "taskbar\",\"mode\":\"autohide", "taskbar\",\"restore\":true,\"x\":\"" })
        Assert.AreEqual("refused: sidecar is passive (test mode)", Err(Ask("{\"id\":1,\"cmd\":\"" + args + "\"}")), args);
      Assert.AreEqual("refused: sidecar is passive (test mode)", Err(Ask("{\"id\":1,\"cmd\":\"workarea\",\"reset\":true}")));
      Assert.IsTrue(Ask("{\"id\":1,\"cmd\":\"foreground\"}").GetProperty("ok").GetBoolean(), "a read was refused too");
      var passive = Prog.GetField("Passive", Hidden);
      passive.SetValue(null, false);
      try {   // only the two verbs that can do nothing but wait and echo
        StringAssert.Contains(Err(Ask("{\"id\":1,\"cmd\":\"sleep\",\"ms\":1}")), "only runs in --passive");
        StringAssert.Contains(Err(Ask("{\"id\":1,\"cmd\":\"selftest\",\"op\":\"echo\"}")), "only runs in --passive");
      } finally { passive.SetValue(null, true); }
    }

    [TestMethod]
    public void The_taskbar_decision_leaves_another_programs_shape_and_another_Mantles_hold_alone() {
      string Is(bool want, int kind, bool may) { return TaskbarHide.Decide(want, kind, may, out _); }
      Assert.AreEqual("apply", Is(true, TaskbarHide.KindNone, true));
      Assert.AreEqual("keep", Is(true, TaskbarHide.KindEmpty, true));
      Assert.AreEqual("yield", Is(true, TaskbarHide.KindShaped, true));
      Assert.AreEqual("release", Is(false, TaskbarHide.KindEmpty, true));
      Assert.AreEqual("leave", Is(false, TaskbarHide.KindEmpty, false));
      foreach (bool want in new[] { true, false }) Assert.AreEqual("leave", Is(want, TaskbarHide.KindGone, true));
      foreach (bool may in new[] { true, false }) foreach (int k in new[] { TaskbarHide.KindNone, TaskbarHide.KindShaped })
        Assert.IsFalse(Is(false, k, may) is "apply" or "release", "putting back touched a region that is not Mantle's");
    }

    // ---- lanes

    [TestMethod]
    public void Each_lane_is_its_own_background_thread_and_each_verb_goes_to_its_lane() {
      var seen = new ConcurrentDictionary<string, string>();
      Lanes.Start(r => { var t = Thread.CurrentThread; seen[r.Lane] = t.GetApartmentState() + " " + t.Priority + " " + t.IsBackground + " " + t.ManagedThreadId; });
      var lanes = new Dictionary<string, string> {
        { "capture", "STA AboveNormal" }, { "slow", "STA Normal" }, { "audio", "MTA AboveNormal" }, { "qs", "STA AboveNormal" },
        { "focus", "MTA AboveNormal" }, { "scan", "STA AboveNormal" }, { "notif", "STA Normal" } };
      foreach (string l in lanes.Keys) Line("{\"id\":1,\"cmd\":\"sleep\",\"lane\":\"" + l + "\"}");
      Until(() => seen.Count == 7, "a lane never ran: " + string.Join(",", seen.Keys));
      foreach (var l in lanes) StringAssert.StartsWith(seen[l.Key], l.Value + " True ", l.Key);
      Assert.AreEqual(7, seen.Values.Select(v => v.Split(' ')[3]).Distinct().Count(), "two lanes share a thread");

      _ = Features.Table;   // the feature files name their lanes as they register
      string For(string json) { var q = (Dictionary<string, object>)Mantle.Json.Parse(json); return Lanes.For((string)q["cmd"], q); }
      foreach (var v in new[] { ("wifi", "on\":true", "qs"), ("bluetooth", "on\":false", "qs"), ("brightness", "level\":40", "qs"), ("nightlight", "on\":true", "qs") }) {
        Assert.AreEqual("ui", For("{\"cmd\":\"" + v.Item1 + "\"}"), v.Item1 + " read");
        Assert.AreEqual(v.Item3, For("{\"cmd\":\"" + v.Item1 + "\",\"" + v.Item2 + "}"), v.Item1 + " switch");
      }
      foreach (var v in new[] { ("place", "ui"), ("backdrop", "capture"), ("icon", "slow"), ("volume", "audio"), ("focus", "focus"), ("notifications", "notif"), ("gamemode.scan", "scan") })
        Assert.AreEqual(v.Item2, For("{\"cmd\":\"" + v.Item1 + "\"}"), v.Item1);
    }

    [TestMethod]
    public void A_stuck_lane_holds_no_other_lane_up_and_what_waited_too_long_is_not_run() {
      var ran = new ConcurrentQueue<Request>();
      StartLanes("slow", ran);
      Line("{\"id\":1,\"cmd\":\"sleep\",\"lane\":\"slow\"}");
      Line("{\"id\":2,\"cmd\":\"sleep\",\"lane\":\"slow\",\"ttl\":30}", Stopwatch.GetTimestamp() - Stopwatch.Frequency);   // came a second ago
      int id = 10;
      foreach (string l in new[] { "capture", "audio", "qs", "focus", "scan", "notif" }) {
        int me = ++id;
        Line("{\"id\":" + me + ",\"cmd\":\"sleep\",\"lane\":\"" + l + "\"}");
        Until(() => Answer(me) != null, l + " waited for the stuck lane");
      }
      Assert.IsNull(Answer(1), "the stuck lane was not stuck, so this proves nothing");
      _gate.Set();
      Until(() => Answer(2) != null, "the late question never got an answer");
      Assert.IsTrue(Answer(1).Value.GetProperty("ok").GetBoolean());
      StringAssert.StartsWith(Err(Answer(2)), "expired: \"sleep\" waited ");
      Assert.AreEqual("expired", Answer(2).Value.GetProperty("reason").GetString());
    }

    [TestMethod]
    public void Putting_back_is_always_run_and_never_turned_away() {
      foreach (string undo in new[] { "quit\"", "edgeclip\",\"on\":false", "tbhide\",\"on\":false", "taskbar\",\"restore\":true", "appbar\",\"remove\":true", "hotkey\",\"winTap\":false",
          "hotkey\",\"altTab\":false", "hotkey\",\"winKeys\":false", "desktop\",\"detach\":true", "morph\",\"cancel\":true", "workarea\",\"reset\":true", "topbar.release\"",
          "topbar.watch\",\"on\":false", "topbar.stats\",\"on\":false", "topbar.guard\",\"on\":false" }) {
        var q = (Dictionary<string, object>)Mantle.Json.Parse("{\"cmd\":\"" + undo + "}");
        Assert.IsTrue(Lanes.IsExempt((string)q["cmd"], q), undo);
        q["on"] = true; q["winTap"] = q["altTab"] = q["winKeys"] = true;
        if (undo.EndsWith("\"on\":false") || undo.StartsWith("hotkey")) Assert.IsFalse(Lanes.IsExempt((string)q["cmd"], q), undo + " switched ON counts as an undo");
      }
      // a week late, and still run: its own words come back, not "expired"
      var r = new Request { Cmd = "workarea", Req = (Dictionary<string, object>)Mantle.Json.Parse("{\"cmd\":\"workarea\",\"reset\":true}"), Lane = Lanes.Ui, Exempt = true };
      r.Waiters.Add(new Waiter { Id = 1L, ArrivedTs = Stopwatch.GetTimestamp() - 100 * Stopwatch.Frequency, TtlMs = 5 });
      Call("ExecuteCore", r);
      Assert.AreEqual("refused: sidecar is passive (test mode)", Err(Answer(1)));
      // a full lane still takes it
      Lanes.Start(q => _gate.Wait(20000));
      var slow = Lanes.Worker(Lanes.Slow);
      while (slow.Post(new Request { Cmd = "x", Lane = Lanes.Slow })) { }
      Assert.IsTrue(slow.Post(new Request { Cmd = "undo", Lane = Lanes.Slow, Exempt = true }), "an undo was turned away by a full lane");
    }

    [TestMethod]
    public void The_1025th_waiting_question_is_told_the_lane_is_busy() {
      Lanes.Start(q => _gate.Wait(20000));
      int refused = Lanes.Refused;
      Line("{\"id\":1,\"cmd\":\"sleep\",\"lane\":\"slow\"}");
      Until(() => Lanes.Worker(Lanes.Slow).Queued == 0, "the first question was not taken up");
      for (int i = 0; i < Lanes.MaxQueued; i++) Line("{\"id\":" + (100 + i) + ",\"cmd\":\"sleep\",\"lane\":\"slow\"}");
      Assert.AreEqual("", _said.All, "a question was turned away before the lane was full");
      Line("{\"id\":9000,\"cmd\":\"sleep\",\"lane\":\"slow\"}");
      Assert.AreEqual("busy: \"sleep\" was not queued because the slow lane already has 1024 requests waiting; try again in a moment", Err(Answer(9000)));
      Assert.AreEqual("busy", Answer(9000).Value.GetProperty("reason").GetString());
      Lanes.UiQueued = Lanes.MaxQueued;
      Line("{\"id\":9001,\"cmd\":\"foreground\"}");
      StringAssert.Contains(Err(Answer(9001)), "because the ui lane already has 1024 requests waiting");
      Assert.AreEqual(refused + 2, Lanes.Refused);
    }

    [TestMethod]
    public void The_same_question_waiting_twice_runs_once_with_the_newest_wish_and_answers_both() {
      var ran = new ConcurrentQueue<Request>();
      Lanes.Start(r => { _gate.Wait(20000); ran.Enqueue(r); });
      Line("{\"id\":1,\"cmd\":\"sleep\",\"lane\":\"audio\"}");
      Until(() => Lanes.Worker(Lanes.Audio).Queued == 0, "the first question was not taken up");
      Line("{\"id\":2,\"cmd\":\"volume\",\"level\":10}"); Line("{\"id\":3,\"cmd\":\"volume\",\"level\":20}"); Line("{\"id\":4,\"cmd\":\"volume\",\"level\":30}");
      Line("{\"id\":5,\"cmd\":\"volume\",\"muted\":true}");
      Line("{\"id\":6,\"cmd\":\"volume\",\"level\":40}");   // not past the mute: order is kept
      _gate.Set();
      Until(() => ran.Count == 4, "ran " + ran.Count);
      var got = ran.ToArray();
      Assert.AreEqual(30, Mantle.Json.GetInt(got[1].Req, "level", 0));
      CollectionAssert.AreEqual(new[] { 2.0, 3.0, 4.0 }, got[1].Waiters.Select(w => Convert.ToDouble(w.Id)).ToList());
      Assert.IsTrue(Mantle.Json.GetBool(got[2].Req, "muted", false));
      Assert.AreEqual(40, Mantle.Json.GetInt(got[3].Req, "level", 0));
      string Key(string json, out bool any) { var q = (Dictionary<string, object>)Mantle.Json.Parse(json); return Lanes.CoalesceKey((string)q["cmd"], q, out any); }
      Assert.AreEqual(Key("{\"cmd\":\"backdrop\",\"x\":1,\"y\":2,\"w\":3,\"h\":4}", out bool anywhere), Key("{\"cmd\":\"backdrop\",\"x\":1,\"y\":2,\"w\":3,\"h\":4}", out _));
      Assert.IsTrue(anywhere);
      Assert.AreNotEqual(Key("{\"cmd\":\"backdrop\",\"x\":1}", out _), Key("{\"cmd\":\"backdrop\",\"x\":2}", out _));
      Assert.AreNotEqual(Key("{\"cmd\":\"audio\",\"op\":\"session\",\"key\":\"a\",\"level\":1}", out _), Key("{\"cmd\":\"audio\",\"op\":\"session\",\"key\":\"b\",\"level\":1}", out _), "two apps' sliders were merged");
      foreach (string never in new[] { "{\"cmd\":\"launch\"}", "{\"cmd\":\"media\",\"op\":\"next\"}", "{\"cmd\":\"focus\"}" }) Assert.IsNull(Key(never, out _), never);
    }

    [TestMethod]
    public void A_long_hold_is_logged_once_in_ten_seconds_and_counted_every_time() {
      ((IDictionary)typeof(Lanes).GetField("_held", Hidden).GetValue(null)).Clear();
      Lanes.ResetHeld();
      Lanes.NoteHeld("slow", "icon", 499, 0); Lanes.NoteHeld("slow", "icon", 999, 0);
      Assert.AreEqual("", _said.All, "a hold under a second was logged");
      Lanes.NoteHeld("slow", "launch", 2500, 3); Lanes.NoteHeld("slow", "launch", 1700, 0); Lanes.NoteHeld("audio", "volume", 1000, 0);
      var said = Lines().Select(l => l.GetProperty("message").GetString()).ToList();
      Assert.AreEqual(2, said.Count, string.Join("\n", said));
      Assert.AreEqual("the slow lane was held 2500 ms by \"launch\" (3 request(s) waiting behind it)", said[0]);
      StringAssert.StartsWith(said[1], "the audio lane was held 1000 ms");
      Lanes.Start(q => { });
      var held = JsonDocument.Parse(Mantle.Json.Write(Lanes.Snapshot())).RootElement.GetProperty("lanes").EnumerateArray()
        .Single(l => l.GetProperty("name").GetString() == "slow").GetProperty("held");
      Assert.AreEqual(4, held.GetProperty("runs").GetInt32());
      Assert.AreEqual(2500, held.GetProperty("maxMs").GetInt32());
      Assert.AreEqual("launch", held.GetProperty("maxCmd").GetString());
      Assert.AreEqual(3, held.GetProperty("over500").GetInt32());
    }

    [TestMethod]
    public void A_slow_reading_is_never_waited_for_and_never_overwrites_a_newer_switch() {
      int reads = 0;
      var c = new Cached("wiretest", 0, () => { Interlocked.Increment(ref reads); _gate.Wait(20000); return Mantle.Json.Obj("on", false); });
      var sw = Stopwatch.StartNew();
      Assert.IsNull(c.Get(), "there was an answer before anything was read");
      for (int i = 0; i < 50; i++) c.Get();
      Assert.IsTrue(sw.ElapsedMilliseconds < 5000, "a reading was waited for");
      Until(() => reads == 1, "no reading was started");
      Assert.IsTrue(c.PendingMs() >= 0);
      c.Put(Mantle.Json.Obj("on", true));   // the switch, while the old reading is still on its way
      _gate.Set();
      var busy = typeof(Cached).GetField("_refreshing", BindingFlags.NonPublic | BindingFlags.Instance);
      Until(() => !(bool)busy.GetValue(c), "the old reading never landed");
      Assert.AreEqual(true, c.Peek()["on"], "an old reading wiped the switch");
      int gen = c.Gen();
      c.Put(Mantle.Json.Obj("on", false));
      Assert.IsFalse(c.Offer(gen, Mantle.Json.Obj("on", true)));
      var now = c.Get();
      Assert.IsTrue(now.Contains("ageMs") && now.Contains("stale"));
    }

    // ---- safety and elevation

    [TestMethod]
    public void The_recovery_note_is_whole_after_many_writers_and_says_what_was_there() {
      string dir = Path.Combine(Path.GetTempPath(), "mantle-wiretest-" + Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(dir);
      try {
        string note = Path.Combine(dir, "shell-state.json");
        ShellState.Configure(note);
        Assert.IsNull(ShellState.Write());
        int bad = 0, whole = 0; bool stop = false;
        // A write tries once to swap the note and once to copy over it (sidecar/State.cs#WriteLocked), then counts as failed. So the
        // reader shares the file for both and rests between reads: it is here to catch a half-written note, not to block the writers.
        var reader = new Thread(() => {
          while (!Volatile.Read(ref stop)) {
            try {
              using var f = new FileStream(note, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
              using var text = new StreamReader(f);
              using var read = JsonDocument.Parse(text.ReadToEnd());
              whole++;
            } catch (JsonException) { bad++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Thread.Sleep(1);
          }
        });
        reader.Start();
        var a = Ask("{\"id\":1,\"cmd\":\"selftest\",\"op\":\"stateRace\",\"threads\":8,\"writes\":25}");
        Volatile.Write(ref stop, true); reader.Join();
        Assert.AreEqual(0, a.GetProperty("result").GetProperty("errors").GetInt32(), a.GetRawText());
        Assert.AreEqual(0, bad, "a half-written note was read");
        Assert.IsTrue(whole > 0, "the note was never read while it was written, so this proved nothing");
        var n = JsonDocument.Parse(File.ReadAllText(note)).RootElement;
        Assert.AreEqual(Environment.ProcessId, n.GetProperty("pid").GetInt32());
        Assert.IsFalse(n.GetProperty("restored").GetBoolean());
        Assert.AreEqual(4, n.GetProperty("original").GetProperty("workarea").GetArrayLength());
        Assert.IsTrue(n.GetProperty("original").TryGetProperty("abmState", out _));
        Assert.AreEqual(0, n.GetProperty("changed").GetProperty("appbars").GetArrayLength());
        Assert.AreEqual(1, Directory.GetFiles(dir).Length, "a piece of a write was left beside the note: " + string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName)));
      } finally { ShellState.Configure(null); try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [TestMethod]
    public void A_second_sleep_while_the_first_is_on_its_way_never_reaches_Windows() {
      var first = Ask("{\"id\":1,\"cmd\":\"session\",\"action\":\"sleep\",\"simulate\":true}");
      if (!first.GetProperty("ok").GetBoolean() || !first.GetProperty("result").GetProperty("ok").GetBoolean())
        Assert.Inconclusive("this PC cannot sleep: " + first.GetRawText());
      Assert.IsFalse(first.GetProperty("result").TryGetProperty("already", out _), first.GetRawText());
      var second = Ask("{\"id\":2,\"cmd\":\"session\",\"action\":\"sleep\",\"simulate\":true}").GetProperty("result");
      Assert.IsTrue(second.GetProperty("already").GetBoolean(), second.GetRawText());
    }

    [TestMethod]
    public void Only_a_listed_administrator_action_with_its_own_arguments_is_ever_asked() {
      var list = Ask("{\"id\":1,\"cmd\":\"elevate.list\"}").GetProperty("result");
      Assert.AreEqual(0, list.GetProperty("problems").GetArrayLength(), list.GetRawText());
      Assert.IsTrue(list.GetProperty("actions").GetArrayLength() > 0);
      StringAssert.Contains(Err(Ask("{\"id\":2,\"cmd\":\"elevate.run\",\"action\":\"format.everything\",\"args\":{}}")), "is not an administrator action Mantle knows, so nothing was asked or run");
      Assert.AreEqual("\"path\" is not something this action takes", Elevate.OnlyKeys(new Dictionary<string, object> { { "name", "x" }, { "path", "y" } }, "name"));
      Assert.IsNull(Elevate.OnlyKeys(new Dictionary<string, object> { { "name", "x" } }, "name"));
      // the elevated copy reads only a request file of its own making, in its own folder
      var m = typeof(Elevate).GetMethod("RequestPathProblem", Hidden);
      Assert.IsNotNull(m, "Elevate.RequestPathProblem is gone");
      string Problem(string path) { return (string)m.Invoke(null, new object[] { path, @"X:\made-up\elevate", null }); }
      string good = new string('a', 32) + ".req.json";
      Assert.IsNull(Problem(@"X:\made-up\elevate\" + good));
      StringAssert.Contains(Problem(@"X:\made-up\elevate\..\other\" + good), "is not in Mantle's request folder");
      StringAssert.Contains(Problem(@"X:\made-up\elevate\notes.json"), "is not a request file name");
      StringAssert.Contains(Problem(""), "needs the request file's path");
    }

    [TestMethod]
    public void A_verb_is_registered_once_with_a_lane_that_exists() {
      var t = new FeatureTable();
      var fn = Delegate.CreateDelegate(typeof(FeatureTable).GetMethod("Add").GetParameters()[2].ParameterType, typeof(WireAndLanesTests).GetMethod(nameof(Throws), Hidden));
      string Add(string name, string lane) {
        try { typeof(FeatureTable).GetMethod("Add").Invoke(t, new object[] { name, lane, fn }); return null; }
        catch (TargetInvocationException e) { return e.InnerException.Message; }
      }
      Assert.IsNull(Add("wiretest.once", Lanes.Scan));
      Assert.AreEqual(Lanes.Scan, Lanes.For("wiretest.once", new Dictionary<string, object>()));
      StringAssert.Contains(Add("wiretest.once", Lanes.Ui), "is registered twice");
      StringAssert.Contains(Add("wiretest.lost", "fast"), "names an unknown lane");
      StringAssert.Contains(Add("wiretest", Lanes.Ui), "must be named feature.verb");
    }
  }
}
