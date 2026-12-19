using KeepPassword.Core.Security;

namespace KeepPassword.App.Views;

public sealed class AuditView : FindingsView
{
    public AuditView()
        : base("安全中心", "检查密码风险、加密备份和本机解锁方式。")
    {
        AddAction("重新检测", accent: false, (_, _) => Rerun?.Invoke());
    }

    public Action? VerifyBackup { get; set; }
    public Action? DeviceSettings { get; set; }
    public Action? CheckBreach { get; set; }
    public Action? Rerun { get; set; }

    public void Show(IReadOnlyList<AuditFinding> findings, bool deviceEnabled = false)
    {
        ClearBody();
        var tools = new Avalonia.Controls.WrapPanel();
        void Tool(string caption, Action? action)
        {
            var button = new Avalonia.Controls.Button { Content = caption, Margin = new Avalonia.Thickness(0, 0, 8, 6) };
            button.Classes.Add("soft");
            button.Click += (_, _) => action?.Invoke();
            tools.Children.Add(button);
        }
        Tool("验证加密备份", VerifyBackup);
        Tool("公开泄露检查", CheckBreach);
        if (Services.DeviceUnlock.Supported)
            Tool((deviceEnabled ? "停用 " : "启用 ") + Services.DeviceUnlock.Label, DeviceSettings);
        AddBlock(tools);
        AddNotice("选择导出的 .kpvault 备份，检查当前密钥能否解密并对比条目时间。检查不会写入保险库。请另行保管加密密钥文件。");
        if (findings.Count == 0)
        {
            AddSummary("未发现常见密码风险", "当前使用中的条目均未发现空密码、常见弱密码或跨站重复使用的密码风险。", danger: false);
            return;
        }

        AddSummary($"检测到 {findings.Count} 项安全风险", "建议尽快更新以下条目的密码。", danger: true);
        AddFindings(findings.Select(finding => (finding.Name, finding.Domain, finding.Advice)));
    }

    public void Clear() => ClearBody();
}
