using System.IO;

namespace Mantle.UiTests;

/// <summary>What a test instance has written to its own log so far (BarApp gives each profile a data folder of its own;
/// native-log.txt is only the bench's mirror of it).</summary>
internal static class AppLog
{
    public static string Of(BarApp app)
    {
        string file = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile, "mantle-native.log");
        try
        {
            using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(f);
            return r.ReadToEnd();
        }
        catch (IOException e) { return $"(the app's log could not be read: {e.Message})"; }
    }
}
