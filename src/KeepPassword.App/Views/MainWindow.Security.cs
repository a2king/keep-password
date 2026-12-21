using Avalonia.Controls;
using Avalonia.Platform.Storage;
using KeepPassword.App.Services;

namespace KeepPassword.App.Views;

public partial class MainWindow
{
    private bool _workingOnSecurity;

    private async void CheckBackup()
    {
        if (_workingOnSecurity || _session is not { IsUnlocked: true } session) return;
        _workingOnSecurity = true;
        try
        {
            var path = await SafeStoragePickers.PickOpenFileAsync(this, "验证加密备份",
                [new FilePickerFileType("加密备份") { Patterns = ["*.kpvault"] }], _pauseWatcher);
            if (path == null || _session != session || !session.IsUnlocked) return;
            var result = await Task.Run(() => session.InspectBackup(path));
            if (_session == session && session.IsUnlocked)
                await Dialogs.AlertAsync(this, "备份可以解密",
                    $"使用中 {result.Active} 条，归档 {result.Archived} 条，回收站 {result.Trashed} 条。按修改时间比较，本机有 {result.Pending} 条新增或更新的记录（含删除标记）。");
        }
        catch (Exception)
        {
            if (_session == session && session.IsUnlocked)
                await Dialogs.AlertAsync(this, "无法验证备份", "请选择本保险库导出的加密备份，检查文件权限、密钥和完整性。文件大小上限为 256 MB。");
        }
        finally { _workingOnSecurity = false; }
    }

    private async void ManageDevice()
    {
        if (_workingOnSecurity || _session is not { IsUnlocked: true } session || !DeviceUnlock.Supported) return;
        _workingOnSecurity = true;
        var vault = session.VaultPath;
        var label = DeviceUnlock.Label;
        var input = new ProtectedTextBox { PasswordChar = '●', Watermark = "当前短密钥" };
        try
        {
            if (DeviceUnlock.Enabled(vault))
            {
                if (!await Dialogs.ConfirmAsync(this, $"停用 {label}", "删除本机授权，后续仍可用短密钥解锁。")
                    || session != _session || !session.IsUnlocked) return;
                await Task.Run(() => DeviceUnlock.Remove(vault));
            }
            else
            {
                var notice = OperatingSystem.IsWindows()
                    ? "每次由应用请求 Windows Hello 验证（可能允许 PIN）。本机授权由当前用户的 DPAPI 保护。同一 Windows 账户下的其他程序也可能解密授权，请仅在可信设备上启用。"
                    : "本机授权将存入系统钥匙串，并要求当前已登记的指纹。更改指纹后需重新启用。";
                if (!await Dialogs.ShowAsync(this, $"启用 {label}", notice + " 更换短密钥后需停用并重新启用。", true, "验证并启用", input)
                    || session != _session || !session.IsUnlocked || session.VaultPath != vault) return;
                var key = input.Text ?? "";
                input.Text = "";
                var handle = this.TryGetPlatformHandle()?.Handle ?? 0;
                await Task.Run(() => DeviceUnlock.Enable(session, key, handle));
            }
            if (session == _session && session.IsUnlocked) AuditRoot.Rerun?.Invoke();
        }
        catch (Exception)
        {
            if (session == _session && session.IsUnlocked)
                await Dialogs.AlertAsync(this, "未完成更改", "请确认短密钥正确、系统已设置身份验证，且应用有权使用设备凭据。");
        }
        finally { input.Text = ""; _workingOnSecurity = false; }
    }
}
