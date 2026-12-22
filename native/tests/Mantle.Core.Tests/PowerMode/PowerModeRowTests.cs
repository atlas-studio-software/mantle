using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.PowerMode;
using Xunit;

namespace Mantle.Core.Tests.PowerMode;

/// ui/bar/powermode.js, the power plan half of view() and attach()'s state machine: what is read, clicked and dropped.
public class PowerModeRowTests
{
    const string Plans = "\"plans\":[{\"guid\":\"b\",\"name\":\"Balanced\",\"active\":true,\"balanced\":true},{\"guid\":\"h\",\"name\":\"High performance\",\"active\":false},{\"guid\":\"u\",\"name\":\"\"}]";
    const string OnBalanced = "{\"ok\":true,\"mode\":\"balanced\",\"available\":true,\"settable\":true,\"source\":\"ac\"," + Plans + "}";
    static readonly string OffBalanced = OnBalanced.Replace("\"available\":true", "\"available\":false")
        .Replace("\"active\":true", "\"active\":0").Replace("\"active\":false", "\"active\":true").Replace("\"active\":0", "\"active\":false");

    static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;
    static CommandResult Ok(string json) => CommandResult.Success(JsonDocument.Parse(json).RootElement);

    /// The road to the host: each call waits for the test to answer it.
    sealed class Road
    {
        public readonly List<(string Verb, string? Arg, TaskCompletionSource<CommandResult> Answer)> Calls = new();
        public ValueTask<CommandResult> Call(string verb, JsonObject? args)
        {
            var t = new TaskCompletionSource<CommandResult>();
            Calls.Add((verb, args == null ? null : (string?)(args["mode"] ?? args["plan"]), t));
            return new ValueTask<CommandResult>(t.Task);
        }
        public void Answer(int i, CommandResult r) => Calls[i].Answer.SetResult(r);
    }

    static (PowerModeRow Row, Road Road, ManualScheduler Time, Func<int> Paints) Make()
    {
        var road = new Road(); var time = new ManualScheduler(); int paints = 0;
        return (new PowerModeRow(road.Call, time.Delay, () => paints++), road, time, () => paints);
    }

    static (PowerModeRow Row, Road Road, ManualScheduler Time) Opened(string state)
    {
        var (row, road, time, _) = Make();
        row.Open();
        road.Answer(0, Ok(state));
        return (row, road, time);
    }

    [Fact]
    public void Off_balanced_the_plans_are_the_control()
    {
        var v = PowerModeView.View(O(OffBalanced), null, null);
        Assert.True(v.PickPlan); Assert.True(v.PlansOpen); Assert.False(v.Dead);
        Assert.Equal("Power plan", v.Head);
        Assert.Equal("High performance", v.Sub);
        Assert.Equal("Power plan: High performance", v.Aria);
        Assert.Equal("Choose Balanced to use the power modes (Efficiency, Balanced, Performance).", v.Why);
        Assert.Null(v.PlanToggle); Assert.Null(v.Detail);
        Assert.Equal(new[] { "Balanced — switch to this plan. Power modes work on this plan", "High performance (current)", "Unnamed plan — switch to this plan" }, v.Plans.Select(p => p.Title).ToArray());
        Assert.Equal(new[] { false, true, false }, v.Plans.Select(p => p.On).ToArray());
        // none of them active, and a sidecar that lists none
        Assert.Equal("Unknown plan", PowerModeView.View(O(OffBalanced.Replace("\"active\":true", "\"active\":false")), null, null).Sub);
        var old = PowerModeView.View(O("{\"ok\":true,\"mode\":\"balanced\",\"available\":false}"), null, null);
        Assert.False(old.PickPlan); Assert.True(old.Dead); Assert.Equal("Power modes work only on the Balanced power plan.", old.Why);
    }

    [Fact]
    public void On_balanced_the_plans_open_from_their_button()
    {
        var shut = PowerModeView.View(O(OnBalanced), null, null);
        Assert.Equal("Power mode", shut.Head);
        Assert.Equal("Plan: Balanced", shut.PlanToggle); Assert.False(shut.PlansOpen);
        var open = PowerModeView.View(O(OnBalanced), null, null, new PowerPlanUi(Open: true));
        Assert.Equal("Hide power plans", open.PlanToggle); Assert.True(open.PlansOpen);
        // one plan is no choice
        var one = PowerModeView.View(O("{\"ok\":true,\"mode\":\"balanced\",\"available\":true,\"plans\":[{\"guid\":\"b\",\"name\":\"Balanced\",\"active\":true}]}"), null, null, new PowerPlanUi(Open: true));
        Assert.Null(one.PlanToggle); Assert.False(one.PlansOpen);
        // the clicked plan shows chosen at once; a refusal is a sentence in plain words
        var busy = PowerModeView.View(O(OnBalanced), null, null, new PowerPlanUi("h", null, true));
        Assert.Equal(new[] { false, true, false }, busy.Plans.Select(p => p.On).ToArray());
        Assert.True(busy.Plans[1].Pending);
        Assert.Equal("Power plan did not change: this is a test run, so Windows was not changed.", PowerModeView.View(O(OnBalanced), null, null, new PowerPlanUi(null, "refused: sidecar is passive")).PlanNote);
        Assert.Equal("Power plan did not change: Windows gave no reason.", PowerModeView.View(O(OnBalanced), null, null, new PowerPlanUi(null, "")).PlanNote);
        Assert.Equal("Power plan did not change: " + PowerModeView.PlainFail + ".", PowerModeView.View(O(OnBalanced), null, null, new PowerPlanUi(null, "powermode.plan timed out")).PlanNote);
    }

    [Fact]
    public void A_plan_click_shows_at_once_and_the_answer_has_the_last_word()
    {
        var (row, road, _) = Opened(OnBalanced);
        row.TogglePlans();
        Assert.True(row.View().PlansOpen);
        _ = row.SetPlanAsync("b");   // the one in use: nothing is asked
        Assert.Single(road.Calls);
        _ = row.SetPlanAsync("h");
        Assert.Equal("powermode.plan", road.Calls[1].Verb); Assert.Equal("h", road.Calls[1].Arg);
        Assert.True(row.View().Plans[1].On);
        _ = row.SetPlanAsync("u"); _ = row.SetAsync("performance");   // one at a time
        Assert.Equal(2, road.Calls.Count);
        row.Take(O(OnBalanced));     // a push that left before the click's answer
        Assert.Equal("h", row.Plan);
        road.Answer(1, Ok("{\"ok\":true,\"state\":" + OffBalanced + "}"));
        Assert.True(row.View().PickPlan); Assert.Null(row.PlanErr); Assert.False(row.PlansOpen);
    }

    [Fact]
    public void A_refused_plan_springs_back_with_its_reason_until_the_button_or_the_next_open()
    {
        var (row, road, _) = Opened(OnBalanced);
        row.TogglePlans();
        _ = row.SetPlanAsync("h");
        road.Answer(1, Ok("{\"ok\":false,\"reason\":\"another program holds the plan\",\"state\":" + OnBalanced + "}"));
        Assert.True(row.View().Plans[0].On); Assert.True(row.PlansOpen);
        Assert.Equal("Power plan did not change: another program holds the plan.", row.View().PlanNote);
        row.TogglePlans();
        Assert.Null(row.PlanErr);
        _ = row.SetPlanAsync("h");
        road.Answer(2, CommandResult.Fail("the host did not answer"));   // a call that failed: the note, and Windows is asked again
        Assert.Equal("the host did not answer", row.PlanErr);
        Assert.Equal("powermode.get", road.Calls[3].Verb);
        row.Close(); row.Open();
        Assert.Null(row.View().PlanNote);
    }

    [Fact]
    public void A_mode_click_shows_at_once_and_springs_back_when_refused()
    {
        var (row, road, _) = Opened(OnBalanced);
        _ = row.SetAsync("balanced");
        Assert.Single(road.Calls);
        _ = row.SetAsync("performance");
        Assert.True(row.View().Segs[2].On); Assert.True(row.View().Segs[2].Pending);
        road.Answer(1, Ok("{\"ok\":false}"));
        Assert.True(row.View().Segs[1].On);
        Assert.Equal("Power mode did not change: no reason was given.", row.View().Note);
        _ = row.SetAsync("performance");
        road.Answer(2, Ok("{\"ok\":true,\"state\":" + OnBalanced.Replace("\"mode\":\"balanced\"", "\"mode\":\"performance\"") + "}"));
        Assert.True(row.View().Segs[2].On); Assert.Null(row.View().Note);
    }

    [Fact]
    public void A_read_that_left_before_a_click_is_dropped()
    {
        var (row, road, _) = Opened(OnBalanced);
        _ = row.ReadAsync();
        _ = row.SetAsync("efficiency");
        road.Answer(2, Ok("{\"ok\":true,\"state\":" + OnBalanced.Replace("\"mode\":\"balanced\"", "\"mode\":\"efficiency\"") + "}"));
        road.Answer(1, Ok(OnBalanced));   // the old answer comes last and changes nothing
        Assert.True(row.View().Segs[0].On);
    }

    [Fact]
    public void It_reads_again_3_seconds_after_each_answer_and_only_while_open()
    {
        var (row, road, time, paints) = Make();
        time.Advance(60000);
        Assert.Empty(road.Calls);
        row.Open();
        time.Advance(10000);
        Assert.Single(road.Calls);           // the clock starts at the answer, not at the question
        road.Answer(0, Ok(OnBalanced));
        Assert.Equal(1, paints());
        time.Advance(2999);
        Assert.Single(road.Calls);
        time.Advance(1);
        Assert.Equal(2, road.Calls.Count);
        road.Answer(1, Ok(OnBalanced));
        Assert.Equal(1, paints());           // the same again is not drawn again
        time.Advance(3000);
        road.Answer(2, CommandResult.Fail("the host is gone"));
        Assert.Equal("Unavailable", row.View().Sub);
        row.Close();
        time.Advance(60000);
        Assert.Equal(3, road.Calls.Count);
    }

    [Theory]
    [InlineData("Right", 0, 1)]
    [InlineData("Down", 2, 2)]
    [InlineData("Left", 0, 0)]
    [InlineData("Up", 2, 1)]
    [InlineData("Home", 2, 0)]
    [InlineData("End", 0, 2)]
    [InlineData("Tab", 1, -1)]
    public void The_arrows_home_and_end_move_inside_the_group(string key, int at, int to)
        => Assert.Equal(to, PowerModeView.KeyTarget(key, at, 3));
}
