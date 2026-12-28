using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using KeepPassword.App.Platform.Mac;
using KeepPassword.App.Views;
using KeepPassword.Core.Browser;
using State = KeepPassword.App.Platform.Mac.MacBrowserRegistration.State;

namespace KeepPassword.App.Tests;

public sealed class MacBrowserRegistrationTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("kp-browser-").FullName;
    private string Manifest(string browser) => Path.Combine(_home, "Library", "Application Support", browser,
        "NativeMessagingHosts", "com.keeppassword.host.json");
    private string Chrome => Manifest("Google/Chrome");
    private string Edge => Manifest("Microsoft Edge");
    private MacBrowserRegistration Registration => new(_home, "/usr/bin/true");

    [Fact]
    public void CreatesRepairsAndSkipsUnchangedManifests()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.Equal(State.Invalid, Registration.Check(false).Chrome);
        Assert.False(File.Exists(Chrome));
        var first = Registration.Check(true);
        Assert.Equal(State.Repaired, first.Chrome);
        Assert.Equal(State.Repaired, first.Edge);
        foreach (var path in new[] { Chrome, Edge })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            Assert.Equal("/usr/bin/true", root.GetProperty("path").GetString());
            Assert.Equal("com.keeppassword.host", root.GetProperty("name").GetString());
            Assert.Equal("stdio", root.GetProperty("type").GetString());
            var origins = root.GetProperty("allowed_origins").EnumerateArray().Select(x => x.GetString()).ToArray();
            Assert.Contains($"chrome-extension://{BrowserExtensionLinks.ChromeStoreExtensionId}/", origins);
            Assert.Contains($"chrome-extension://{BrowserExtensionLinks.SideloadExtensionId}/", origins);
            if (path == Edge) Assert.Contains($"chrome-extension://{BrowserExtensionLinks.EdgeCrxId}/", origins);
            Assert.Equal(path == Edge ? 3 : 2, origins.Length);
        }
        File.SetLastWriteTimeUtc(Chrome, DateTime.UtcNow.AddDays(-2));
        var time = File.GetLastWriteTimeUtc(Chrome);
        File.WriteAllText(Edge, "{");
        var next = Registration.Check(true);
        Assert.Equal(State.Ready, next.Chrome);
        Assert.Equal(time, File.GetLastWriteTimeUtc(Chrome));
        Assert.Equal(State.Repaired, next.Edge);
        Assert.Equal(State.Repaired, new MacBrowserRegistration(_home, "/usr/bin/false").Check(true).Chrome);
        Assert.Equal(State.MissingHost, new MacBrowserRegistration(_home, "/missing-host").Check(true).Chrome);
        Assert.Equal(State.TemporaryApp, new MacBrowserRegistration(_home, "/Volumes/Test/app").Check(true).Chrome);
        Assert.Contains("/usr/bin/false", File.ReadAllText(Chrome));
    }

    [Fact]
    public void OneBrokenDirectoryDoesNotBlockTheOtherBrowser()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Directory.CreateDirectory(Chrome);
        var state = Registration.Check(true);
        Assert.Equal(State.Inaccessible, state.Chrome);
        Assert.Equal(State.Repaired, state.Edge);
    }

    [AvaloniaFact]
    public void RepairButtonAndContactAreIndependent()
    {
        var view = new SettingsView { BrowserRegistration = Registration };
        view.FindControl<TextBox>("SettingsSearchBox")!.Text = "Chrome";
        Assert.Equal(OperatingSystem.IsMacOS(), view.FindControl<Border>("MacBrowserCard")!.IsVisible);
        if (!OperatingSystem.IsMacOS()) return;
        Assert.Contains("需要修复", view.FindControl<TextBlock>("ChromeRegistration")!.Text);
        view.FindControl<Button>("RepairBrowsers")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(State.Ready, Registration.Check(false).Edge);
        Assert.Contains("已修复", view.FindControl<TextBlock>("ChromeRegistration")!.Text);
        view.RecordBrowserContact("chrome");
        Assert.Contains("最近通信", view.FindControl<TextBlock>("ChromeContact")!.Text);
        Assert.Contains("尚未", view.FindControl<TextBlock>("EdgeContact")!.Text);
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);
}
