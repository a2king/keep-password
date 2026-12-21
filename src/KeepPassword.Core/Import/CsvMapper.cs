using KeepPassword.Core.Vault;

namespace KeepPassword.Core.Import;

public sealed record ImportTarget(string Code, string Label);

public sealed record ImportRowResult(int RowNumber, VaultEntry? Entry, string? Error);

public sealed class ImportPlan
{
    public required IReadOnlyList<ImportRowResult> Rows { get; init; }

    public required int Ignored { get; init; }

    public IReadOnlyList<VaultEntry> Entries => Rows.Where(row => row.Entry is not null).Select(row => row.Entry!).ToList();

    public int Valid => Rows.Count(row => row.Entry is not null);

    public int Invalid => Rows.Count(row => row.Error is not null);
}

public static class CsvMapper
{
    public const string Ignore = "ignore";
    public const string Name = "name";
    public const string Note = "note";
    public const string Space = "space";
    public const string Tags = "tags";
    public const string Favorite = "favorite";
    public const string Nodes = "nodes";
    public const string FieldPrefix = "field:";

    public static IReadOnlyList<VaultItemKind> ImportableKinds { get; } =
    [
        VaultItemKind.Login,
        VaultItemKind.Server,
        VaultItemKind.Database,
        VaultItemKind.ApiCredential,
        VaultItemKind.Cluster
    ];

    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.Ordinal)
    {
        [Name] = ["name", "title", "名称", "标题", "条目名称"],
        [Note] = ["note", "notes", "备注", "说明", "comment"],
        [Space] = ["space", "vault", "folder", "空间", "空间分类", "分组", "文件夹"],
        [Tags] = ["tags", "tag", "标签", "账号标签"],
        [Favorite] = ["favorite", "favourite", "收藏"],
        [Nodes] = ["nodes", "节点", "节点地址", "hosts"],
        [FieldPrefix + FieldKeys.Url] = ["url", "website", "login_uri", "uri", "网址", "地址", "服务地址", "endpoint url"],
        [FieldPrefix + FieldKeys.Username] = ["username", "user", "login", "login_username", "account", "用户名", "账号", "账户", "accesskey id"],
        [FieldPrefix + FieldKeys.Password] = ["password", "login_password", "pass", "密码", "accesskey secret"],
        [FieldPrefix + FieldKeys.Totp] = ["otpauth", "otp", "totp", "onetimepassword", "one-time password", "login_totp", "验证码", "验证码密钥"],
        [FieldPrefix + FieldKeys.AccountNote] = ["account note", "账号说明"],
        [FieldPrefix + FieldKeys.ClientId] = ["client id", "clientid", "client_id", "账号 / client id"],
        [FieldPrefix + FieldKeys.Host] = ["host", "hostname", "server", "ip", "主机", "服务器", "endpoint"],
        [FieldPrefix + FieldKeys.Port] = ["port", "端口"],
        [FieldPrefix + FieldKeys.Protocol] = ["protocol", "协议"],
        [FieldPrefix + FieldKeys.Driver] = ["driver", "type", "db type", "db_type", "database type", "数据库类型"],
        [FieldPrefix + FieldKeys.Database] = ["database", "db", "dbname", "bucket", "数据库", "数据库名"],
        [FieldPrefix + FieldKeys.ApiKey] = ["api key", "apikey", "api_key", "key"],
        [FieldPrefix + FieldKeys.Secret] = ["secret", "client secret", "secret key"],
        [FieldPrefix + FieldKeys.Token] = ["token", "access token", "bearer"],
        [FieldPrefix + FieldKeys.Environment] = ["environment", "env", "环境"],
        [FieldPrefix + FieldKeys.Product] = ["product", "service", "服务类型"]
    };

    public static IReadOnlyList<ImportTarget> Targets(VaultItemKind kind)
    {
        var template = Template(kind);
        var targets = new List<ImportTarget>
        {
            new(Ignore, "忽略此列"),
            new(Name, "条目名称")
        };

        if (kind == VaultItemKind.Server)
        {
            targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Protocol, "协议"));
        }

        if (kind == VaultItemKind.Database)
        {
            targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Driver, "数据库类型"));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spec in ItemTemplates.Fields(template))
        {
            if (seen.Add(spec.Key))
            {
                targets.Add(new ImportTarget(FieldPrefix + spec.Key, spec.Label));
            }
        }

        if (VaultItemKinds.HasAccounts(kind))
        {
            var labels = ItemTemplates.AccountLabelsOf(template);
            targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Username, labels.Username));
            targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Password, labels.Password));
            if (kind == VaultItemKind.Login)
            {
                targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Totp, "验证码密钥"));
            }

            targets.Add(new ImportTarget(FieldPrefix + FieldKeys.AccountNote, "账号说明"));
        }

        if (kind == VaultItemKind.Cluster)
        {
            targets.Add(new ImportTarget(Nodes, "节点地址（逗号分隔 host:port）"));
        }

        targets.Add(new ImportTarget(Note, "备注"));
        targets.Add(new ImportTarget(Space, "空间分类"));
        targets.Add(new ImportTarget(Tags, "账号标签（多个用 ; 分隔）"));
        targets.Add(new ImportTarget(FieldPrefix + FieldKeys.Environment, "旧版环境列（转为标签）"));
        targets.Add(new ImportTarget(Favorite, "收藏（是/否）"));
        return targets;
    }

    public static string Guess(string header, VaultItemKind kind)
    {
        var normalized = NormalizeHeader(header);
        var available = Targets(kind).Select(target => target.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var (code, aliases) in Aliases)
        {
            if (available.Contains(code) && aliases.Any(alias => alias.Replace('_', ' ') == normalized))
            {
                return code;
            }
        }

        return Ignore;
    }

    public static IReadOnlyList<string> GuessAll(IReadOnlyList<string> headers, VaultItemKind kind)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var header in headers)
        {
            var guess = Guess(header, kind);
            if (!IsRepeatable(guess) && !used.Add(guess))
            {
                guess = Ignore;
            }

            result.Add(guess);
        }

        return result;
    }

    /// <summary>
    /// 按表头推断默认导入类型：有数据库特征列 → 数据库；有主机/端口/协议 → 服务器；否则登录。
    /// </summary>
    public static VaultItemKind GuessKind(IReadOnlyList<string> headers)
    {
        var normalized = headers.Select(NormalizeHeader).Where(header => header.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Driver])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Database]))
        {
            return VaultItemKind.Database;
        }

        if (MatchesAny(normalized, Aliases[Nodes])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Product]))
        {
            return VaultItemKind.Cluster;
        }

        if (MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.ApiKey])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Token])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.ClientId]))
        {
            return VaultItemKind.ApiCredential;
        }

        if (MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Host])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Port])
            || MatchesAny(normalized, Aliases[FieldPrefix + FieldKeys.Protocol]))
        {
            return VaultItemKind.Server;
        }

        return VaultItemKind.Login;
    }

    private static string NormalizeHeader(string header) =>
        header.Trim().Replace('_', ' ').ToLowerInvariant();

    private static bool MatchesAny(HashSet<string> headers, string[] aliases) =>
        aliases.Any(alias => headers.Contains(alias.Replace('_', ' ')));

    public static string? ValidateMapping(IReadOnlyList<string> headers, IReadOnlyList<string> targets)
    {
        if (targets.Count != headers.Count)
        {
            return "列映射数量与表头不一致。";
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (!IsRepeatable(target) && !used.Add(target))
            {
                return $"第 {i + 1} 列与其他列映射到了同一个字段。";
            }
        }

        return used.Count == 0 ? "请至少映射一列。" : null;
    }

    public static ImportPlan Build(CsvTable table, VaultItemKind kind, IReadOnlyList<string> targets, IReadOnlySet<int> ignoredRows)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (!ImportableKinds.Contains(kind))
        {
            throw new ArgumentException("此条目类型不支持 CSV 导入。", nameof(kind));
        }

        if (ValidateMapping(table.Headers, targets) is { } error)
        {
            throw new ArgumentException(error, nameof(targets));
        }

        var rows = new List<ImportRowResult>();
        var ignored = 0;
        for (var i = 0; i < table.Rows.Count; i++)
        {
            if (ignoredRows.Contains(i))
            {
                ignored++;
                continue;
            }

            rows.Add(BuildRow(table, kind, targets, i));
        }

        return new ImportPlan { Rows = rows, Ignored = ignored };
    }

    private static ImportRowResult BuildRow(CsvTable table, VaultItemKind kind, IReadOnlyList<string> targets, int index)
    {
        var row = table.Rows[index];
        var entry = new VaultEntry { Id = Guid.NewGuid(), Kind = kind };
        for (var column = 0; column < targets.Count; column++)
        {
            var value = column < row.Count ? row[column] : "";
            var target = targets[column];
            if (target == Ignore || value.Length == 0)
            {
                continue;
            }

            if (Apply(entry, target, value) is { } fieldError)
            {
                return new ImportRowResult(index + 2, null, fieldError);
            }
        }

        VaultLabels.MigrateLegacyEnvironment(entry);
        ItemTemplates.ApplyDefaults(entry);
        if (entry.Name.Trim().Length == 0)
        {
            entry.Name = FallbackName(entry);
        }

        if (entry.Name.Length == 0)
        {
            return new ImportRowResult(index + 2, null, "缺少条目名称。");
        }

        if (VaultItemKinds.HasAccounts(kind) && entry.Accounts.Count == 0)
        {
            return new ImportRowResult(index + 2, null, "缺少账号信息（用户名和密码）。");
        }

        var error = VaultItemRules.Validate(entry);
        return error is null ? new ImportRowResult(index + 2, entry, null) : new ImportRowResult(index + 2, null, error);
    }

    private static string? Apply(VaultEntry entry, string target, string value)
    {
        switch (target)
        {
            case Name:
                entry.Name = value.Trim();
                return null;
            case Note:
                entry.Note = value;
                return null;
            case Space:
                entry.Space = LabelName.Normalize(value);
                return null;
            case Tags:
                entry.Tags = LabelName.NormalizeAll(value.Split([';', '；'], StringSplitOptions.RemoveEmptyEntries));
                return null;
            case Favorite:
                entry.Favorite = value.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "y" or "是" or "收藏";
                return null;
            case Nodes:
                entry.Nodes = value.Split([',', ';', '，', '；', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(ParseNode)
                    .ToList();
                return null;
        }

        if (!target.StartsWith(FieldPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var key = target[FieldPrefix.Length..];
        if (FieldKeys.IsAccountField(key))
        {
            if (entry.Accounts.Count == 0)
            {
                entry.Accounts.Add(new VaultAccount());
            }

            FieldKeys.WriteAccount(entry.Accounts[0], key, key == FieldKeys.Totp ? CsvImporter.TotpSecret(value) ?? "" : value);
            return null;
        }

        switch (key)
        {
            case FieldKeys.Protocol:
            {
                var protocol = ItemTemplates.Protocols.FirstOrDefault(item => Same(item.Code, value) || Same(item.Name, value));
                if (protocol is null)
                {
                    return $"无法识别的协议「{value.Trim()}」。";
                }

                entry.SetField(FieldKeys.Protocol, protocol.Code);
                if (entry.Field(FieldKeys.Port).Length == 0)
                {
                    entry.SetField(FieldKeys.Port, protocol.DefaultPort);
                }

                return null;
            }
            case FieldKeys.Driver:
            {
                var driver = ItemTemplates.Drivers.FirstOrDefault(item => Same(item.Code, value) || Same(item.Name, value));
                if (driver is null)
                {
                    return $"无法识别的数据库类型「{value.Trim()}」。";
                }

                entry.SetField(FieldKeys.Driver, driver.Code);
                if (entry.Field(FieldKeys.Port).Length == 0)
                {
                    entry.SetField(FieldKeys.Port, driver.DefaultPort);
                }

                return null;
            }
            case FieldKeys.Port:
                entry.SetField(FieldKeys.Port, value.Trim());
                return null;
            default:
                FieldKeys.Write(entry, key, value);
                return null;
        }
    }

    private static ClusterNode ParseNode(string text)
    {
        var separator = text.LastIndexOf(':');
        if (separator > 0 && separator < text.Length - 1 && !text[..separator].Contains(':'))
        {
            return new ClusterNode { Host = text[..separator], Port = text[(separator + 1)..] };
        }

        return new ClusterNode { Host = text };
    }

    private static string FallbackName(VaultEntry entry)
    {
        var host = DomainGrouping.HostOf(entry.Url);
        if (host.Length > 0)
        {
            return host;
        }

        var target = entry.Field(FieldKeys.Host).Trim();
        if (target.Length > 0)
        {
            return target;
        }

        return entry.Accounts.FirstOrDefault()?.Username.Trim() ?? "";
    }

    private static VaultEntry Template(VaultItemKind kind)
    {
        var entry = new VaultEntry { Kind = kind };
        ItemTemplates.ApplyDefaults(entry);
        if (kind == VaultItemKind.Database)
        {
            entry.SetField(FieldKeys.Driver, "mysql");
        }

        return entry;
    }

    private static bool IsRepeatable(string target) => target == Ignore;

    private static bool Same(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
}
