using System.Diagnostics;
using Avalonia.Interactivity;
using KeepPassword.App.Services;

namespace KeepPassword.App.Views;

public partial class SettingsView
{
    internal Action? ManageTouchId { get; set; }
    private bool _loadingTouchId;

    internal void RefreshTouchId()
    {
        if (!OperatingSystem.IsMacOS() || _session is not { IsUnlocked: true } session) return;
        var path = session.VaultPath;
        var enabled = DeviceUnlock.Enabled(path);
        _loadingTouchId = true;
        try
        {
            TouchIdCard.IsVisible = true;
            TouchIdStatus.Text = enabled
                ? "快捷搜索和浏览器插件优先使用 Touch ID。取消或不可用时，可改用短密钥。"
                : "用指纹解锁此保险库。首次启用需输入短密钥，并按系统提示验证指纹。";
            TouchIdManage.Content = enabled ? "停用…" : "启用 Touch ID…";
            TouchIdOptions.IsVisible = enabled;
            TouchIdLaunch.IsChecked = DeviceUnlock.AutoPrompt(path, false);
            TouchIdReturn.IsChecked = DeviceUnlock.AutoPrompt(path, true);
        }
        finally { _loadingTouchId = false; }
    }

    private void OnTouchIdOption(object? sender, RoutedEventArgs e)
    {
        if (_loadingTouchId || !OperatingSystem.IsMacOS() || _session is not { IsUnlocked: true } session) return;
        try { DeviceUnlock.SetAutoPrompt(session.VaultPath, TouchIdLaunch.IsChecked == true, TouchIdReturn.IsChecked == true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RefreshTouchId();
            SecurityStatus.Text = "未能保存 Touch ID 偏好，请检查本机存储权限。";
        }
    }

    private void OnManageTouchId(object? sender, RoutedEventArgs e) => ManageTouchId?.Invoke();
    private void OnOpenTouchIdSettings(object? sender, RoutedEventArgs e) => OpenTouchIdSettings();

    internal void OpenTouchIdSettings()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var pane = OperatingSystem.IsMacOSVersionAtLeast(13)
            ? "com.apple.Touch-ID-Settings.extension" : "com.apple.preference.touchid";
        try
        {
            using var process = Process.Start(new ProcessStartInfo("/usr/bin/open")
                { ArgumentList = { "x-apple.systempreferences:" + pane }, UseShellExecute = false });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SecurityStatus.Text = "请手动打开「系统设置 → 触控 ID 与密码」并添加指纹。";
        }
    }
}
