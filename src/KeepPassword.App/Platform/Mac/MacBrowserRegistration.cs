using System.Text.Json;
using KeepPassword.Core.Browser;
using KeepPassword.Core.Install;

namespace KeepPassword.App.Platform.Mac;

internal sealed class MacBrowserRegistration(string home, string host)
{
    internal enum State { Ready, Repaired, Invalid, Inaccessible, MissingHost, TemporaryApp }
    internal record Result(State Chrome, State Edge);

    internal static MacBrowserRegistration Current => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Path.Combine(AppContext.BaseDirectory, "KeepPassword.NativeHost"));

    internal Result Check(bool repair)
    {
        if (!OperatingSystem.IsMacOS() || !Path.IsPathFullyQualified(home))
            return new(State.Inaccessible, State.Inaccessible);
        // Running directly from a DMG or a quarantined location must not break an installed copy.
        if (host.StartsWith("/Volumes/", StringComparison.Ordinal) ||
            host.Contains("/AppTranslocation/", StringComparison.Ordinal))
            return new(State.TemporaryApp, State.TemporaryApp);
        try
        {
            if (!File.Exists(host) || (File.GetUnixFileMode(host) & UnixFileMode.UserExecute) == 0)
                return new(State.MissingHost, State.MissingHost);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(State.MissingHost, State.MissingHost);
        }

        return new(CheckBrowser("Google/Chrome", false, repair), CheckBrowser("Microsoft Edge", true, repair));
    }

    private State CheckBrowser(string browser, bool edge, bool repair)
    {
        var directory = Path.Combine(home, "Library", "Application Support", browser, "NativeMessagingHosts");
        var path = Path.Combine(directory, InstallConstants.NativeHostName + ".json");
        // Edge can also install the Chrome Web Store version.
        var ids = new List<string> { BrowserExtensionLinks.ChromeStoreExtensionId, BrowserExtensionLinks.SideloadExtensionId };
        if (edge) ids.Add(BrowserExtensionLinks.EdgeCrxId);
        var manifest = new
        {
            name = InstallConstants.NativeHostName,
            description = "Keep Password",
            path = host,
            type = "stdio",
            allowed_origins = ids.Select(id => $"chrome-extension://{id}/").ToArray()
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(manifest);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 16384 && File.ReadAllBytes(path).AsSpan().SequenceEqual(json))
                return State.Ready;
            if (!repair) return State.Invalid;
            Directory.CreateDirectory(directory);
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    file.Write(json);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
            return File.ReadAllBytes(path).AsSpan().SequenceEqual(json) ? State.Repaired : State.Inaccessible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return State.Inaccessible;
        }
    }
}
