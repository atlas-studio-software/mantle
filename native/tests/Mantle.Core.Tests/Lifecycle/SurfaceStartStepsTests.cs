using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

public partial class SurfaceHostTests
{
    /// The start with a UI queue of its own: every job runs only when the test says so, as a dispatcher would run it.
    sealed class Steps
    {
        public readonly Queue<Action> Ui = new();
        public readonly List<string> Calls = new(), Log = new();
        public readonly List<string?> Done = new();
        public Func<string, bool> Throw = _ => false;
        public Func<bool> Takes = () => true;
        public readonly SurfaceSet Set;

        public Steps(params (string Name, bool AtStart, bool Keeps)[] specs)
        {
            Set = new SurfaceSet(specs.Select(s => new SurfaceSpec(s.Name, s.AtStart, () => new Fake(s.Name, Calls) { ThrowOnCreate = Throw(s.Name) }, s.Keeps)),
                new SurfaceSetOptions { Log = Log.Add, Post = work => { if (!Takes()) return false; Ui.Enqueue(work); return true; } });
        }

        public void Start() => Set.Start("start", Done.Add);
        public void One() => Ui.Dequeue()();
        public void All() { while (Ui.Count > 0) One(); }
        public SurfacePhase Phase(string name) => Set.List().Single(i => i.Name == name).Phase;
        public int Made(string name) => Calls.Count(c => c == name + ".create");
    }

    static Steps Four() => new(("a", true, false), ("b", true, false), ("later", false, false), ("c", true, false));

    [Fact]
    public void The_start_makes_one_surface_per_UI_job_in_order_and_lets_what_waits_run_in_between()
    {
        var w = Four();
        w.Start();
        Assert.Equal(new[] { "a.create" }, w.Calls);   // the first one in the start's own job
        Assert.Single(w.Ui);                           // and one step behind it, never all of them
        w.Ui.Enqueue(() => w.Calls.Add("a click"));    // it came while a was made
        w.One();
        Assert.Equal(new[] { "a.create", "b.create" }, w.Calls);
        Assert.Empty(w.Done);
        w.One();
        Assert.Equal(new[] { "a.create", "b.create", "a click" }, w.Calls);   // c's step went behind the click
        w.One();
        Assert.Equal(new[] { "a.create", "b.create", "a click", "c.create" }, w.Calls);
        Assert.Equal(new string?[] { null }, w.Done);  // told with the last one, once
        Assert.Empty(w.Ui);
        Assert.Equal(SurfacePhase.NotMade, w.Phase("later"));
        Assert.Equal(new[] {
            "surfaces: 4 in this build; made at start: a, b, c; on first use: later",
            "surface a: made at start, hidden and parked", "surface b: made at start, hidden and parked", "surface c: made at start, hidden and parked",
        }, w.Log);
    }

    [Fact]
    public void One_asked_for_before_its_turn_is_made_at_once_and_its_turn_passes_it_by()
    {
        var w = Four();
        w.Start();
        var shown = w.Set.Show("c", "Alt+Space");
        Assert.True(shown.Ok); Assert.True(shown.Shown);
        Assert.Contains("surface c: made on first use (Alt+Space)", w.Log);
        Assert.True(w.Set.Ready("b", "a press").Ok);
        Assert.Empty(w.Done);   // the start itself has not looked yet
        w.All();
        Assert.Equal(1, w.Made("a")); Assert.Equal(1, w.Made("b")); Assert.Equal(1, w.Made("c"));
        Assert.Equal(new string?[] { null }, w.Done);
        Assert.True(w.Set.List().Single(i => i.Name == "c").Shown);   // and the start did not hide it
        Assert.DoesNotContain(w.Calls, c => c.Contains(".hide", StringComparison.Ordinal));
    }

    [Fact]
    public void A_rest_in_between_makes_none_of_the_others_and_the_wake_makes_them()
    {
        var w = Four();
        w.Start();
        Assert.Equal(new[] { "a" }, w.Set.Rest("a game"));
        w.All();
        Assert.Equal(new[] { "a.create", "a.destroy(a rest (a game))" }, w.Calls);
        Assert.Equal(new string?[] { null }, w.Done);   // the start has nothing left to make
        Assert.Equal(new[] { "a", "b", "c" }, w.Set.Wake("the game is over"));
        Assert.Equal(1, w.Made("b")); Assert.Equal(1, w.Made("c"));
        Assert.Equal(SurfacePhase.NotMade, w.Phase("later"));
        Assert.Empty(w.Ui);
        Assert.Single(w.Done);
    }

    [Fact]
    public void A_rest_and_its_wake_between_two_steps_make_nothing_twice()
    {
        var w = Four();
        w.Start();
        w.Set.Rest("a game");
        w.Set.Wake("the game is over");
        w.All();
        Assert.Equal(2, w.Made("a"));   // before the rest and again on the wake
        Assert.Equal(1, w.Made("b")); Assert.Equal(1, w.Made("c"));
        Assert.Equal(new string?[] { null }, w.Done);
    }

    [Fact]
    public void One_that_a_rest_leaves_usable_is_still_made_during_it()
    {
        var w = new Steps(("a", true, false), ("b", true, false), ("clips", true, true));
        w.Start();
        w.Set.Rest("a game");
        w.All();
        Assert.Equal(1, w.Made("clips")); Assert.Equal(0, w.Made("b"));
        Assert.Equal(SurfacePhase.Made, w.Phase("clips"));
        Assert.Equal(new[] { "a", "b" }, w.Set.Wake("the game is over"));
        Assert.Equal(1, w.Made("clips"));
    }

    [Fact]
    public void A_quit_in_between_makes_none_of_the_others_and_the_start_says_why_it_ended()
    {
        var w = Four();
        w.Start();
        Assert.Equal(new[] { "a" }, w.Set.Close("quit"));
        w.All();
        Assert.Equal(new[] { "a.create", "a.destroy(quit)" }, w.Calls);
        Assert.Equal(new string?[] { "Mantle is quitting" }, w.Done);
        Assert.Equal(SurfacePhase.Closed, w.Phase("c"));

        var before = Four();
        before.Set.Close("quit");
        before.Start();
        Assert.Empty(before.Calls); Assert.Empty(before.Ui);
        Assert.Equal(new string?[] { "Mantle is quitting" }, before.Done);
    }

    [Fact]
    public void One_that_throws_stops_none_of_the_others_and_is_not_tried_twice_by_the_start()
    {
        var w = Four();
        w.Throw = n => n is "a" or "b";
        w.Start();
        w.All();
        Assert.Equal(1, w.Made("a")); Assert.Equal(1, w.Made("b")); Assert.Equal(1, w.Made("c"));
        Assert.Equal(SurfacePhase.Failed, w.Phase("a"));
        Assert.Equal(SurfacePhase.Made, w.Phase("c"));
        Assert.Contains("surface b: could not be made (at start, hidden and parked): no window today", w.Log);
        Assert.Equal(new string?[] { null }, w.Done);   // as ever: each one that failed has its own line, and its next show tries again
        w.Throw = _ => false;
        Assert.True(w.Set.Show("a", "again").Ok);
    }

    [Fact]
    public void A_queue_that_takes_no_more_ends_the_start_in_words()
    {
        var w = Four();
        w.Takes = () => false;
        w.Start();
        Assert.Equal(new[] { "a.create" }, w.Calls);
        Assert.Equal(new string?[] { "the UI thread takes no more work" }, w.Done);

        var dropped = Four();   // queued, but the exit gate closed before it ran
        dropped.Start();
        dropped.Ui.Clear();
        dropped.Set.StartEnded("Mantle is leaving");
        dropped.Set.StartEnded("again");
        Assert.Equal(new string?[] { "Mantle is leaving" }, dropped.Done);
    }

    [Fact]
    public void A_second_start_answers_nothing_and_without_a_queue_all_are_made_in_one_go()
    {
        var w = Four();
        w.Start();
        w.Set.Start("again", _ => w.Calls.Add("the second one's answer"));
        w.All();
        Assert.Equal(new[] { "a.create", "b.create", "c.create" }, w.Calls);
        Assert.Contains("surfaces: already started; again changes nothing", w.Log);

        var one = new World(false, false, ("a", true), ("later", false), ("b", true));
        var done = new List<string?>();
        one.Set.Start("start", said => { done.Add(said); one.Calls.Add("done"); });
        Assert.Equal(new[] { "a.create", "b.create", "done" }, one.Calls);
        Assert.Equal(new string?[] { null }, done);
    }

    /// The app's side (Mantle.App is not referenced here): the steps go through the host's own gated road.
    [Fact]
    public void The_host_posts_every_step_through_its_own_gated_road()
    {
        string host = File.ReadAllText(Path.Combine(SourceDir(), "src", "Mantle.App", "Shell", "Host", "SurfaceHost.cs")).Replace("\r\n", "\n");
        Assert.Contains("Post = step => PostUi(step, () => Set?.StartEnded(\"Mantle is leaving\"))", host);
        Assert.Contains("Set.Start(why, done);", host);
    }

    static string SourceDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
}
