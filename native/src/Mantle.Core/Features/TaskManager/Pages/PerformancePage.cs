using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>The devices with their graphs, and everything about the chosen one. The view draws <see cref="Cards"/> and
/// <see cref="Pane"/>; both are made once for each answer.</summary>
[TaskPage("performance")]
public sealed class PerformancePage : TaskPage, IAlonePage
{
    private const string ViewDo = "view:", EngineDo = "engine:";
    private PerfChoices _choices = new();
    private string _sel = "cpu";
    private bool _graphOnly, _listOnly;

    public override string Title => "Performance";
    public override string Icon => "M1.5 8.5h3l2-5 3 9 2-4h3";
    public override int Order => 20;
    public override IReadOnlyList<PageRead> Reads { get; } = new[] { PageRead.FullPerf, PageRead.FullGpu };

    /// Until there are numbers the page is as its read is; after that a failed read is a line over graphs that stay.
    public override string? Main => !Series.Any ? PageRead.PerfName
        : (_sel.StartsWith("gpu:", StringComparison.Ordinal) || _sel.StartsWith("npu:", StringComparison.Ordinal))
          && Series.Gpus.Count == 0 && Shell.ReadOf(PageRead.GpuName).State == ReadState.Waiting ? PageRead.GpuName : "";

    public PerfSeries Series { get; } = new();
    public IReadOnlyList<PerfCard> Cards { get; private set; } = Array.Empty<PerfCard>();
    /// The chosen card; the first one while the chosen device is away. Null = no numbers yet.
    public PerfCard? Here { get; private set; }
    public PerfPane? Pane { get; private set; }
    public bool HideGraphs { get; private set; }
    /// Only the chosen device's graphs. It goes before <see cref="ListOnly"/> when both are on.
    public bool GraphOnly => _graphOnly && Series.Any;
    /// Only the list.
    public bool ListOnly => _listOnly && !_graphOnly && Series.Any;
    public bool Alone => GraphOnly || ListOnly;

    /// Why a whole kind of device is not in the list.
    public IReadOnlyList<(string What, string Why)> Missing => new[] { ("Disks", Series.DisksWhy), ("Network adapters", Series.NetsWhy), ("GPU", Series.GpusWhy) }
        .Where(x => x.Item2 is not null).Select(x => (x.Item1, x.Item2!)).ToArray();

    protected override void Made()
    {
        _sel = Text("perf.sel") ?? "cpu";
        _graphOnly = On("perf.gsv"); _listOnly = On("perf.sumv"); HideGraphs = On("perf.hideGraphs");
        var engines = new Dictionary<string, IReadOnlyList<string?>>();
        if (Shell.Load("perf.gpuEng") is JsonObject saved)
            foreach (var (gpu, names) in saved)
                if (names is JsonArray a) engines[gpu] = a.Take(4).Select(n => n is JsonValue v && v.TryGetValue(out string? s) ? s : null).ToArray();
        _choices = new(Text("perf.cpuGraph") == "logical", On("perf.kernel"), Text("perf.gpuGraph") == "single") { Engines = engines };
    }

    private string? Text(string key) => Shell.Load(key) is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    private bool On(string key) => Shell.Load(key) is JsonValue v && v.TryGetValue(out bool b) && b;

    public override void Shown(PageArg? arg) { if (arg?.Text is { Length: > 0 } key) Select(key); }
    public override void Hidden() => Shell.SetNote("perf", null);

    // one answer is one point in the graphs, so this is here and not in Sampled, which also comes without an answer
    public override void Take(string read, JsonElement result)
    {
        if (read == PageRead.PerfName) { Series.TakePerf(result, World.CpuTotal); Shell.SetNote("perf", null); }
        else if (read == PageRead.GpuName) Series.TakeGpu(result);
        else return;
        Make();
    }

    public override void Failed(string read, string why)
    {
        if (read == PageRead.GpuName) { Series.NoGpus(why); Make(); }
        else if (read == PageRead.PerfName && Series.Any) Shell.SetNote("perf", $"These graphs stopped: {why}");
    }

    private void Make()
    {
        if (!Series.Any) return;
        Cards = PerfSpec.Cards(Series);
        Here = Cards.FirstOrDefault(c => c.Key == _sel) ?? Cards[0];
        Pane = PerfSpec.Pane(Here, _choices);
    }

    // ------------------------------------------------------------------ the list

    public void Select(string key)
    {
        if (_sel != key) { _sel = key; Shell.Keep("perf.sel", JsonValue.Create(key)); }
        Make();
        Redraw();
    }

    /// Up and Down, Home and End in the list. False = not a key of the list.
    public bool Step(string key)
    {
        if (Here is null) return false;
        int at = Cards.ToList().IndexOf(Here), last = Cards.Count - 1;
        int? to = key switch { "Down" => Math.Min(last, at + 1), "Up" => Math.Max(0, at - 1), "Home" => 0, "End" => last, _ => null };
        if (to is not { } n) return false;
        Select(Cards[n].Key);
        return true;
    }

    // ------------------------------------------------------------------ the menus

    private static MenuItem Copying => new("Copy", "copy") { Keys = "Ctrl+C" };
    private static MenuItem Pick(string label, string id, bool on) => new(label, id) { Radio = true, Checked = on };

    /// The right button on the graphs.
    public IReadOnlyList<MenuItem> GraphMenu()
    {
        var items = new List<MenuItem>();
        if (Here?.Kind == PerfKind.Cpu) items.AddRange(new[]
        {
            new MenuItem("Change graph to", "") { Items = new[] { Pick("Overall utilization", "cpu:overall", !_choices.Logical), Pick("Logical processors", "cpu:logical", _choices.Logical) } },
            new MenuItem("Show kernel times", "kernel") { Checked = _choices.Kernel }, MenuItem.Separator,
        });
        if (Here?.Kind == PerfKind.Gpu) items.AddRange(new[]
        {
            new MenuItem("Change graph to", "") { Items = new[] { Pick("Single engine", "gpu:single", _choices.SingleEngine), Pick("Multiple engines", "gpu:multi", !_choices.SingleEngine) } },
            MenuItem.Separator,
        });
        items.Add(new("Graph summary view", "gsv") { Checked = _graphOnly });
        items.Add(new("View", "") { Items = Cards.Select(c => Pick(c.Title, ViewDo + c.Key, c == Here)).ToArray() });
        items.Add(MenuItem.Separator);
        items.Add(Copying);
        return items;
    }

    /// The right button on the list.
    public IReadOnlyList<MenuItem> ListMenu() => new[]
    {
        new MenuItem("Hide graphs", "hide") { Checked = HideGraphs }, new MenuItem("Summary view", "sumv") { Checked = _listOnly },
        MenuItem.Separator, Copying,
    };

    /// The engines one graph can show, with the one it shows marked.
    public IReadOnlyList<MenuItem> EngineMenu(int slot)
    {
        if (Here?.Facts is not PerfGpu g || slot < 0 || slot >= PerfSpec.Slots(g, _choices.SingleEngine)) return Array.Empty<MenuItem>();
        var now = PerfSpec.Engine(g, slot, _choices);
        return g.Engines.Select((e, i) => Pick(e.Name ?? "Engine", FormattableString.Invariant($"{EngineDo}{slot}:{i}"), e == now)).ToArray();
    }

    public override IReadOnlyList<PageCommand> Commands => new[]
    {
        new PageCommand("resmon", "Open Resource Monitor", "M2 3h12v10H2zM4 10l2-3 2 2 3-4") { More = true },
        new PageCommand("copy", "Copy", "M5.5 5.5h8v8h-8zM10.5 5.5v-3h-8v8h3") { More = true, Keys = "Ctrl+C" },
        new PageCommand("gsv", "Graph summary view", "M2 3h12v10H2z") { More = true, Checked = _graphOnly },
    };

    // ------------------------------------------------------------------ what they do

    public override bool Press(KeyPress key)
    {
        if (key is { Key: "C", Ctrl: true, Shift: false, Alt: false }) { _ = Shell.PickAsync("copy"); return true; }
        if (key.Key != "Escape" || !Alone) return false;
        _ = Shell.PickAsync(GraphOnly ? "gsv" : "sumv");
        return true;
    }

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        switch (id)
        {
            case "copy": return await CopyAsync().ConfigureAwait(true);
            case "resmon": return await Shell.OutsideAsync(Outside.Run, ResourceMonitorExe, "Resource Monitor did not open").ConfigureAwait(true);
            case "gsv": Keep("perf.gsv", _graphOnly = !_graphOnly); break;
            case "sumv": Keep("perf.sumv", _listOnly = !_listOnly); break;
            case "hide": Keep("perf.hideGraphs", HideGraphs = !HideGraphs); break;
            case "kernel": _choices = _choices with { Kernel = !_choices.Kernel }; Keep("perf.kernel", _choices.Kernel); break;
            case "cpu:overall" or "cpu:logical": _choices = _choices with { Logical = id == "cpu:logical" }; Keep("perf.cpuGraph", id[4..]); break;
            case "gpu:multi" or "gpu:single": _choices = _choices with { SingleEngine = id == "gpu:single" }; Keep("perf.gpuGraph", id[4..]); break;
            case var _ when id.StartsWith(ViewDo, StringComparison.Ordinal): Select(id[ViewDo.Length..]); return OpAnswer.Yes;
            case var _ when id.StartsWith(EngineDo, StringComparison.Ordinal) && PickEngine(id[EngineDo.Length..].Split(':')): break;
            default: return await base.DoAsync(id, row).ConfigureAwait(true);
        }
        Make();
        Redraw();
        return OpAnswer.Yes;
    }

    private void Keep(string key, JsonNode? value) => Shell.Keep(key, value!);

    internal static string ResourceMonitorExe => Path.Combine(Path.GetDirectoryName(TaskMgrFeature.WindowsTaskMgrExe)!, "resmon.exe");

    /// The other places keep what they show now: only the chosen one changes.
    private bool PickEngine(string[] at)
    {
        if (Here?.Facts is not PerfGpu g || at.Length != 2 || !int.TryParse(at[0], out int slot) || !int.TryParse(at[1], out int engine)
            || slot is < 0 or > 3 || engine < 0 || engine >= g.Engines.Count) return false;
        var names = Enumerable.Range(0, Math.Max(slot + 1, PerfSpec.Slots(g, false))).Select(i => i == slot ? g.Engines[engine].Name
            : _choices.Engines.GetValueOrDefault(g.Id) is { } was && i < was.Count && was[i] is { } name ? name : i < g.Engines.Count ? g.Engines[i].Name : null).ToArray();
        _choices = _choices with { Engines = new Dictionary<string, IReadOnlyList<string?>>(_choices.Engines) { [g.Id] = names } };
        Keep("perf.gpuEng", new JsonObject(_choices.Engines.Select(e =>
            KeyValuePair.Create(e.Key, (JsonNode?)new JsonArray(e.Value.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray())))));
        return true;
    }

    private async ValueTask<OpAnswer> CopyAsync()
    {
        if (Pane is not { } pane) return OpAnswer.No("Nothing was copied: the performance numbers have not arrived yet.");
        return await Shell.OutsideAsync(Outside.Copy, pane.Copy(), "Nothing was copied").ConfigureAwait(true);
    }
}
