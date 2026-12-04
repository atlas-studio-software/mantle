using System;
using System.IO;
using System.Threading;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;

// Mantle.LogHammer <file> <tag> <count> <go-file>
// Waits for <go-file> to exist (so several copies start together), then writes <count> lines through MantleLog and
// <count> lines through LastChance at the same time, from two threads, into <file>. Each line is
// "hammer <tag>m <i> x…" (MantleLog) or "hammer <tag>l <i> x…" (LastChance), with 10 + i % 50 x's.
// Exit 0 when every write was accepted, 3 when LastChance refused one, 2 on bad arguments or no go-file in 60 s.
if (args.Length != 4 || !int.TryParse(args[2], out int count)) { Console.Error.WriteLine("usage: Mantle.LogHammer <file> <tag> <count> <go-file>"); return 2; }
string file = args[0], tag = args[1], go = args[3];
var until = DateTime.UtcNow.AddSeconds(60);
while (!File.Exists(go)) {
    if (DateTime.UtcNow > until) { Console.Error.WriteLine("no go-file in 60 s"); return 2; }
    Thread.Sleep(1);
}
using var log = new MantleLog(file, new LogOptions { MaxBytes = long.MaxValue / 2 });
if (!log.Start("===== hammer start " + tag)) return 2;
LastChance.Arm(file, null);
int refused = 0;
using var start = new Barrier(2);
var app = new Thread(() => { start.SignalAndWait(); for (int i = 0; i < count; i++) log.Line(LogHammerLine.Of(tag + "m", i)); });
var last = new Thread(() => { start.SignalAndWait(); for (int i = 0; i < count; i++) if (!LastChance.WriteLine(LogHammerLine.Of(tag + "l", i))) Interlocked.Increment(ref refused); });
app.Start(); last.Start();
app.Join(); last.Join();
return refused == 0 ? 0 : 3;

static class LogHammerLine
{
    public static string Of(string writer, int i) => "hammer " + writer + " " + i + " " + new string('x', 10 + i % 50);
}
