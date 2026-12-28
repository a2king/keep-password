using Avalonia.Interactivity;
using KeepPassword.App.Platform.Mac;
using State = KeepPassword.App.Platform.Mac.MacBrowserRegistration.State;

namespace KeepPassword.App.Views;

public partial class SettingsView
{
    internal MacBrowserRegistration? BrowserRegistration { get; set; }

    private void OnRepairBrowsers(object? sender, RoutedEventArgs e)
    {
        if (OperatingSystem.IsMacOS()) RefreshBrowserRegistration(true);
    }

    private void RefreshBrowserRegistration(bool repair)
    {
        var result = (BrowserRegistration ?? MacBrowserRegistration.Current).Check(repair);
        MacBrowserCard.IsVisible = ChromeRegistration.IsVisible = EdgeRegistration.IsVisible = true;
        ChromeRegistration.Text = Describe(result.Chrome);
        EdgeRegistration.Text = Describe(result.Edge);
        BrowserRepairHint.Text = result.Chrome switch
        {
            State.MissingHost => "找不到可执行的通信组件，请重新安装完整的 Keep Password。",
            State.TemporaryApp => "请先将 Keep Password 拖到「应用程序」，再从那里启动。",
            _ when result.Chrome == State.Inaccessible || result.Edge == State.Inaccessible =>
                "部分配置无法访问，请检查当前用户对浏览器配置目录的读写权限后重试。",
            _ when result.Chrome == State.Invalid || result.Edge == State.Invalid =>
                "检测到缺失或失效的配置。点击修复后，请重新打开浏览器扩展。",
            _ when repair => "已检查两个浏览器的配置。请点击浏览器中的扩展图标，查看下方最近通信时间。",
            _ => "启动时自动检查并修复配置。点击浏览器中的扩展图标，可在下方查看最近通信时间。"
        };
        static string Describe(State state) => state switch
        {
            State.Ready => "通信配置正常",
            State.Repaired => "通信配置已修复",
            State.Invalid => "通信配置需要修复",
            State.Inaccessible => "无法访问通信配置",
            _ => "通信组件不可用"
        };
    }
}
