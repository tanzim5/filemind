using System.Text.Json;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class UpdateServiceTests
{
    [Fact]
    public void ZipOnlyReleaseCannotReplaceMsiOrStoreInstall()
    {
        var zip = new UpdateInfo("1.0.0", "page", "archive", "hash", "");
        Assert.True(UpdateService.HasInstaller(InstallMode.Zip, zip));
        Assert.False(UpdateService.HasInstaller(InstallMode.Msi, zip));
        Assert.False(UpdateService.HasInstaller(InstallMode.Store, zip));
        Assert.False(UpdateService.HasInstaller(InstallMode.Msi, zip with { MsiUrl = "installer" }));
        Assert.True(UpdateService.HasInstaller(InstallMode.Msi, zip with { MsiUrl = "installer", MsiSha256 = "hash" }));
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task FailedCheckIsDistinctFromCurrentVersion()
    {
        using var http = new HttpClient(new OfflineHandler());
        Assert.Null(await UpdateService.CheckAsync(http, "0.18.0"));
        await Assert.ThrowsAsync<HttpRequestException>(() => UpdateService.CheckAsync(http, "0.18.0", reportFailure: true));
    }

    [Theory]
    [InlineData("0.99.0", "v0.99.1", true)]
    [InlineData("0.99.1", "v0.99.1", false)]
    [InlineData("0.99.1", "v0.99.2", true)]
    [InlineData("0.9.0", "v0.10.0", true)]
    [InlineData("0.10.0", "v0.9.9", false)]
    [InlineData("0.12.0", "0.12.0", false)]
    [InlineData("0.12.0", "v1.0.0", true)]
    [InlineData("0.12.0", "garbage", false)]
    [InlineData("0.12.0", "v0.12.0.1", true)]
    public void ComparesVersions(string current, string latest, bool newer) => Assert.Equal(newer, UpdateService.IsNewer(current, latest));

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Tanzim.FileMind_0.12.0.0_x64__abc\", InstallMode.Store)]
    [InlineData(@"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Tanzim.FileMind_x\FileMind", InstallMode.Winget)]
    [InlineData(@"D:\Tools\FileMind", InstallMode.Zip)]
    public void KnowsHowItWasInstalled(string dir, InstallMode mode) => Assert.Equal(mode, UpdateService.DetectMode(dir));

    [Fact] public void StoreMarkerDisablesExternalUpdatesOutsideWindowsApps()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "store-channel.txt"), "Store");
            Assert.Equal(InstallMode.Store, UpdateService.DetectMode(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact] public void ReadsTheLatestReleaseAndItsChecksum()
    {
        var json = """
        {"tag_name":"v0.12.0","html_url":"https://github.com/x/y/releases/tag/v0.12.0","body":"notes","prerelease":false,
         "assets":[{"name":"FileMind-Windows.zip","browser_download_url":"https://x/zip","digest":"sha256:ABCDEF"}]}
        """;
        using var doc = JsonDocument.Parse(json);
        var info = UpdateService.Parse(doc.RootElement, "0.11.0");
        Assert.NotNull(info);
        Assert.Equal("0.12.0", info!.Version);
        Assert.Equal("https://x/zip", info.ZipUrl);
        Assert.Equal("ABCDEF", info.Sha256);
        Assert.Null(UpdateService.Parse(doc.RootElement, "0.12.0"));
    }

    [Fact] public void FindsTheInstallerAndItsChecksum()
    {
        var json = """
        {"tag_name":"v0.16.0","html_url":"h","body":"","prerelease":false,"assets":[
         {"name":"FileMind-Windows.zip","browser_download_url":"https://x/zip","digest":"sha256:AA"},
         {"name":"FileMind-x64.msi","browser_download_url":"https://x/msi"},
         {"name":"FileMind-x64.msi.sha256","browser_download_url":"https://x/msi.sha256"}]}
        """;
        using var doc = JsonDocument.Parse(json);
        var info = UpdateService.Parse(doc.RootElement, "0.15.0")!;
        Assert.Equal("https://x/msi", info.MsiUrl);
        Assert.Equal("url:https://x/msi.sha256", info.MsiSha256);
    }

    [Fact] public void ChecksumMismatchIsDetected()
    {
        var f = Path.GetTempFileName();
        try
        {
            File.WriteAllText(f, "hello");
            // SHA-256("hello")
            Assert.True(UpdateService.VerifyHash(f, "2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824"));
            Assert.False(UpdateService.VerifyHash(f, "00"));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void BothUpdatePathsRequireMatchingTrustedPublisher()
    {
        foreach (var script in new[] { UpdateService.MsiScript, UpdateService.SwapScript })
        {
            Assert.Contains("Get-AuthenticodeSignature", script);
            Assert.Contains("$candidate.Status -ne 'Valid'", script);
            Assert.Contains("$candidate.SignerCertificate.Subject -cne $publisher.SignerCertificate.Subject", script);
        }
    }

    [Fact]
    public void MsiScript_relaunches_only_when_asked()
    {
        Assert.Contains("param($ProcId, $Msi, $Launch, $Exe)", UpdateService.MsiScript);
        Assert.Contains("if ($Launch -eq '1')", UpdateService.MsiScript);
    }

    private sealed class AssetHandler : HttpMessageHandler
    {
        public static readonly string Digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("asset"u8));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(
                request.RequestUri!.AbsolutePath.EndsWith(".sha256") ? Digest + "\n" : "asset") });
    }

    [Fact]
    public async Task StableAssetsVerifyBothFormatsAndRejectCorruption()
    {
        var release = JsonSerializer.SerializeToElement(new {
            tag_name = "v0.95.0", assets = new object[] {
                new { name = "FileMind-x64.msi", browser_download_url = "https://example.test/msi" },
                new { name = "FileMind-x64.msi.sha256", browser_download_url = "https://example.test/msi.sha256" },
                new { name = "FileMind-Windows.zip", browser_download_url = "https://example.test/zip", digest = "sha256:" + AssetHandler.Digest }
            }
        });
        Assert.Null(UpdateService.Parse(release, "0.95.0"));
        var info = Assert.IsType<UpdateInfo>(UpdateService.Parse(release, "0.9.0"));
        using var http = new HttpClient(new AssetHandler());
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var msi = await UpdateService.DownloadMsiAsync(http, info, dir.FullName, null, default);
            var zip = await UpdateService.DownloadAsync(http, info, dir.FullName, null, default);
            Assert.NotEqual(Path.GetDirectoryName(msi), Path.GetDirectoryName(zip));
            await Assert.ThrowsAsync<InvalidDataException>(() => UpdateService.DownloadAsync(http,
                info with { Sha256 = new string('0', 64) }, dir.FullName, null, default));
            Assert.Equal("asset", File.ReadAllText(zip));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("v0.95.0", true, false)]
    [InlineData("v0.95.0", false, true)]
    [InlineData("v0.95.0-rc", false, false)]
    public void IgnoreUnpublishedVersions(string tag, bool draft, bool prerelease) =>
        Assert.Null(UpdateService.Parse(JsonSerializer.SerializeToElement(new { tag_name = tag, draft, prerelease }), "0.18.0"));
}
