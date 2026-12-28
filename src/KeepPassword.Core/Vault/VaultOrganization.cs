using KeepPassword.Core.Autofill;

namespace KeepPassword.Core.Vault;

public enum OrganizationAction { Archive, Trash, Restore, Purge, Move, Tag, Duplicate, DefaultAccount, RestorePassword, Websites }

public sealed partial class VaultSession
{
    // One encrypted write, with rollback of all affected entries and labels on failure.
    public void Organize(IEnumerable<Guid> selection, OrganizationAction action, string value = "", Guid? accountId = null,
        PreviousPassword? previous = null)
    {
        lock (_gate)
        {
            EnsureUnlocked();
            var ids = selection.Distinct().ToArray();
            if (ids.Length == 0) return;
            var before = _entries.Select(e => e.Clone()).ToArray();
            var spaces = _labels.Spaces.ToArray();
            var tags = _labels.Tags.ToArray();
            try
            {
                foreach (var id in ids)
                {
                    var item = _entries.SingleOrDefault(e => e.Id == id && !e.IsDeleted)?.Clone()
                        ?? throw new InvalidOperationException("条目已变化，请刷新。");
                    if (action == OrganizationAction.Purge)
                    {
                        if (!item.InTrash) throw new InvalidOperationException("只能彻底删除回收站中的条目。");
                        Remove(id);
                        continue;
                    }
                    if (!item.Active && action != OrganizationAction.Restore && action != OrganizationAction.Trash)
                        throw new InvalidOperationException("请先恢复条目。");
                    switch (action)
                    {
                        case OrganizationAction.Archive:
                        case OrganizationAction.Trash:
                            if (item.Kind == VaultItemKind.SshKey && ReferencingNames(item.Id).Count != 0)
                                throw new InvalidOperationException("请先解除该 SSH 密钥与其他条目的关联。");
                            item.SetField("kp.archive", action == OrganizationAction.Archive ? "1" : null);
                            item.SetField("kp.trash", action == OrganizationAction.Trash ? DateTimeOffset.UtcNow.ToString("O") : null);
                            break;
                        case OrganizationAction.Restore:
                            item.SetField("kp.trash", null);
                            item.SetField("kp.archive", null);
                            break;
                        case OrganizationAction.Move: item.Space = value.Trim(); break;
                        case OrganizationAction.Tag:
                            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("请输入标签。");
                            item.Tags.Add(value.Trim());
                            break;
                        case OrganizationAction.Duplicate:
                            item.Id = Guid.NewGuid();
                            item.Attachments = null;
                            item.Passkey = null;
                            item.Name += " 副本";
                            item.Favorite = false;
                            foreach (var copy in item.Accounts) { copy.Id = Guid.NewGuid(); copy.PasswordHistory.Clear(); }
                            break;
                        case OrganizationAction.DefaultAccount:
                        case OrganizationAction.RestorePassword:
                            var account = item.Accounts.FirstOrDefault(a => a.Id == accountId)
                                ?? throw new InvalidOperationException("账号已变化。");
                            if (action == OrganizationAction.DefaultAccount)
                            {
                                item.Accounts.Remove(account);
                                item.Accounts.Insert(0, account);
                            }
                            else
                            {
                                if (previous is null || !account.PasswordHistory.Contains(previous))
                                    throw new InvalidOperationException("历史密码已变化。");
                                account.Password = previous.Password;
                            }
                            break;
                        case OrganizationAction.Websites:
                            var urls = value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                            if (item.Kind != VaultItemKind.Login || urls.Length > 20 || urls.Any(url => BrowserAddress.Parse(url) is null))
                                throw new ArgumentException("最多填写 20 个完整的 HTTP 或 HTTPS 地址，每行一个。");
                            item.SetField("kp.websites", string.Join("\n", urls.Distinct()));
                            break;
                        default: throw new ArgumentOutOfRangeException(nameof(action));
                    }
                    Upsert(item);
                }
                Save();
            }
            catch
            {
                _entries.Clear();
                _entries.AddRange(before);
                _labels.Spaces.Clear();
                _labels.Spaces.AddRange(spaces);
                _labels.Tags.Clear();
                _labels.Tags.AddRange(tags);
                throw;
            }
        }
    }
}
