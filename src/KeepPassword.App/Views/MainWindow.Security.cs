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
                if (OperatingSystem.IsMacOS())
                {
                    if (!session.ShortUnlockReady)
                    {
                        await Dialogs.AlertAsync(this, "请先设置短密钥", "在「安全与隐私」中设置本机短密钥后，再启用 Touch ID。");
                        return;
                    }
                    using var context = new MacTouchId();
                    context.EnsureAvailable();
                }
                var notice = OperatingSystem.IsWindows()
                    ? "每次由应用请求 Windows Hello 验证（可能允许 PIN）。本机授权由当前用户的 DPAPI 保护。同一 Windows 账户下的其他程序也可能解密授权，请仅在可信设备上启用。"
                    : "先输入当前短密钥，再按系统提示轻触 Touch ID 传感器。此 Mac 当前用户已登记的任一指纹均可解锁。授权仅存入本机钥匙串，不会上传。更改指纹后需重新启用。";
                if (!await Dialogs.ShowAsync(this, $"启用 {label}", notice + (OperatingSystem.IsMacOS() ? " 更换短密钥后需重新启用。" : " 更换短密钥后需停用并重新启用。"), true, "验证并启用", input)
                    || session != _session || !session.IsUnlocked || session.VaultPath != vault) return;
                var key = input.Text ?? "";
                input.Text = "";
                var handle = this.TryGetPlatformHandle()?.Handle ?? 0;
                await Task.Run(() => DeviceUnlock.Enable(session, key, handle));
            }
            if (!OperatingSystem.IsMacOS() && session == _session && session.IsUnlocked) AuditRoot.Rerun?.Invoke();
        }
        catch (TouchIdException ex)
        {
            if (_session != session || !session.IsUnlocked || ex.Cancelled) return;
            if (ex.SystemSettings)
            {
                if (await Dialogs.ConfirmAsync(this, "设置触控 ID", ex.Message, "打开系统设置"))
                    SettingsRoot.OpenTouchIdSettings();
            }
            else await Dialogs.AlertAsync(this, "Touch ID 未完成", ex.Message);
        }
        catch (KeepPassword.Core.Vault.CredentialRejectedException) when (OperatingSystem.IsMacOS())
        {
            if (_session == session && session.IsUnlocked)
                await Dialogs.AlertAsync(this, "短密钥不正确", "请使用这个保险库当前的本机短密钥。");
        }
        catch (Exception)
        {
            if (session == _session && session.IsUnlocked)
                await Dialogs.AlertAsync(this, "未完成更改", "请确认短密钥正确、系统已设置身份验证，且应用有权使用设备凭据。");
        }
        finally
        {
            input.Text = "";
            _workingOnSecurity = false;
            if (OperatingSystem.IsMacOS() && session == _session && session.IsUnlocked) SettingsRoot.RefreshTouchId();
        }
    }
}
