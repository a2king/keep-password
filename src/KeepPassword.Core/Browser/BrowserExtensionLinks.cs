using System.Diagnostics;

namespace KeepPassword.Core.Browser;

/// <summary>商店扩展和本地侧载扩展的标识。</summary>
public static class BrowserExtensionLinks
{
    public const string ChromeStoreExtensionId = "ecbikdbafaiflkgkniadmgeoklaaadfd";
    public const string ChromeStoreUrl =
        "https://chromewebstore.google.com/detail/keep-password/" + ChromeStoreExtensionId + "?hl=zh-CN";
    public const string EdgeCrxId = "lbkhkkkmnbhnnmimhadmjappokdfkpgd";

    /// <summary>安装包里的扩展带固定公钥，本地安装的 ID 不随目录变化。</summary>
    public const string SideloadExtensionId = "bibdfccmihfikkeofkdelgkafliopchk";
    public const string EdgeStoreId = "0RDCKGQT5LVS";
    public const string EdgeProductId = "86f41962-78cf-4dae-a65f-19bd2bad5e8a";

    public const string EdgeStoreUrl =
        "https://microsoftedge.microsoft.com/addons/detail/lbkhkkkmnbhnnmimhadmjappokdfkpgd";

    /// <summary>私有扩展：需通过商店页连接/邀请后才能打开。</summary>
    public const bool EdgeStoreIsPrivate = true;

    internal static ProcessStartInfo? CreateStartInfo(bool edge, bool shortcuts)
    {
        var start = new ProcessStartInfo { UseShellExecute = false };
        if (OperatingSystem.IsWindows())
        {
            var executable = edge ? "msedge.exe" : "chrome.exe";
            var relative = edge ? @"Microsoft\Edge\Application" : @"Google\Chrome\Application";
            var folders = new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86 };
            var path = folders.Select(Environment.GetFolderPath).Where(folder => folder.Length > 0)
                .Select(folder => Path.Combine(folder, relative, executable)).FirstOrDefault(File.Exists);
            if (path is null) return null;
            start.FileName = path;
        }
        else if (OperatingSystem.IsMacOS())
        {
            start.FileName = "/usr/bin/open";
            start.ArgumentList.Add("-b");
            start.ArgumentList.Add(edge ? "com.microsoft.edgemac" : "com.google.Chrome");
        }
        else
        {
            start.FileName = edge ? "microsoft-edge" : "google-chrome";
        }

        start.ArgumentList.Add(shortcuts ? ShortcutAddress(edge) : StoreAddress(edge));
        return start;
    }

    public static string StoreAddress(bool edge) => edge ? EdgeStoreUrl : ChromeStoreUrl;
    public static string ShortcutAddress(bool edge) => edge ? "edge://extensions/shortcuts" : "chrome://extensions/shortcuts";

    public static bool TryOpen(bool edge, bool shortcuts = false)
    {
        try
        {
            var start = CreateStartInfo(edge, shortcuts);
            if (start is null) return false;
            using var process = Process.Start(start);
            if (process is null) return false;
            // macOS open may start successfully even when the requested bundle is missing.
            if (OperatingSystem.IsMacOS() && process.WaitForExit(1000)) return process.ExitCode == 0;
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
