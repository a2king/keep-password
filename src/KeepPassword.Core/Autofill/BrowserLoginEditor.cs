using KeepPassword.Core.Messaging;
using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Autofill;

public static class BrowserLoginEditor
{
    public static AutofillResponse SaveIcon(VaultSession session, AutofillRequest request, string normalizedIcon)
    {
        if (!session.IsUnlocked) return AutofillResponse.Locked();
        if (request.Operation != "browser-icon" || request.Origin != AutofillOrigin.Browser ||
            BrowserAddress.Parse(request.Url) is null || request.AccountId is null ||
            !normalizedIcon.StartsWith("png:", StringComparison.Ordinal) || normalizedIcon.Length > VaultItemRules.MaxValueLength)
            return AutofillResponse.Error("图标或网站无效。");

        var entry = session.Entries.FirstOrDefault(item => item.Id == request.EntryId && item.Kind == VaultItemKind.Login);
        if (entry == null || !AutofillMatcher.Match([entry], request).Any(c => c.AccountId == request.AccountId))
            return AutofillResponse.Error("账号或网站已变化，请重新选择。");
        if (entry.Field(VaultEntry.LogoField) == normalizedIcon) return new AutofillResponse { Type = "unchanged" };
        entry.SetField(VaultEntry.LogoField, normalizedIcon);
        return Persist(session, entry);
    }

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
                || (request.Username is { Length: > 0 } expected && account.Username != expected)
                || !AutofillMatcher.Match([existing], request).Any(item => item.AccountId == account.Id))
                return AutofillResponse.Error("账号或网站已变化，请重新选择。");
            if (account.Password == password) return new AutofillResponse { Type = "unchanged" };
            entry = existing;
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

        return Persist(session, entry);
    }

    private static AutofillResponse Persist(VaultSession session, VaultEntry entry)
    {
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
