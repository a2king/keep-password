using KeepPassword.Core.Messaging;
using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Autofill;

public static class BrowserLoginEditor
{
    public static AutofillResponse Save(VaultSession session, AutofillRequest request)
    {
        if (!session.IsUnlocked) return AutofillResponse.Locked();
        if (!string.IsNullOrEmpty(request.ShortKey) && !session.VerifyShortKey(request.ShortKey)) return AutofillResponse.Error("短密钥不正确。");
        if (BrowserAddress.Parse(request.Url) is not { } page) return AutofillResponse.Error("无法识别当前网站。");
        if (request.Password is not { Length: > 0 and <= 4096 } password)
            return AutofillResponse.Error("请填写有效的密码。");

        VaultEntry entry;
        if (request.Operation == "browser-update")
        {
            var existing = session.Entries.FirstOrDefault(item => item.Id == request.EntryId);
            var account = existing?.Accounts.FirstOrDefault(item => item.Id == request.AccountId);
            if (existing is null || account is null
                || !AutofillMatcher.Match([existing], request).Any(item => item.AccountId == account.Id))
                return AutofillResponse.Error("账号或网站已变化，请重新选择。");
            if (account.Password == password) return new AutofillResponse { Type = "unchanged" };
            entry = existing;
            account.PasswordHistory.Insert(0, new PreviousPassword(account.Password, DateTimeOffset.UtcNow));
            if (account.PasswordHistory.Count > 10) account.PasswordHistory.RemoveRange(10, account.PasswordHistory.Count - 10);
            account.Password = password;
        }
        else
        {
            if (request.Username is not { Length: <= 512 } username || string.IsNullOrWhiteSpace(username))
                return AutofillResponse.Error("请填写账号。");
            if (request.Space is { Length: > 80 }) return AutofillResponse.Error("空间名称过长。");
            var origin = page.GetLeftPart(UriPartial.Authority);
            if (session.Entries.Any(item => item.Kind == VaultItemKind.Login
                && BrowserAddress.Matches(item.Url, "来源", origin)
                && string.Equals(item.Space, request.Space?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)
                && item.Accounts.Any(account => string.Equals(account.Username, username.Trim(), StringComparison.OrdinalIgnoreCase))))
                return AutofillResponse.Error("此空间已有该网站账号，请选择更新。");
            entry = new VaultEntry
            {
                Name = page.IdnHost,
                Url = origin,
                Space = request.Space?.Trim() ?? "",
                Accounts = [new VaultAccount { Username = username.Trim(), Password = password }]
            };
            entry.SetField(FieldKeys.BrowserMatch, "来源");
        }

        try
        {
            session.SaveBrowserLogin(entry);
            return new AutofillResponse { Type = "saved" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return AutofillResponse.Error("无法保存，请检查保险库或空间设置。");
        }
    }
}
