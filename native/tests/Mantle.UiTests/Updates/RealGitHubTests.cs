using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Mantle.Core.Features.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Updates;

/// <summary>
/// The one test that asks the real GitHub: the latest release is read as Mantle reads it, and its installer is fetched by the
/// very code an installed Mantle uses (address, redirects, size, sum). In the cloud only. The file is measured and deleted; it
/// is never started.
/// </summary>
[TestClass]
public class RealGitHubTests
{
    [TestMethod]
    [Timeout(900000)]
    public async Task The_latest_release_is_read_and_its_installer_comes_whole()
    {
        LiveShell.CloudOnly();          // before anything is asked for
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var (view, save) = await UpdateCheck.RunAsync(new UpdateNet(), new UpdateSource(), UpdateCache.Empty, "0.0.1",
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), TimeZoneInfo.Local, stop.Token);
        if (view.RetryAt != null) Assert.Inconclusive(view.Reason);          // the runner's address is shared, and so is its limit
        Assert.AreEqual(UpdateStatus.Available, view.Status, "the look says: " + view.Reason);
        UpdateRelease? release = save?.Release;
        Assert.IsNotNull(release, "the look came back without a release");
        Assert.IsNull(release.NoSum, "Mantle would not fetch it: " + release.NoSum);

        string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-real-github-" + Guid.NewGuid().ToString("N"));
        try
        {
            var took = Stopwatch.StartNew();
            UpdateFetched got = await new UpdateDownload(new UpdateSource()).FetchAsync(release, new UpdateFolder(dir), stop.Token);
            took.Stop();
            Assert.IsTrue(got.Ok, got.Stopped ? "it was not done in 12 minutes" : "the download failed: " + got.Why);
            string[] left = Directory.GetFiles(dir).Select(f => Path.GetFileName(f)).ToArray();
            CollectionAssert.AreEqual(new[] { UpdateSource.Installer }, left, "in the folder: " + string.Join(", ", left));

            string file = Path.Combine(dir, UpdateSource.Installer), sum;
            long size;
            await using (var s = File.OpenRead(file))
            {
                size = s.Length;
                sum = Convert.ToHexStringLower(await SHA256.HashDataAsync(s, stop.Token));
            }
            Assert.AreEqual(release.Size!.Value, size, "the size on the disk is not the one GitHub lists");
            Assert.AreEqual(release.Sha256, sum, "the sum of the file on the disk is not the one GitHub lists");
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"real GitHub: {release.Tag}, {size} bytes, sha256 {sum}, fetched in {took.Elapsed.TotalSeconds:0.0} s"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
