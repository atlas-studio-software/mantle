using System;
using Mantle.Core.Features.LookAway;
using Xunit;

namespace Mantle.Core.Tests.Features.LookAway;

/// The microphone's record is counted as the camera's is; the real one is never read here.
public class MicrophoneUseTests
{
    const string Own = @"C:\apps\own\own.exe", OwnKey = "C:#apps#own#own.exe";

    static CameraUse.Entry Runs(string key, bool packaged = false) => new(key, packaged, 100, 0);
    static CameraUse.Entry Ended(string key) => new(key, false, 100, 200);

    [Fact]
    public void ItIsTheMicrophonesOwnRecord()
    {
        Assert.Equal("microphone", CameraUse.Microphone);
        Assert.Equal("webcam", CameraUse.Webcam);
        Assert.EndsWith(@"\ConsentStore\", CameraUse.Records, StringComparison.Ordinal);
    }

    [Fact]
    public void InUseIsAnybodysUseAlsoOurOwn()
    {
        Assert.True(CameraUse.Count(new[] { Runs("a.package", true) }, Own).InUse);
        Assert.True(CameraUse.Count(new[] { Runs("C:#apps#call.exe") }, Own).InUse);
        Assert.True(CameraUse.Count(new[] { Runs(OwnKey) }, Own).InUse);
        Assert.False(CameraUse.Count(new[] { Ended("C:#apps#call.exe"), Ended(OwnKey) }, Own).InUse);
        Assert.False(CameraUse.Count(Array.Empty<CameraUse.Entry>(), Own).InUse);
        // never started, or Windows wrote no end at all: not a use
        Assert.False(CameraUse.Count(new CameraUse.Entry[] { new("a", true, 0, 0), new("b", true, 100, -1) }, Own).InUse);
    }

    [Fact]
    public void ARecordThatCannotBeReadIsNotKnown() => Assert.Null(new CameraUse(0, false, "Windows keeps no record of it").InUse);
}
