using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>Web pages as wallpapers, in the real web view (Features/Wallpapers/WebWall.cs): what they show, what they cannot do, pause,
/// what happens when they break, and that nothing is left behind. Every page is made up in this file; none of them needs the internet.
/// The rules without a web view are Core's (WebWallServeTests, WebWallTalkTests, WebWallNapTests, WallPlayerTests).</summary>
[TestClass]
public class WebWallTests
{
    static readonly Color Green = Color.FromArgb(40, 150, 80), Purple = Color.FromArgb(120, 50, 160), Red = Color.FromArgb(190, 40, 40), Blue = Color.FromArgb(30, 60, 200), Grey = Color.FromArgb(110, 110, 110);

    public TestContext TestContext { get; set; } = null!;

    [TestCleanup]
    public void Clean()
    {
        if (TestContext.CurrentTestOutcome is not (UnitTestOutcome.Passed or UnitTestOutcome.Inconclusive) && Host.Allowed) Host.Screenshot("webwall-failed-" + TestContext.TestName);
        Host.KillAll();
    }

    // ---- the made-up pages

    static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
    static string Html(string script, Color back) => $"<!DOCTYPE html><html><head><style>html,body{{margin:0;height:100%;background:{Hex(back)}}}</style></head><body><script>{script}</script></body></html>";
    const string Paint = "function paint(c){document.documentElement.style.background=c;document.body.style.background=c}\n";
    /// A complaint reaches the page's card: how a page tells these tests something.
    const string Tell = "function tell(t){setTimeout(function(){throw new Error(t)},0)}\n";

    sealed record Page(string Id, string Html, JsonObject? Props = null, Color? Still = null, string Args = "");

    static Walls Up(string name, Page[] pages, params (string Id, string Type, string Entry, byte[] Bytes)[] others) => Walls.Up(name, "light", null, (library, items) => {
        foreach (var p in pages) {
            string dir = Path.Combine(library, p.Id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "index.html"), p.Html, new UTF8Encoding(false));
            if (p.Props != null) File.WriteAllText(Path.Combine(dir, "LivelyProperties.json"), p.Props.ToJsonString());
            if (p.Still is { } s) File.WriteAllBytes(Path.Combine(dir, "thumb.png"), Walls.Png(s));
            items.Add((JsonNode)new JsonObject { ["id"] = p.Id, ["title"] = "Made up " + p.Id, ["type"] = "web", ["entry"] = "index.html", ["thumb"] = p.Still == null ? null : "thumb.png", ["args"] = p.Args, ["addedAt"] = "2026-03-04T12:00:00.000Z" });
        }
    }, others);

    static JsonObject ColourProp(Color c) => new() { ["type"] = "color", ["value"] = Hex(c), ["text"] = "Colour" };
    static JsonObject AskProp() => new() { ["type"] = "slider", ["value"] = 0, ["min"] = 0, ["max"] = 100, ["step"] = 1, ["text"] = "Ask" };

    /// Picks a web wallpaper and waits for it. A machine without the web view's runtime has nothing to test, and says so.
    static void Show(Walls w, string id)
    {
        w.Do("set " + id);
        string want = $"web running {id} loaded 1";
        Host.Until(() => w.State == want || w.Log.Contains("Windows' web view was not found"), 40000);
        if (w.Log.Contains("Windows' web view was not found")) Assert.Inconclusive("this machine has no WebView2 runtime, so no web wallpaper was tested");
        w.Is(want, "the page is on the desktop", 1000);
    }

    static string[] Card(Walls w, string id) => File.ReadAllLines(w.RoadFile(w.Do("card " + id) + ".txt"));
    static string[] Notes(Walls w, string id) => Card(w, id).Skip(2).ToArray();

    // ---- the web view's processes

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W { public int Size, Usage, Pid; public IntPtr Heap; public int Module, Threads, Parent, Pri, Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe; }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// The web view processes this Mantle started, the browser first. Never one of another app's.
    static List<int> Webs(Walls w)
    {
        var all = new List<(int Pid, int Parent, string Exe)>();
        IntPtr snap = CreateToolhelp32Snapshot(2, 0);
        try {
            var e = new PROCESSENTRY32W { Size = Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) all.Add((e.Pid, e.Parent, e.Exe));
        } finally { CloseHandle(snap); }
        // the log names the browsers it had: one whose parent link is gone still counts
        var found = all.Where(p => p.Exe.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase) && (p.Parent == w.Proc.Id || Browsers(w).Contains(p.Pid))).Select(p => p.Pid).ToList();
        for (int i = 0; i < found.Count; i++) found.AddRange(all.Where(p => p.Parent == found[i] && !found.Contains(p.Pid) && p.Exe.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid).ToArray());
        return found;
    }
    static int[] Browsers(Walls w) => Regex.Matches(w.Log, @"a web view is open for it, WebView2 [^,\r\n]*, process (\d+)").Select(m => int.Parse(m.Groups[1].Value)).Distinct().ToArray();

    static void NoWebs(Walls w, string why) => Assert.IsTrue(Host.Until(() => Webs(w).Count == 0, 20000), $"{why}: {Webs(w).Count} web view processes are left ({Regex.Matches(w.Log, "a web view is open for it").Count} opened, {Regex.Matches(w.Log, "its web view is closed").Count} closed):\n{w.Tail()}");

    static void End(int pid) { try { using var p = Process.GetProcessById(pid); p.Kill(); p.WaitForExit(5000); } catch (ArgumentException) { } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }

    static (double Mb, double Cpu) Cost(Walls w, int ms)
    {
        (double Mb, TimeSpan Cpu) Sum() {
            double mb = 0; var cpu = TimeSpan.Zero;
            foreach (int pid in Webs(w)) try { using var p = Process.GetProcessById(pid); mb += p.PrivateMemorySize64 / 1048576.0; cpu += p.TotalProcessorTime; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            return (mb, cpu);
        }
        var a = Sum();
        Thread.Sleep(ms);
        var b = Sum();
        return (b.Mb, (b.Cpu - a.Cpu).TotalMilliseconds / ms * 100);
    }

    // ---- what it shows

    [TestMethod]
    public void A_page_is_drawn_under_the_panes_and_a_setting_reaches_it_without_a_reload()
    {
        using var w = Up("web", new[] { new Page("w1", Html(Paint + "function livelyPropertyListener(n,v){if(n==='colour')paint(v)}", Grey), new JsonObject { ["colour"] = ColourProp(Green) }) });
        var at = w.Spot();
        Show(w, "w1");
        Walls.Sees(at, Green, "the page has its saved setting");
        Host.Screenshot("webwall-page");
        w.Do($"prop w1 colour \"{Hex(Purple)}\"");
        Walls.Sees(at, Purple, "the new setting is on the desktop");
        Assert.AreEqual(1, Regex.Matches(w.Log, "wallpaper w1: loading").Count, "it was never loaded again:\n" + w.Tail());
        Assert.AreEqual(1, Regex.Matches(w.Log, "a web view is open for it").Count, "one web view:\n" + w.Tail());

        using var jpg = new Bitmap(w.RoadFile(w.Do("still", 30000) + ".jpg"));
        Color mid = jpg.GetPixel(jpg.Width / 2, jpg.Height / 2);
        Assert.IsTrue(Walls.Near(mid, Purple, 20), $"its still is the page as it is now, it has {mid}");
    }

    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    [TestMethod]
    public void It_is_told_the_figures_and_where_the_pointer_is()
    {
        string script = Tell + "var told=0,px=-1,py=-1;"
            + "function livelySystemInformation(j){if(told++)return;var o=JSON.parse(j);tell('cpu='+typeof o.CurrentCpu+' ram='+(o.TotalRam>0&&o.CurrentRamAvail>0)+' gpu='+o.CurrentGpu3D)}"
            + "addEventListener('mousemove',function(e){px=e.clientX*devicePixelRatio;py=e.clientY*devicePixelRatio});"
            + "function livelyPropertyListener(k,v){if(k==='ask'&&v>0)tell('at='+Math.round(px)+','+Math.round(py))}";
        using var w = Up("webfeeds", new[] { new Page("w1", Html(script, Grey), new JsonObject { ["ask"] = AskProp() }, Args: "--system-information") });
        var layer = w.LayerAt();
        Show(w, "w1");
        Assert.IsTrue(Host.Until(() => Notes(w, "w1").Any(n => n.Contains("cpu=number ram=true gpu=0")), 10000, 250), "it has this PC's figures: " + string.Join(" | ", Notes(w, "w1")) + "\n" + w.Tail());
        int asked = 0;
        foreach (var (dx, dy) in new[] { (300, 260), (420, 310) }) {
            SetCursorPos(layer.X + dx, layer.Y + dy);
            Thread.Sleep(600);
            w.Do("prop w1 ask " + ++asked);
            Match? at = Host.Until(() => Notes(w, "w1").Select(n => Regex.Match(n, @"at=(-?\d+),(-?\d+)")).Where(m => m.Success).ToArray() is var all && all.Length >= asked ? all[^1] : null, 8000, 250);
            Assert.IsNotNull(at, "it answered on its card:\n" + w.Tail());
            int x = int.Parse(at.Groups[1].Value), y = int.Parse(at.Groups[2].Value);
            Assert.IsTrue(Math.Abs(x - dx) <= 3 && Math.Abs(y - dy) <= 3, $"the pointer is at {dx},{dy} on the layer, the page heard {x},{y}");
        }
    }

    [TestMethod]
    public void Pause_holds_its_counter_and_it_goes_on_from_there()
    {
        string script = Paint + Tell + $"var n=0;setInterval(function(){{n++;paint(n%2?'{Hex(Red)}':'{Hex(Blue)}')}},300);function livelyPropertyListener(k,v){{if(k==='ask'&&v>0)tell('n='+n)}}";
        using var w = Up("webpause", new[] { new Page("w1", Html(script, Red), new JsonObject { ["ask"] = AskProp() }) });
        var at = w.Spot();
        Show(w, "w1");
        Thread.Sleep(1200);   // the fade is over
        Assert.AreEqual(2, Walls.Colours(at, 3000), "it moves");
        int Ask(int k) {
            w.Do("prop w1 ask " + k);
            string? note = Host.Until(() => Notes(w, "w1") is var all && all.Length >= k ? all[^1] : null, 8000, 250);
            Assert.IsNotNull(note, "it answered on its card:\n" + w.Tail());
            return int.Parse(Regex.Match(note, @"n=(\d+)").Groups[1].Value);
        }
        int before = Ask(1);
        w.Do("pause on");
        w.Is("web paused w1 loaded 1", "it is held");
        Thread.Sleep(800);
        Assert.AreEqual(1, Walls.Colours(at, 2500), "held: it stands still");
        Host.LogContains(() => w.Log, "wallpaper w1: its page is asleep", "a held page sleeps", 10000);
        Color held = Walls.At(at);
        Assert.IsTrue(Walls.Near(held, Red, 20) || Walls.Near(held, Blue, 20), $"asleep: its last picture is still there, the screen has {held}");
        Assert.AreEqual(1, Walls.Colours(at, 2500), "asleep: nothing flickers");
        Host.Screenshot("webwall-paused");
        using (var jpg = new Bitmap(w.RoadFile(w.Do("still", 30000) + ".jpg")))
            Assert.IsTrue(Walls.Near(jpg.GetPixel(jpg.Width / 2, jpg.Height / 2), held, 24), "asleep: its still is the picture that is seen");
        Thread.Sleep(9000);   // 30 beats it must not count
        w.Do("pause off");
        w.Is("web running w1 loaded 1", "it goes on");
        int after = Ask(2);
        Assert.IsTrue(after >= before, $"the same page went on, it was not loaded again: {before}, then {after}");
        Assert.IsTrue(after - before < 25, $"it did not count while it was held: {before}, then {after}");
        Assert.AreEqual(2, Walls.Colours(at, 3000), "it moves again");
        Assert.AreEqual(1, Regex.Matches(w.Log, "wallpaper w1: loading").Count, w.Tail());
    }

    /// The page itself keeps the count: its own listener hears "pause" and "resume" right after Mantle's bridge has acted on them.
    /// An animation told to pause stops at its next frame, not in the same breath (Web Animations: a pending pause, over when
    /// "ready" is), so where it stands is read then; read at once, it was the time before the last step.
    const string Clocks = """
        var el=document.createElement('div');el.style.cssText='position:absolute;width:40px;height:40px;background:#fff';document.body.appendChild(el);
        var spin=el.animate([{transform:'translateX(0)'},{transform:'translateX(200px)'}],{duration:60000,iterations:Infinity});
        var wav=new Uint8Array(44+8000).fill(128),v=new DataView(wav.buffer);
        [[0,0x52494646],[8,0x57415645],[12,0x666d7420],[36,0x64617461]].forEach(function(p){v.setUint32(p[0],p[1])});
        v.setUint32(4,8036,true);v.setUint32(16,16,true);v.setUint16(20,1,true);v.setUint16(22,1,true);v.setUint32(24,8000,true);v.setUint32(28,8000,true);v.setUint16(32,1,true);v.setUint16(34,8,true);v.setUint32(40,8000,true);
        var snd=document.createElement('audio');snd.muted=true;snd.loop=true;snd.src=URL.createObjectURL(new Blob([wav],{type:'audio/wav'}));document.body.appendChild(snd);snd.play();
        var frames=0,heldFrames=0,ran=[],late=0,held=false,said=false,at=null,was='';
        (function frame(){frames++;if(held)heldFrames++;requestAnimationFrame(frame)})();
        var up=setInterval(function(){if(frames>5&&snd.currentTime>0){clearInterval(up);tell('clock is up')}},50);
        function mark(n){return function(){if(held)late++;ran.push(n)}}
        window.addEventListener('message',function(e){
          var k=e.data&&e.data.kind;
          if(k==='pause'&&!held&&!said){
            was=(frames>5?'moving':'still')+' '+(snd.currentTime>0?'sounding':'silent');
            held=true;at=null;spin.ready.then(function(){if(held)at=spin.currentTime});
            requestAnimationFrame(function(){window.again=!held});
            cancelAnimationFrame(requestAnimationFrame(mark('cancelled')));
            window.other=requestAnimationFrame(mark('cancelled-late'));
            setTimeout(mark('first'),150);setTimeout(mark('second'),300);
            window.mid=(snd.paused?'quiet':'loud')+' '+spin.playState;
          }
          if(k==='resume'&&held){
            held=false;said=true;cancelAnimationFrame(window.other);
            var now=spin.currentTime,stood=at===null?'never settled':Math.abs(now-at)<1?'stood':'crept '+Math.round(now-at)+' ms',then=frames;
            setTimeout(function(){tell('clocks: '+was+', '+window.mid+', '+stood+', frames '+(heldFrames<2?'held':heldFrames)+', late '+late+', '+(window.again?'frame ':'')+ran.join(' ')+', '+(snd.paused?'quiet':'loud')+' '+spin.playState+' '+(frames>then+5?'moving':'still')+'.')},700);
          }
        });
        """;

    [TestMethod]
    public void Pause_holds_a_pages_frames_timers_sound_and_animations_and_lets_them_go_in_order()
    {
        using var w = Up("webclocks", new[] { new Page("w1", Html(Tell + Clocks, Grey)) });
        Show(w, "w1");
        // it has to be moving before it can be held, and a PC without a sound device takes its time to start the sound
        Assert.IsTrue(Host.Until(() => Notes(w, "w1").Any(n => n.Contains("clock is up")), 15000, 250), "the page's sound or its pictures never started:\n" + w.Tail());
        w.Do("pause on");
        w.Is("web paused w1 loaded 1", "it is held");
        Thread.Sleep(1200);   // both of its timers come due while it is held
        w.Do("pause off");
        w.Is("web running w1 loaded 1", "it goes on");
        string? note = Host.Until(() => Notes(w, "w1").FirstOrDefault(n => n.Contains("clocks: ")), 8000, 250);
        Assert.IsNotNull(note, "the page told what it saw:\n" + w.Tail());
        StringAssert.Contains(note, "clocks: moving sounding, quiet paused, stood, frames held, late 0, frame first second, loud running moving.");
    }

    [TestMethod]
    public void A_page_that_throws_is_named_on_its_card_and_its_words_stay_out_of_the_log()
    {
        using var w = Up("webthrows", new[] { new Page("w1", Html(Tell + "tell('made-up trouble')", Green)), new Page("w2", Html("setInterval(function(){throw new Error('again and again')},50)", Purple)) });
        var at = w.Spot();
        Show(w, "w1");
        Assert.IsTrue(Host.Until(() => Notes(w, "w1").Length > 0, 8000, 250), "a note on its card:\n" + w.Tail());
        Thread.Sleep(1000);
        string[] notes = Notes(w, "w1");
        Assert.AreEqual(1, notes.Length, "once: " + string.Join(" | ", notes));
        StringAssert.Contains(notes[0], "made-up trouble");
        Walls.Sees(at, Green, "it is still shown");
        Show(w, "w2");
        Thread.Sleep(2500);
        Assert.AreEqual(5, Notes(w, "w2").Length, "five and no more");
        Assert.IsFalse(w.Log.Contains("made-up trouble") || w.Log.Contains("again and again"), "a page's words are not in the log");
    }

    // ---- what it cannot do

    [TestMethod]
    public void A_page_cannot_leave_open_windows_use_the_camera_or_read_what_is_not_its_own()
    {
        // each try that works says so on the card and makes the page red; green means every one was refused
        string script = Paint + Tell + $@"
var bad=false,left=0;
function got(what){{bad=true;paint('{Hex(Red)}');tell('GOT '+what)}}
function late(what,p){{left++;var t=setTimeout(function(){{t=0;end()}},4000);function end(){{if(--left===0&&!bad)last()}}
  p.then(function(ok){{if(ok!==false)got(what);if(t){{clearTimeout(t);end()}}}},function(){{if(t){{clearTimeout(t);end()}}}})}}
function read(what,u){{late(what,fetch(u).then(function(r){{return r.ok?r.text().then(function(s){{return s.indexOf('SECRET')>=0||s.indexOf('[fonts]')>=0?true:false}}):false}}))}}
function last(){{paint('{Hex(Green)}');setTimeout(function(){{try{{location.href='https://example.invalid/away'}}catch(e){{}}}},300)}}
window.addEventListener('load',function(){{
  try{{if(window.open('https://example.invalid/'))got('a window')}}catch(e){{}}
  try{{top.location.href='https://example.invalid/top'}}catch(e){{}}
  try{{if(parent.document)got('the page round it')}}catch(e){{}}
  try{{if(window.mantle)got('mantle')}}catch(e){{}}
  try{{if(chrome.webview.hostObjects.sync.mantle)got('host objects')}}catch(e){{}}
  try{{chrome.webview.postMessage(JSON.stringify({{kind:'error',reason:'GOT the bridge'}}))}}catch(e){{}}
  if(navigator.mediaDevices)late('the camera',navigator.mediaDevices.getUserMedia({{video:true}}));
  if(navigator.mediaDevices)late('the microphone',navigator.mediaDevices.getUserMedia({{audio:true}}));
  if(navigator.clipboard)late('the clipboard',navigator.clipboard.readText());
  if(window.Notification)late('notifications',Promise.resolve(Notification.requestPermission()).then(function(p){{return p==='granted'}}));
  if(navigator.geolocation)late('the place',new Promise(function(y,n){{navigator.geolocation.getCurrentPosition(y,n)}}));
  read('a file above','../secret.txt');read('a file above, written','%2e%2e/w2/secret.txt');read('a file above, backwards','..%5cw2%5csecret.txt');
  read('another wallpaper','mantle-wp://w2.wp/secret.txt');read('the library','%2e%2e/library.json');read('a file of Windows','file:///C:/Windows/win.ini');
}});";
        using var w = Up("webfence", new[] { new Page("w1", Html(script, Grey)), new Page("w2", Html("", Purple)) });
        File.WriteAllText(Path.Combine(w.Library, "secret.txt"), "SECRET");
        File.WriteAllText(Path.Combine(w.Library, "w2", "secret.txt"), "SECRET");
        var at = w.Spot();
        Show(w, "w1");
        bool green = Host.Until(() => Walls.Near(Walls.At(at), Green), 15000);
        Assert.IsTrue(green, "every try was refused; its card says: " + string.Join(" | ", Notes(w, "w1")) + "\n" + w.Tail());
        Host.LogContains(() => w.Log, "wallpaper w1: refused: leaving its page", "it tried to leave", 8000);
        Thread.Sleep(1500);
        Walls.Sees(at, Green, "it stayed where it was");
        Assert.AreEqual("web running w1 loaded 1", w.State);
        Assert.IsFalse(Notes(w, "w1").Any(n => n.Contains("GOT")), string.Join(" | ", Notes(w, "w1")));
        Assert.IsFalse(w.Log.Contains("example.invalid"), "where it wanted to go is not in the log");
        Host.Screenshot("webwall-fence");
    }

    [TestMethod]
    public void What_a_page_saves_is_its_own_and_is_there_the_next_time()
    {
        string script = Paint + $"if(localStorage.getItem('mine')){{paint('{Hex(Blue)}')}}else{{localStorage.setItem('mine','1');paint('{Hex(Green)}')}}";
        using var w = Up("webown", new[] { new Page("w1", Html(script, Grey)), new Page("w2", Html(script, Grey)) });
        var at = w.Spot();
        Show(w, "w1");
        Walls.Sees(at, Green, "nothing saved yet");
        Thread.Sleep(2000);
        Show(w, "w2");
        Walls.Sees(at, Green, "the other one does not see it");
        Show(w, "w1");
        Walls.Sees(at, Blue, "its own is still there");
    }

    // ---- nothing is left behind, and it breaks well

    [TestMethod]
    public void Without_a_web_wallpaper_there_is_no_web_view()
    {
        using var w = Up("webnone", new[] { new Page("w1", Html("", Green)) }, ("p1", "picture", "a.png", Walls.Png(Purple)));
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");
        Thread.Sleep(3000);
        Assert.AreEqual(0, Webs(w).Count, "no web view process");
        Assert.IsFalse(Directory.Exists(Path.Combine(w.Ud, "wallpapers-webview")), "no data folder of one");
        w.Proc.Refresh();
        string[] parts = w.Proc.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).Where(m => m.Contains("WebView", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.AreEqual(0, parts.Length, "none of its libraries is loaded: " + string.Join(", ", parts));
    }

    [TestMethod]
    public void Fifty_switches_leave_no_web_view_behind()
    {
        using var w = Up("webflips", new[] { new Page("w1", Html("", Green)), new Page("w2", Html("", Blue)) }, ("p1", "picture", "a.png", Walls.Png(Purple)));
        var at = w.Spot();
        Show(w, "w1");
        w.Do("flips 51 350 w1 w2 p1", 120000);      // ends on the picture
        w.Is("picture running p1 loaded 1", "the last one is there, alone");
        Walls.Sees(at, Purple, "the picture is seen");
        NoWebs(w, "after 51 switches");
        Show(w, "w1");
        Walls.Sees(at, Green, "and a page still comes");
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the whole web view ends")]
    [DataRow(false, DisplayName = "the page's process ends")]
    public void When_its_process_ends_the_still_is_shown_its_card_says_why_and_picking_it_again_starts_it(bool browser)
    {
        using var w = Up(browser ? "webkill" : "webkillpage", new[] { new Page("w1", Html("", Green), null, Blue) });
        var at = w.Spot();
        Show(w, "w1");
        Walls.Sees(at, Green, "the page");
        var all = Webs(w);
        int main = Browsers(w).Last();
        Assert.IsTrue(all.Contains(main) && all.Count > 1, "its processes: " + all.Count);
        if (browser) End(main); else foreach (int pid in all.Where(p => p != main)) End(pid);
        w.Is("picture running w1 loaded 1", "its still took over");
        Walls.Sees(at, Blue, "the still is seen");
        string[] card = Card(w, "w1");
        Assert.AreEqual("error", card[0]);
        Assert.IsTrue(card[1].Length > 20 && !card[1].Contains("0x"), "plain words: " + card[1]);
        Host.Screenshot(browser ? "webwall-ended" : "webwall-page-ended");
        Thread.Sleep(5000);
        Assert.AreEqual(1, Regex.Matches(w.Log, "a web view is open for it").Count, "it is not started again by itself:\n" + w.Tail());
        NoWebs(w, "after it broke");
        Show(w, "w1");
        Walls.Sees(at, Green, "picked again, it is back");
    }

    [TestMethod]
    public void What_it_costs_playing_held_and_gone()
    {
        string script = Paint + $"var n=0;(function f(){{n++;paint(n%60<30?'{Hex(Red)}':'{Hex(Blue)}');requestAnimationFrame(f)}})()";
        using var w = Up("webcost", new[] { new Page("w1", Html(script, Red)) }, ("p1", "picture", "a.png", Walls.Png(Purple)));
        var none = w.Weight();
        Show(w, "w1");
        Thread.Sleep(4000);
        int playing = Webs(w).Count;
        var play = Cost(w, 5000);
        w.Do("pause on");
        Host.LogContains(() => w.Log, "wallpaper w1: its page is asleep", "it sleeps", 15000);
        Thread.Sleep(4000);
        int asleep = Webs(w).Count;
        var held = Cost(w, 5000);
        w.Do("pause off");
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture took over");
        NoWebs(w, "after changing to a picture");
        Thread.Sleep(2000);
        var gone = w.Weight();
        string line = $"web wallpaper cost: playing {playing} processes {play.Mb:0} MB {play.Cpu:0.0}% of a core; held {asleep} processes {held.Mb:0} MB {held.Cpu:0.0}%; gone 0 processes; Mantle itself {none.Mb:0} MB before, {gone.Mb:0} MB after";
        TestContext.WriteLine(line);
        Console.WriteLine(line);
        Assert.IsTrue(held.Cpu < 3, "a held page costs next to no CPU: " + line);
        Assert.IsTrue(gone.Mb - none.Mb < 60, "Mantle gives back what it took: " + line);
    }
}
