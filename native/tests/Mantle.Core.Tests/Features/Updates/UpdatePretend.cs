using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Updates;

namespace Mantle.Core.Tests.Features.Updates;

// The PC an update is installed on, made up: a folder in memory, a download that opens no connection and a starter that starts
// nothing. All of it runs on the test's one thread, so nothing depends on how busy the PC is.

/// Mantle Update, in memory. Every step is written down in the order it came.
internal sealed class PretendFolder(List<string> steps) : IUpdateFolder
{
    public readonly Dictionary<string, string> Files = new();
    public (long Size, string Sum)? Setup;
    public bool Held, InUse;
    /// What the disk answers to a step ("write pending.json"), or null.
    public Func<string, Exception?>? Fault;

    public UpdatePending? Pending => Files.TryGetValue(UpdateFolder.Pending, out string? t) ? UpdatePending.Read(t) : null;

    void Step(string s)
    {
        steps.Add(s);
        if (Fault?.Invoke(s) is { } e) throw e;
    }

    public string Dir => @"X:\pretend";
    public long? Free() => null;
    public Stream NewPart() => throw new NotSupportedException();
    public void KeepPart() => throw new NotSupportedException();
    public void DropPart() => throw new NotSupportedException();
    public void DropSetup() { Step("drop setup"); Setup = null; }
    public Task<IDisposable?> HoldSetupAsync(long size, string sha256, CancellationToken stop)
    {
        Step("hold");
        if (Setup != (size, sha256)) return Task.FromResult<IDisposable?>(null);
        Held = true;
        return Task.FromResult<IDisposable?>(new Hold(this));
    }
    sealed class Hold(PretendFolder f) : IDisposable { public void Dispose() { f.Held = false; f.Step("release"); } }

    public string? Read(string name) { if (Fault?.Invoke("read " + name) is { } e) throw e; return Files.GetValueOrDefault(name); }
    public void Write(string name, string text) { Step("write " + name); Files[name] = text; }
    public void Remove(string name) { Step("remove " + name); Files.Remove(name); }
    public bool Clear()
    {
        Step("clear");
        if (InUse) return false;
        Files.Clear();
        Setup = null;
        return true;
    }
}

internal sealed class PretendDownload : IUpdateDownload
{
    public readonly List<string> Asked = new();
    public UpdateFetched Says = new();
    /// It takes until Done() is called or it is stopped.
    public bool Slow;
    TaskCompletionSource<UpdateFetched>? _under;
    Action? _keep;

    public Task<UpdateFetched> FetchAsync(UpdateRelease r, IUpdateFolder into, CancellationToken stop)
    {
        Asked.Add(r.Tag);
        void Keep() => ((PretendFolder)into).Setup = (r.Size!.Value, r.Sha256!);
        if (!Slow) { if (Says.Ok) Keep(); return Task.FromResult(Says); }
        var under = _under = new();
        _keep = Keep;
        stop.Register(() => Here(() => under.TrySetResult(new(Stopped: true))));
        return under.Task;
    }

    public void Done()
    {
        if (Says.Ok) _keep!();
        Here(() => _under!.TrySetResult(Says));
    }

    /// Who waits for it without the host thread goes on at once and on this thread, not on another one.
    static void Here(Action a)
    {
        var was = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { a(); } finally { SynchronizationContext.SetSynchronizationContext(was); }
    }
}

internal sealed class PretendPc
{
    public readonly List<string> Steps = new();
    public readonly PretendFolder Folder;
    public readonly PretendDownload Download = new();
    public readonly TaskCompletionSource Up = new();
    public readonly List<(string File, string Args, string Dir)> Started = new();
    public UpdateMoment Moment = UpdateMomentTests.Quiet;
    public Func<Task<UpdateMoment>>? Looks;
    public Func<Task> Finish = () => Task.CompletedTask;
    public Func<Task<string?>> Start = () => Task.FromResult<string?>(null);

    public PretendPc() => Folder = new PretendFolder(Steps);

    public UpdateParts Parts => new(Folder,
        () => { Steps.Add("moment"); return Looks?.Invoke() ?? Task.FromResult(Moment); },
        () => { Steps.Add("finish"); return Finish(); },
        (file, args, dir) => { Steps.Add("start"); Started.Add((file, args, dir)); return Start(); },
        Up.Task) { Off = static work => work(), Download = Download };
}
