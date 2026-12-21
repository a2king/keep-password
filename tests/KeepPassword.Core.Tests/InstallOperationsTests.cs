using KeepPassword.Core.Browser;
using KeepPassword.Core.Install;

namespace KeepPassword.Core.Tests;

public class InstallOperationsTests
{
    [Theory]
    [InlineData(false, false, "https://chromewebstore.google.com/detail/keep-password/ecbikdbafaiflkgkniadmgeoklaaadfd?hl=zh-CN")]
    [InlineData(true, false, "https://microsoftedge.microsoft.com/addons/detail/lbkhkkkmnbhnnmimhadmjappokdfkpgd")]
    [InlineData(false, true, "chrome://extensions/shortcuts")]
    [InlineData(true, true, "edge://extensions/shortcuts")]
    public void ExtensionLinks_TargetOnlyTheRequestedBrowser(bool edge, bool shortcuts, string url)
    {
        Assert.Equal(url, shortcuts ? BrowserExtensionLinks.ShortcutAddress(edge) : BrowserExtensionLinks.StoreAddress(edge));
        var start = BrowserExtensionLinks.CreateStartInfo(edge, shortcuts);
        if (OperatingSystem.IsWindows() && start is null) return; // Browser not installed.
        Assert.NotNull(start);
        Assert.False(start.UseShellExecute);
        Assert.Equal(url, start.ArgumentList[^1]);
        if (OperatingSystem.IsWindows())
            Assert.Equal(edge ? "msedge.exe" : "chrome.exe", Path.GetFileName(start.FileName));
        else if (OperatingSystem.IsMacOS())
            Assert.Equal(edge ? "com.microsoft.edgemac" : "com.google.Chrome", start.ArgumentList[1]);
        else
            Assert.Equal(edge ? "microsoft-edge" : "google-chrome", start.FileName);
    }

    [Fact]
    public void InstallFromDirectory_OverwritesAndRemovesStaleFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "keep-password-tests", Guid.NewGuid().ToString("n"));
        var source = Path.Combine(root, "source");
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(source, "lib"));
        File.WriteAllText(Path.Combine(source, "KeepPassword.exe"), "new-exe");
        File.WriteAllText(Path.Combine(source, "使用说明.txt"), "readme");
        File.WriteAllText(Path.Combine(source, "lib", "a.dll"), "new-a");
        Directory.CreateDirectory(Path.Combine(target, "lib"));
        File.WriteAllText(Path.Combine(target, "KeepPassword.exe"), "old-exe");
        File.WriteAllText(Path.Combine(target, "old.dll"), "stale");
        File.WriteAllText(Path.Combine(target, "lib", "a.dll"), "old-a");
        File.WriteAllText(Path.Combine(target, "lib", "gone.dll"), "stale-lib");

        InstallOperations.InstallFromDirectory(source, target, new InstallOptions
        {
            CreateStartMenuShortcut = false,
            CreateDesktopShortcut = false,
            LaunchAfterInstall = false,
            RegisterWithSystem = false
        });

        Assert.Equal("new-exe", File.ReadAllText(Path.Combine(target, "KeepPassword.exe")));
        Assert.Equal("new-a", File.ReadAllText(Path.Combine(target, "lib", "a.dll")));
        Assert.Equal("readme", File.ReadAllText(Path.Combine(target, "使用说明.txt")));
        Assert.False(File.Exists(Path.Combine(target, "old.dll")));
        Assert.False(File.Exists(Path.Combine(target, "lib", "gone.dll")));
    }

    [Fact]
    public void Install_ReportsSingleMonotonicProgressWithFileLog()
    {
        var root = Path.Combine(Path.GetTempPath(), "keep-password-tests", Guid.NewGuid().ToString("n"));
        var zipPath = Path.Combine(root, "payload.zip");
        Directory.CreateDirectory(root);
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "KeepPassword.exe", "lib/a.dll", "lib/b.dll" })
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(new string('x', 2048));
            }
        }

        var reports = new List<InstallProgress>();
        var progress = new InlineProgress(reports.Add);
        var extract = Path.Combine(root, "extract");
        using (var stream = File.OpenRead(zipPath))
        {
            InstallOperations.ExtractZip(stream, extract, progress);
        }

        InstallOperations.InstallFromDirectory(extract, Path.Combine(root, "target"), new InstallOptions { RegisterWithSystem = false }, progress);

        var percents = reports.Select(item => item.Percent).ToList();
        Assert.Equal(percents.OrderBy(value => value), percents);
        Assert.Equal(100, percents[^1]);
        Assert.True(percents[0] <= InstallOperations.ExtractEnd);
        Assert.Equal(3, reports.Count(item => item.Log?.StartsWith("解压", StringComparison.Ordinal) == true));
        Assert.Equal(3, reports.Count(item => item.Log?.StartsWith("复制", StringComparison.Ordinal) == true));
        Assert.Contains(reports, item => item.Log == "解压  lib/a.dll  (2.0 KB)");
    }

    private sealed class InlineProgress(Action<InstallProgress> report) : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => report(value);
    }

    [Fact]
    public void AllowedOrigins_AlwaysIncludesStoreExtensionAndKeepsOtherIds()
    {
        var origins = NativeHostRegistration.AllowedOrigins(
        [
            "chrome-extension://abcdefghijklmnopabcdefghijklmnop/",
            "chrome-extension://REPLACE_WITH_EXTENSION_ID/",
            "https://example.com/",
            "chrome-extension://" + BrowserExtensionLinks.EdgeCrxId + "/"
        ]);

        Assert.Equal(
            [
                "chrome-extension://" + BrowserExtensionLinks.EdgeCrxId + "/",
                "chrome-extension://ecbikdbafaiflkgkniadmgeoklaaadfd/",
                "chrome-extension://" + BrowserExtensionLinks.SideloadExtensionId + "/",
                "chrome-extension://abcdefghijklmnopabcdefghijklmnop/"
            ],
            origins);
    }

    [Fact]
    public void ExtensionIdForPath_MatchesEdgeUnpackedInstall()
    {
        const string path = @"C:\Users\PC\AppData\Local\Microsoft\Edge\User Data\Default\UnpackedExtensions\KeepPassword-Edge-Extension-v0.8.1_61888_323497420";
        Assert.Equal("liclplkejbafhnncmaimeljddjbbkklo", NativeHostRegistration.ExtensionIdForPath(path));
    }

    [Fact]
    public void ExtensionIdForPublicKey_MatchesPackagedManifest()
    {
        var manifestPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extension", "manifest.json"));
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));
        var key = document.RootElement.GetProperty("key").GetString();
        Assert.Equal(BrowserExtensionLinks.SideloadExtensionId, NativeHostRegistration.ExtensionIdForPublicKey(key!));
    }

    [Fact]
    public void IsFileInUseException_DetectsSharingViolationMessage()
    {
        var locked = new IOException(
            "The process cannot access the file 'Avalonia.Base.dll' because it is being used by another process.");
        Assert.True(InstallOperations.IsFileInUseException(locked));
        Assert.True(InstallOperations.IsFileInUseException(new InvalidOperationException("wrap", locked)));
        Assert.False(InstallOperations.IsFileInUseException(new IOException("disk full")));
        Assert.False(InstallOperations.IsFileInUseException(null));
    }

    [Fact]
    public void FindRunningProductProcesses_IgnoresUnrelatedDirectory()
    {
        var missing = Path.Combine(Path.GetTempPath(), "keep-password-tests", Guid.NewGuid().ToString("n"), "empty-install");
        Directory.CreateDirectory(missing);
        var found = InstallOperations.FindRunningProductProcesses(missing);
        Assert.Empty(found);
    }

    [Fact]
    public void ResolveExistingInstall_RequiresInstalledExecutable()
    {
        var install = Path.Combine(Path.GetTempPath(), "keep-password-tests", Guid.NewGuid().ToString("n"), "Keep Password");
        Directory.CreateDirectory(install);

        Assert.Null(InstallOperations.ResolveExistingInstall(null, "0.2.2", true, true));
        Assert.Null(InstallOperations.ResolveExistingInstall("   ", "0.2.2", true, true));
        Assert.Null(InstallOperations.ResolveExistingInstall(install, "0.2.2", true, true));
        Assert.Null(InstallOperations.ResolveExistingInstall(Path.Combine(install, "missing"), "0.2.2", true, true));

        File.WriteAllText(Path.Combine(install, InstallConstants.AppExecutableName()), "x");
        var existing = InstallOperations.ResolveExistingInstall("  " + install + "  ", " 0.2.2 ", true, false);
        Assert.NotNull(existing);
        Assert.Equal(Path.GetFullPath(install), existing.Directory);
        Assert.Equal("0.2.2", existing.Version);
        Assert.True(existing.HasStartMenuShortcut);
        Assert.False(existing.HasDesktopShortcut);
        Assert.Null(InstallOperations.ResolveExistingInstall(install, "", false, false)!.Version);
    }

    [Fact]
    public void Uninstall_CanKeepOrDeleteCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "keep-password-tests", Guid.NewGuid().ToString("n"));
        var install = Path.Combine(root, "install");
        var cache = Path.Combine(root, "cache");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(install, "KeepPassword.exe"), "x");
        File.WriteAllText(Path.Combine(cache, "vault.kpvault"), "vault");

        InstallOperations.Uninstall(install, deleteCache: false, unregisterFromSystem: false);
        if (OperatingSystem.IsWindows())
        {
            var removed = false;
            for (var i = 0; i < 25 && !removed; i++)
            {
                Thread.Sleep(200);
                removed = !Directory.Exists(install);
            }

            Assert.True(removed);
        }
        else
        {
            Assert.False(Directory.Exists(install));
        }

        Assert.True(File.Exists(Path.Combine(cache, "vault.kpvault")));
    }
}
