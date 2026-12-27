using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Tests.Features.TaskManager.Helper;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Helper;

// Who may talk to the administrator helper: the very rule it runs (sidecar/elevated/ClientImage.cs, linked), and that
// the other checks are still in front of it.
public sealed class ClientImageTests
{
    private const string U = @"C:\Users\you", Native = U + @"\AppData\Local\MantleNative";
    private static readonly string[] Roots = { U + @"\mantle-live", U + @"\mantle", U + @"\mantle-wt" };

    [Theory]
    [InlineData(U + @"\mantle-live\sidecar\bin\Mantle.Sidecar.exe")]
    [InlineData(U + @"\mantle-live\node_modules\electron\dist\electron.exe")]
    [InlineData(U + @"\mantle\node_modules\electron\dist\electron.exe")]
    [InlineData(U + @"\mantle-wt\a\node_modules\electron\dist\electron.exe")]
    [InlineData(U + @"\mantle-wt\a\native\out\MantleNative.exe")]
    [InlineData(U + @"\MANTLE-LIVE\mantlenative.EXE")]
    [InlineData(Native + @"\abc123\MantleNative.exe")]
    public void A_Mantle_in_a_folder_of_its_own_is_let_in(string image)
    {
        Assert.True(ClientImage.Allowed(image, Roots, new[] { Native }, out var why));
        Assert.Equal("", why);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe", "not a Mantle sidecar or Electron (cmd.exe)")]
    [InlineData(U + @"\mantle\evil.exe", "not a Mantle sidecar or Electron (evil.exe)")]
    [InlineData(U + @"\mantle\MantleNative.exe.exe", "not a Mantle sidecar or Electron (mantlenative.exe.exe)")]
    [InlineData(U + @"\Downloads\electron.exe", "not under a known Mantle folder")]
    [InlineData(U + @"\Downloads\MantleNative.exe", "not under a known Mantle folder")]
    [InlineData(U + @"\mantle-live-evil\MantleNative.exe", "not under a known Mantle folder")]
    [InlineData(U + @"\mantle-live\..\Downloads\MantleNative.exe", "not under a known Mantle folder")]
    [InlineData(U + @"\AppData\Local\MantleNative-evil\MantleNative.exe", "not under a known Mantle folder")]
    [InlineData(Native + @"\abc123\electron.exe", "not under a known Mantle folder")]          // the install folder is native's alone
    [InlineData(Native + @"\abc123\Mantle.Sidecar.exe", "not under a known Mantle folder")]
    [InlineData("", "could not read the connecting process's image path")]
    public void Anything_else_is_refused_with_why(string image, string words)
    {
        Assert.False(ClientImage.Allowed(image, Roots, new[] { Native }, out var why));
        Assert.Contains(words, why);
    }

    [Fact]
    public void Without_a_known_folder_nobody_is_let_in()
    {
        Assert.False(ClientImage.Allowed(U + @"\mantle\MantleNative.exe", System.Array.Empty<string>(), new[] { "" }, out _));
        Assert.False(ClientImage.Allowed(U + @"\mantle\electron.exe", null!, null!, out _));
    }

    // The helper cannot be started here, so its source is read: each check is there, in order, and each one refuses.
    [Fact]
    public void The_session_the_program_the_process_and_the_token_are_all_still_checked_before_anything_is_served()
    {
        var src = File.ReadAllText(Path.Combine(AdminHelperTests.Root(), "sidecar", "elevated", "Program.cs")).Replace("\r\n", "\n");
        string Body(string from, string to) => src[src.IndexOf(from, System.StringComparison.Ordinal)..src.IndexOf(to, System.StringComparison.Ordinal)];
        void InOrder(string text, params string[] parts)
        {
            var at = 0;
            foreach (var p in parts)
            {
                var next = text.IndexOf(p, at, System.StringComparison.Ordinal);
                Assert.True(next >= 0, "missing or out of order: " + p);
                at = next + p.Length;
            }
        }
        InOrder(Body("static string Authenticate(", "// Returns null if `image`"),
            "GetNamedPipeClientProcessId", "if (clientSession != ownSession)", "CheckClientImage(image, AllowedClientRoots(), NativeClientRoots())",
            "if (bad != null) return bad;", "ReadHandshake(out wantToken, out wantPid)", "wantPid != (int)clientPid", "TokenEquals(");
        InOrder(Body("static int RunPipeServer(", "static PipeSecurity BuildPipeSecurity()"),
            "Authenticate(server, testMode)", "if (why != null) {", "return 0;", "if (IsElevated && !testMode) {", "Privileges.EnableDebug()", "Serve(server, testMode)");
        Assert.Contains("File.Delete(path)", Body("static string ReadHandshake(", "// ------------------------------------------------------------------ line IO"));   // a token works once
        // only the helper is built with the privilege: the ordinary sidecar's list has no such file
        var sidecar = Path.Combine(AdminHelperTests.Root(), "sidecar");
        Assert.DoesNotContain(Directory.GetFiles(sidecar, "*.cs"), f => File.ReadAllText(f).Contains("SeDebugPrivilege"));
        Assert.DoesNotMatch(new Regex(@"Privileges\.cs"), string.Concat(Directory.GetFiles(sidecar, "*.ps1").Select(File.ReadAllText)));
    }
}
