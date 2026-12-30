using System;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Screenshot;

/// <summary>The screen recorder, as the capture overlay needs it: Record on + a selection hands the region over after the
/// overlay is gone. The feature works without one (Record is then off, with the reason).</summary>
public interface IRegionRecorder
{
    /// <summary>Can a recording start now. False = <see cref="Why"/> says why, in plain words.</summary>
    bool Available { get; }
    string? Why { get; }
    /// <summary>A recording is running: the screenshot chord stops it instead of starting a capture.</summary>
    bool Active { get; }
    event Action? Changed;
    /// <summary>Starts recording the picked region. Null = it started, or the recorder told the user itself why not; else why
    /// not, in plain words, for the caller to say.</summary>
    ValueTask<string?> StartAsync(PickResult region);
    /// <summary>Stops and saves it. Null = it stopped (or there was nothing to stop); else why it still records, in plain words,
    /// for the caller to say.</summary>
    ValueTask<string?> StopAsync(string why);
}
