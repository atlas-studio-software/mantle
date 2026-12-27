using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Helper;

namespace Mantle.Core.Tests.Features.TaskManager.Helper;

/// <summary>A made-up PC for <see cref="AdminHelper"/>: files in a dictionary, programs that only say what would have
/// started, and the helper's side of the pipe. Nothing here touches Windows.</summary>
internal sealed class FakeAdminOs : IAdminHelperOs
{
    public const string Install = @"C:\Admin\Elevated", Shake = @"C:\Data\handshake.json", Kit = @"C:\Kit";
    public static AdminHelperPaths Paths { get; } = new(Install, Shake, Kit, "schtasks", "powershell");

    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ProgramRun> Runs { get; } = new();
    public List<FakeLine> Lines { get; } = new();
    public int Pid => 4242;
    public string? NoWrite { get; set; }
    /// What a program answers; the default is a yes from everything and nothing changed.
    public Func<ProgramRun, ProgramEnd> Run { get; set; } = _ => new(0);
    /// Tries to connect that find nobody, before one does. -1 = nobody ever.
    public int Closed { get; set; }
    /// The helper's answers: a whole line for one question, or null for silence.
    public Func<JsonObject, string?> Answer { get; set; } = o => $$"""{"id":{{o["id"]}},"ok":true,"result":{"ok":true} }""";
    /// The helper's word on who comes in, or null = come in.
    public Func<JsonObject, string?> Greet { get; set; } = _ => null;

    public void SetUp(string version = AdminHelper.Expected)
    {
        Files[Path.Combine(Install, "mantle.elevated.exe")] = "";
        Files[Path.Combine(Install, "version.txt")] = version + "\r\n";
    }

    public void PutKit(string version = AdminHelper.Expected)
    {
        Files[Path.Combine(Kit, "tools", "mantle-elevated-setup.ps1")] = "";
        Files[Path.Combine(Kit, "sidecar", "elevated", "VERSION")] = version + "\n";
        Files[Path.Combine(Kit, "sidecar", "elevated", "bin", "mantle.elevated.exe")] = "";
    }

    public int Starts => Runs.Count(r => r.File == "schtasks");
    public IEnumerable<ProgramRun> Asked => Runs.Where(r => r.Elevated);
    public FakeLine Last => Lines[^1];

    public bool Exists(string path) => Files.ContainsKey(path);
    public string? Read(string path) => Files.GetValueOrDefault(path);
    public void Delete(string path) => Files.Remove(path);
    public string? WriteNew(string path, string text) { if (NoWrite is null) Files[path] = text; return NoWrite; }
    public ValueTask<ProgramEnd> RunAsync(ProgramRun run) { Runs.Add(run); return new(Run(run)); }

    public ValueTask<IAdminLine?> ConnectAsync(string pipe)
    {
        Xunit.Assert.Equal("Mantle.Elevated", pipe);
        if (Closed != 0) { if (Closed > 0) Closed--; return new((IAdminLine?)null); }
        var line = new FakeLine(this);
        Lines.Add(line);
        return new(line);
    }
}

internal sealed class FakeLine(FakeAdminOs os) : IAdminLine
{
    private readonly Queue<string?> _out = new();
    private TaskCompletionSource<string?>? _reader;
    public List<JsonObject> Got { get; } = new();
    public bool Gone { get; private set; }
    public string? NoSend { get; set; }

    public ValueTask<string?> WriteAsync(string line)
    {
        if (NoSend is not null) return new(NoSend);
        var o = JsonNode.Parse(line)!.AsObject();
        Got.Add(o);
        // like the real one: the file is read once, at the greeting, and goes
        if (o.ContainsKey("hello")) { if (os.Greet(o) is { } no) Say(no); os.Files.Remove(FakeAdminOs.Shake); }
        else if (os.Answer(o) is { } text) Say(text);
        return new((string?)null);
    }

    /// The helper says a line; null = it closes.
    public void Say(string? line) { if (_reader is { } r) { _reader = null; r.TrySetResult(line); } else _out.Enqueue(line); }

    public ValueTask<string?> ReadAsync()
    {
        if (_out.TryDequeue(out var l)) return new(l);
        _reader = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new(_reader.Task);
    }

    public void Dispose() { Gone = true; Say(null); }
}
