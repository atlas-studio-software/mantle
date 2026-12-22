using System.IO;

namespace Mantle.UiTests;

/// <summary>What a test instance has written to its log so far (BarApp starts each profile in a folder of its own).</summary>
internal static class AppLog
{
    public static string Of(BarApp app) => FrameProbe.Log(Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile));
}
