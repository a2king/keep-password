using Avalonia.Controls;
using Avalonia.Interactivity;
using KeepPassword.App.Services;
using KeepPassword.Core.Vault;
using static KeepPassword.Core.Vault.OrganizationAction;

namespace KeepPassword.App.Views;

public partial class MainWindow
{
    private async void OnCardPassword(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: Guid id } && _session is { IsUnlocked: true } session)
            await CopyCardAsync(id, session.Entries.FirstOrDefault(x => x.Id == id)?.Accounts.FirstOrDefault()?.Id, "密码");
    }

    private void OnToggleList(object? sender, RoutedEventArgs e)
    {
        try
        {
            var current = DesktopPreferences.Current;
            DesktopPreferences.Save(current with { CompactList = !current.CompactList });
            View?.Refresh();
            UpdateAccountColumns();
        }
        catch (Exception) { if (View != null) View.Status = "无法保存列表偏好。"; }
    }

    private async void OnManage(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string scope }) await ManageAsync(null, null, scope);
    }

    private async Task ManageAsync(OrganizationAction? operation, Guid? id, string scope = "active")
    {
        if (View is not { } view || _session is not { IsUnlocked: true } session) return;
        bool Ready() => View == view && session == _session && session.IsUnlocked;
        try
        {
            if (!await ConfirmDiscardAsync() || !Ready()) return;
            var visible = view.Entries.Select(x => x.Id).ToHashSet();
            var records = session.AllRecords.Where(x => !x.IsDeleted && (id.HasValue ? x.Id == id : scope switch
            {
                "archive" => x.IsArchived,
                "trash" => x.InTrash,
                _ => x.Active && visible.Contains(x.Id)
            })).OrderBy(x => x.Name).ToArray();
            if (records.Length == 0) { await Dialogs.AlertAsync(this, "管理", "这里还没有条目。"); return; }
            if (operation == null)
            {
                (string Label, OrganizationAction Action)[] options = scope switch
                {
                    "archive" => [("恢复", Restore), ("移入回收站", Trash)],
                    "trash" => [("恢复", Restore), ("彻底删除", Purge)],
                    _ => [("移动到空间", OrganizationAction.Move), ("添加标签", OrganizationAction.Tag), ("归档", Archive), ("移入回收站", Trash)]
                };
                var boxes = records.Select(x => new CheckBox { Content = $"{x.Name}   {x.Accounts.FirstOrDefault()?.Username}   {x.Space}" }).ToList();
                var all = new CheckBox { Content = $"全选（{boxes.Count}）" };
                all.Click += (_, _) => boxes.ForEach(b => b.IsChecked = all.IsChecked);
                var list = new StackPanel();
                foreach (var box in boxes) list.Children.Add(box);
                var choice = new ComboBox { ItemsSource = options.Select(x => x.Label).ToArray(), SelectedIndex = 0 };
                var panel = new StackPanel { Spacing = 6, Children = { all, new ScrollViewer { Content = list, MaxHeight = 230 }, choice } };
                if (!await Dialogs.ShowAsync(this, scope == "trash" ? "回收站" : scope == "archive" ? "已归档" : "批量整理",
                    "勾选条目并选择操作。", true, "继续", panel) || !Ready() || choice.SelectedIndex < 0) return;
                operation = options[choice.SelectedIndex].Action;
                records = records.Where((_, i) => boxes[i].IsChecked == true).ToArray();
                if (records.Length == 0) return;
            }
            var first = records[0];
            string value = "";
            Guid? account = null;
            PreviousPassword? previous = null;
            if (operation is OrganizationAction.Move or OrganizationAction.Tag or Websites)
            {
                var urls = operation == Websites;
                var input = new TextBox { AcceptsReturn = urls, Height = urls ? 140 : 36, Text = urls ? first.Field("kp.websites") : "" };
                if (!await Dialogs.ShowAsync(this, urls ? "关联其他网址" : operation == OrganizationAction.Move ? "目标空间" : "新增标签",
                    urls ? "每行一个完整网址。仅添加你信任并允许填充此账号的网站。" : $"应用到 {records.Length} 条记录。",
                    true, "保存", input)) return;
                value = input.Text ?? "";
            }
            else if (operation is DefaultAccount or RestorePassword)
            {
                var accounts = first.Accounts.Where(a => operation == DefaultAccount || a.PasswordHistory.Count > 0).ToList();
                if (accounts.Count == 0) return;
                int index = accounts.Count == 1 ? 0 : await Dialogs.ChooseAsync(this, first.Name, "选择账号",
                    accounts.Select(a => a.Username).ToArray(), "确定");
                if (index < 0 || !Ready()) return;
                account = accounts[index].Id;
                if (operation == RestorePassword)
                {
                    var history = accounts[index].PasswordHistory;
                    int choice = await Dialogs.ChooseAsync(this, "密码历史", "选择被替换的时间。恢复仅修改密码箱中的记录。",
                        history.Select(p => p.ReplacedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).ToArray(), "查看");
                    if (choice < 0 || !Ready()) return;
                    previous = history[choice];
                    var secret = new ProtectedTextBox { IsReadOnly = true, PasswordChar = '●', Text = previous.Password };
                    var reveal = new CheckBox { Content = "显示历史密码" };
                    reveal.Click += (_, _) => secret.RevealPassword = reveal.IsChecked == true;
                    if (!await Dialogs.ShowAsync(this, "历史密码", "当前密码会保留在历史中。", true, "恢复此密码",
                        new StackPanel { Children = { secret, reveal } })) return;
                }
            }
            else if (operation is Purge or Trash)
            {
                bool purge = operation == Purge;
                if (!await Dialogs.ConfirmDangerAsync(this, $"已选 {records.Length} 条",
                    purge ? "彻底删除后无法从回收站恢复。" : "移动后不再搜索或填充这些条目。", purge ? "彻底删除" : "移入回收站")) return;
            }
            if (!Ready()) return;
            session.Organize(records.Select(x => x.Id), operation.Value, value, account, previous);
            view.CloseDetail();
            view.Refresh();
            _cloudSync?.NotifyLocalChanged();
            view.Status = $"已处理 {records.Length} 条记录。";
        }
        catch (Exception ex) { if (Ready()) await Dialogs.AlertAsync(this, "无法完成操作", ex.Message); }
    }
}
