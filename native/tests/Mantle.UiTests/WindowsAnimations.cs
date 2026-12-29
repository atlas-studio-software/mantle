using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>Windows' "Animation effects" on or off for one test, then as they were (never saved). The hosted runners have
/// them off, so a test that switched them off and then ON left every later test with a setting it did not start with.</summary>
internal sealed class WindowsAnimations : IDisposable
{
    const uint Get = 0x1042, Set = 0x1043;   // SPI_GETCLIENTAREAANIMATION, SPI_SETCLIENTAREAANIMATION
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, out int value, uint ini);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint param, IntPtr value, uint ini);

    readonly bool _was, _want;

    public WindowsAnimations(bool on)
    {
        Host.Guard();
        _want = on;
        Assert.IsTrue(SystemParametersInfoW(Get, 0, out int now, 0), "Windows did not say whether its animation effects are on");
        _was = now != 0;
        if (_was == _want) return;
        Put(_want);
        if (SystemParametersInfoW(Get, 0, out now, 0) && now != 0 == _want) return;
        Put(_was);
        Assert.Fail("Windows' animation effects could not be switched " + (_want ? "on" : "off") + " for this test");
    }

    static void Put(bool on) => SystemParametersInfoW(Set, 0, new IntPtr(on ? 1 : 0), 0);

    public void Dispose() { if (_was != _want) Put(_was); }
}
