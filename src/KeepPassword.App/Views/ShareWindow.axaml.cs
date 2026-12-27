using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using KeepPassword.App.Services;
using KeepPassword.Core.Vault;

namespace KeepPassword.App.Views;

public partial class ShareWindow : Window
{
    private readonly Dictionary<EntryShare.Option, CheckBox> _checks = new(ReferenceEqualityComparer.Instance);
    private bool _refreshing;

    public ShareWindow()
    {
        InitializeComponent();
        Preset.ItemsSource = new[] { "基础信息", "账号密码", "完整信息", "自定义" };
        FormatBox.ItemsSource = new[] { "普通文本", "Markdown" };
        Preset.SelectedIndex = FormatBox.SelectedIndex = 0;
        Cancel.Click += (_, _) => Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => Preview.Text = "";
    }

    internal ShareWindow(VaultEntry entry, Guid? current, Func<string, Task<bool>> copy) : this()
    {
        Caption.Text = entry.Name;
        var model = new EntryShare(entry, current);
        Group("服务信息", model.Service);
        Group("选择账号", model.Accounts, true);
        Group("账号字段", model.AccountFields);
        Group("备注与其他", model.Extras);
        Hint.Text = $"仅复制到剪贴板，{Math.Clamp(DesktopPreferences.Current.ClipboardSeconds, 5, 120)} 秒后若内容未变将自动清除。";
        Preset.SelectionChanged += (_, _) =>
        {
            model.Apply((SharePreset)Preset.SelectedIndex);
            Refresh();
        };
        FormatBox.SelectionChanged += (_, _) => Refresh();
        Edit.Click += (_, _) =>
        {
            var editing = Preview.IsReadOnly;
            Preview.IsReadOnly = Options.IsEnabled = Preset.IsEnabled = FormatBox.IsEnabled = !editing;
            Edit.Content = editing ? "放弃编辑" : "临时编辑";
            if (editing)
            {
                Notice.Text = "仅修改本次复制内容，不会写回条目。放弃编辑后可重新选择字段。";
                Preview.Focus();
            }
            else Refresh();
        };
        Preview.CopyingToClipboard += async (_, e) =>
        {
            e.Handled = true;
            if (!string.IsNullOrEmpty(Preview.SelectedText))
                Hint.Text = await copy(Preview.SelectedText) ? "已复制选中内容，将按设置自动清除。" : "复制失败，请重试。";
        };
        Preview.CuttingToClipboard += async (_, e) =>
        {
            e.Handled = true;
            var selection = Preview.SelectedText;
            var start = Preview.SelectionStart;
            if (!Preview.IsReadOnly && !string.IsNullOrEmpty(selection) && await copy(selection)
                && IsVisible && !Preview.IsReadOnly && start == Preview.SelectionStart && selection == Preview.SelectedText)
                Preview.SelectedText = "";
        };
        Preview.TextChanged += (_, _) => CopyShare.IsEnabled = !string.IsNullOrWhiteSpace(Preview.Text);
        CopyShare.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(Preview.Text)) return;
            CopyShare.IsEnabled = false;
            var success = await copy(Preview.Text);
            if (!IsVisible) return;
            if (success) Close();
            else
            {
                Hint.Text = "复制失败，请检查剪贴板后重试。";
                CopyShare.IsEnabled = true;
            }
        };
        Refresh();

        void Refresh()
        {
            _refreshing = true;
            foreach (var (field, box) in _checks) box.IsChecked = field.Selected;
            _refreshing = false;
            Preview.Text = model.Render(FormatBox.SelectedIndex == 1);
            Preview.CaretIndex = 0;
            CopyShare.IsEnabled = !string.IsNullOrWhiteSpace(Preview.Text);
            Notice.Text = model.AccountFields.Any(x => x.Selected && x.Label == "密码") && model.Accounts.Any(x => x.Selected)
                ? "已勾选密码，将以明文复制。请核对账号和接收方。"
                : "只复制预览中的内容。分享前请检查网址、备注等敏感信息。";
        }

        void Group(string title, List<EntryShare.Option> fields, bool accounts = false)
        {
            if (fields.Count == 0) return;
            Options.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 3) });
            foreach (var field in fields)
            {
                var label = field.Label + (field.Manual ? " · 手动" : "");
                var box = new CheckBox { MinHeight = 28, Height = 28, Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 164 } };
                ToolTip.SetTip(box, label);
                _checks.Add(field, box);
                box.IsCheckedChanged += (_, _) =>
                {
                    if (_refreshing) return;
                    field.Selected = box.IsChecked == true;
                    if (!accounts) Preset.SelectedIndex = (int)SharePreset.Custom;
                    Refresh();
                };
                Options.Children.Add(box);
            }
        }
    }
}
