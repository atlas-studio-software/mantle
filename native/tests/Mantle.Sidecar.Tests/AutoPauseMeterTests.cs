using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests
{
    /// The sound meter behind Spotify auto-pause (AUTO-033, 035..037, 039): the shape of its answer, the parent chain over a
    /// made-up process list, a reading that is too old, the thread's manners and its sleep. A runner has no sound device, so
    /// the peaks themselves (034, 038) are not shown here. Nothing is played and nothing is changed.
    [TestClass]
    public class AutoPauseMeterTests
    {
        static readonly Type Meter = typeof(Mantle.Json).Assembly.GetType("Mantle.AutoPauseMeter", true);
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        static object Field(string name) { return Meter.GetField(name, Any).GetValue(null); }
        static T Under<T>(Func<T> read) { lock (Field("_gate")) return read(); }
        static long Now() { return ((Stopwatch)Field("_clock")).ElapsedMilliseconds; }

        static IDictionary Peaks(int everyMs)
        {
            object result;                                                                            // a number off the wire is a double
            string error = InProcess.Run("autopause.peaks", new Dictionary<string, object> { { "everyMs", (double)everyMs } }, out result);
            Assert.IsNull(error);
            return (IDictionary)result;
        }
        static bool Within(int ms, Func<bool> done)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (done()) return true; Thread.Sleep(20); }
            return done();
        }
        static string[] Keys(IDictionary d) { return d.Keys.Cast<string>().OrderBy(k => k, StringComparer.Ordinal).ToArray(); }

        [TestMethod]
        public void The_first_ask_warms_up_and_the_next_carries_every_field()
        {
            Assert.IsTrue(Within(8000, () => Under(() => Field("_thread") == null || (bool)Field("_idle") && Field("_last") == null)), "the meter still runs");
            var first = Peaks(100);
            Assert.AreEqual(true, first["warming"]);
            Assert.AreEqual(-1L, Convert.ToInt64(first["ageMs"]));
            IDictionary next = null;
            Assert.IsTrue(Within(10000, () => { next = Peaks(100); return !(bool)next["warming"]; }), "no reading came");
            foreach (var d in new[] { first, next })
                CollectionAssert.AreEqual(new[] { "ageMs", "devices", "ok", "readMs", "reason", "sessions", "warming" }, Keys(d));
            if (!(bool)next["ok"]) StringAssert.StartsWith((string)next["reason"], "the apps' sound levels could not be read (");
            Assert.IsTrue(Convert.ToInt64(next["ageMs"]) >= 0 && Convert.ToInt64(next["readMs"]) >= 0);
            foreach (IDictionary s in (IEnumerable)next["sessions"])                       // a runner may have none
                foreach (var key in new[] { "pid", "sys", "active", "peak", "chain" }) Assert.IsTrue(s.Contains(key), key);
        }

        // ---- the parent chain

        static List<object> Chain(uint pid, params uint[][] pidThenParent)
        {
            var proc = Meter.GetNestedType("Proc", Any);
            var map = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(uint), proc));
            foreach (var row in pidThenParent)
            {
                var p = Activator.CreateInstance(proc, true);
                proc.GetField("Exe", Any).SetValue(p, "p" + (row[0] - Base) + ".exe");
                proc.GetField("Parent", Any).SetValue(p, row[1]);
                map.Add(row[0], p);
            }
            return (List<object>)Meter.GetMethod("Chain", Any).Invoke(null, new object[] { pid, map });
        }
        const uint Base = 0x70000000;     // pids no real process has, so no real one is opened
        static uint P(uint n) { return Base + n; }
        static string Exes(List<object> chain) { return string.Join(",", chain.Cast<IDictionary>().Select(c => (string)c["exe"])); }

        [TestMethod]
        public void A_chain_climbs_to_the_top_app_and_never_goes_round()
        {
            Assert.AreEqual("p3.exe,p2.exe,p1.exe", Exes(Chain(P(3), new[] { P(3), P(2) }, new[] { P(2), P(1) }, new[] { P(1), 4u })));
            Assert.AreEqual("p2.exe", Exes(Chain(P(2), new[] { P(2), P(9) })));                       // its parent has gone
            Assert.AreEqual("p1.exe,p2.exe", Exes(Chain(P(1), new[] { P(1), P(2) }, new[] { P(2), P(1) })));   // a recycled pid
            Assert.AreEqual("p1.exe", Exes(Chain(P(1), new[] { P(1), P(1) })));
            Assert.AreEqual("", Exes(Chain(4)));
            var deep = Enumerable.Range(1, 40).Select(i => new[] { P((uint)i), P((uint)i + 1) }).ToArray();
            Assert.AreEqual((int)Meter.GetField("MaxHops", Any).GetRawConstantValue() + 1, Chain(P(1), deep).Count);
            var one = (IDictionary)Chain(P(1), new[] { P(1), 0u })[0];
            CollectionAssert.AreEqual(new[] { "exe", "pid", "pkg" }, Keys(one));
            Assert.AreEqual((long)P(1), Convert.ToInt64(one["pid"]));
            Assert.IsNull(one["pkg"]);                                                                // no Store package
        }

        // ---- an old reading

        [TestMethod]
        public void A_reading_answers_at_once_and_one_older_than_four_rounds_says_warming()
        {
            Peaks(100);
            Assert.IsTrue(Within(8000, () => Under(() => (bool)Field("_idle"))), "the meter did not fall asleep");
            var reading = Meter.GetNestedType("Reading", Any);
            Func<long, int, IDictionary> ask = (age, every) =>
            {
                var r = Activator.CreateInstance(reading, true);
                reading.GetField("Ok", Any).SetValue(r, true);
                reading.GetField("Devices", Any).SetValue(r, 7);
                reading.GetField("Sessions", Any).SetValue(r, new List<object>());
                reading.GetField("At", Any).SetValue(r, Now() - age);
                lock (Field("_gate"))
                {
                    Meter.GetField("_last", Any).SetValue(null, r);
                    return Peaks(every);                                                              // the gate is re-entrant: the meter cannot put its own reading between
                }
            };
            var fresh = ask(1000, 100);
            Assert.AreEqual(false, fresh["warming"]);
            Assert.AreEqual(7, Convert.ToInt32(fresh["devices"]));
            Assert.IsTrue(Convert.ToInt64(fresh["ageMs"]) >= 1000);
            var old = ask(1800, 100);                                                                 // the floor is 1.5 s
            Assert.AreEqual(true, old["warming"]);
            Assert.AreEqual(0, ((IEnumerable)old["sessions"]).Cast<object>().Count());
            Assert.AreEqual(false, ask(5000, 2000)["warming"]);                                       // four slow rounds are 8 s
            Assert.AreEqual(true, ask(9000, 2000)["warming"]);
            Peaks(100);                                                                               // slow rounds keep the meter awake for 8 s: the next test waits for it to sleep
        }

        // ---- the thread

        [TestMethod]
        public void The_meter_is_one_quiet_thread_that_sleeps_when_nobody_asks()
        {
            Peaks(100);
            var thread = (Thread)Under(() => Field("_thread"));
            Assert.AreEqual("mantle-autopause-meter", thread.Name);
            Assert.AreEqual(ThreadPriority.BelowNormal, thread.Priority);
            Assert.AreEqual(ApartmentState.MTA, thread.GetApartmentState());
            Assert.IsTrue(thread.IsBackground);
            Assert.IsTrue(Within(3000, () => Under(() => !(bool)Field("_idle"))), "it did not start");
            var sw = Stopwatch.StartNew();
            Assert.IsTrue(Within(10000, () => Under(() => (bool)Field("_idle"))), "it never slept");
            Assert.IsTrue(sw.ElapsedMilliseconds >= 1000, "it slept while somebody was still asking");
            Assert.IsNull(Under(() => Field("_last")));                                               // nothing old is kept
            Assert.IsTrue(Within(1000, () => (thread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0));
            Assert.AreEqual(true, Peaks(100)["warming"]);
            Assert.IsTrue(Within(5000, () => Under(() => !(bool)Field("_idle") && Field("_last") != null)), "asking again did not wake it");
            Assert.AreSame(thread, Under(() => Field("_thread")));                                    // still the one thread
        }

        [TestMethod]
        public void Asking_for_the_sound_never_waits_for_the_meter()
        {
            Peaks(100);
            var slowest = 0L;
            for (int i = 0; i < 40; i++)
            {
                var sw = Stopwatch.StartNew();
                Peaks(100);
                slowest = Math.Max(slowest, sw.ElapsedMilliseconds);
                Thread.Sleep(25);                                                                     // a second of rounds, some during a read
            }
            Assert.IsTrue(slowest < 150, "the slowest ask took " + slowest + " ms");
        }
    }
}
