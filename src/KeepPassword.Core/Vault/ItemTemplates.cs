namespace KeepPassword.Core.Vault;

public static class FieldKeys
{
    public const string Url = "url";
    public const string Username = "username";
    public const string Password = "password";
    public const string Totp = "totp";
    public const string Protocol = "protocol";
    public const string Host = "host";
    public const string Port = "port";
    public const string Auth = "auth";
    public const string Driver = "driver";
    public const string Database = "database";
    public const string Connection = "connection";
    public const string PrivateKey = "privateKey";
    public const string PublicKey = "publicKey";
    public const string Passphrase = "passphrase";
    public const string Fingerprint = "fingerprint";
    public const string KeyType = "keyType";
    public const string ApiKey = "apiKey";
    public const string Secret = "secret";
    public const string Token = "token";
    public const string Environment = "environment";
    public const string BrowserMatch = "browserMatch";
    public const string Product = "product";
    public const string ClientId = "clientId";
    public const string AccountNote = "accountNote";

    public const string AuthPassword = "password";
    public const string AuthSshKey = "sshKey";

    public static bool IsAccountField(string key) => key is Username or Password or Totp or AccountNote;

    public static string Read(VaultEntry entry, string key) => key == Url ? entry.Url : entry.Field(key);

    public static void Write(VaultEntry entry, string key, string value)
    {
        if (key == Url)
        {
            entry.Url = value.Trim();
        }
        else
        {
            entry.SetField(key, value);
        }
    }

    public static void WriteAccount(VaultAccount account, string key, string value)
    {
        switch (key)
        {
            case Username:
                account.Username = value;
                break;
            case Password:
                account.Password = value;
                break;
            case Totp:
                account.TotpSecret = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                break;
            case AccountNote:
                account.Note = value;
                break;
        }
    }
}

public sealed record AccountLabels(string Username, string Password);

public sealed record FieldSpec(string Key, string Label, bool Sensitive = false, bool Multiline = false, string Placeholder = "");

public sealed record ServerProtocol(string Code, string Name, string DefaultPort, bool SupportsKey);

public sealed record DatabaseDriver(string Code, string Name, string DefaultPort);

public static class ItemTemplates
{
    public static IReadOnlyList<ServerProtocol> Protocols { get; } =
    [
        new("ssh", "SSH", "22", true),
        new("sftp", "SFTP", "22", true),
        new("rdp", "RDP", "3389", false),
        new("ftp", "FTP", "21", false),
        new("ftps", "FTPS", "990", false),
        new("vnc", "VNC", "5900", false),
        new("telnet", "Telnet", "23", false),
        new("generic", "通用服务器", "", false)
    ];

    public static IReadOnlyList<DatabaseDriver> Drivers { get; } =
    [
        new("mysql", "MySQL", "3306"),
        new("postgresql", "PostgreSQL", "5432"),
        new("sqlserver", "SQL Server", "1433"),
        new("sqlite", "SQLite", ""),
        new("redis", "Redis", "6379"),
        new("mongodb", "MongoDB", "27017"),
        new("elasticsearch", "Elasticsearch", "9200"),
        new("oss", "OSS 对象存储", ""),
        new("clickhouse", "ClickHouse", "9000"),
        new("doris", "Doris", "9030")
    ];

    public static ServerProtocol Protocol(string? code) =>
        Protocols.FirstOrDefault(item => item.Code == code) ?? Protocols[0];

    public static DatabaseDriver Driver(string? code) =>
        Drivers.FirstOrDefault(item => item.Code == code) ?? Drivers[0];

    public static void ApplyDefaults(VaultEntry entry)
    {
        switch (entry.Kind)
        {
            case VaultItemKind.Server:
                if (entry.Field(FieldKeys.Protocol).Length == 0)
                {
                    var port = entry.Field(FieldKeys.Port);
                    var inferred = Protocols.FirstOrDefault(item =>
                        item.DefaultPort.Length > 0 && item.DefaultPort == port);
                    entry.SetField(FieldKeys.Protocol, inferred?.Code ?? Protocols[0].Code);
                }

                if (entry.Field(FieldKeys.Port).Length == 0)
                {
                    entry.SetField(FieldKeys.Port, Protocol(entry.Field(FieldKeys.Protocol)).DefaultPort);
                }

                break;
            case VaultItemKind.Database:
                if (entry.Field(FieldKeys.Driver).Length == 0)
                {
                    var port = entry.Field(FieldKeys.Port);
                    var inferred = Drivers.FirstOrDefault(item =>
                        item.DefaultPort.Length > 0 && item.DefaultPort == port);
                    entry.SetField(FieldKeys.Driver, inferred?.Code ?? Drivers[0].Code);
                }

                if (entry.Field(FieldKeys.Port).Length == 0)
                {
                    entry.SetField(FieldKeys.Port, Driver(entry.Field(FieldKeys.Driver)).DefaultPort);
                }

                break;
        }
    }

    public static bool SupportsKeyAuth(VaultEntry entry) =>
        entry.Kind == VaultItemKind.Cluster
        || (entry.Kind == VaultItemKind.Server && Protocol(entry.Field(FieldKeys.Protocol)).SupportsKey);

    public static bool UsesKeyAuth(VaultEntry entry, VaultAccount account) =>
        SupportsKeyAuth(entry) && account.Auth == FieldKeys.AuthSshKey;

    /// <summary>
    /// 旧数据把认证方式和密钥引用放在条目上。读入或保存时挪到账号上，并清除条目上的值。
    /// </summary>
    public static void AdoptLegacyKeyAuth(VaultEntry entry)
    {
        var legacyKey = entry.SshKeyId;
        var legacyAuth = entry.Field(FieldKeys.Auth) == FieldKeys.AuthSshKey;
        if (legacyAuth && SupportsKeyAuth(entry))
        {
            foreach (var account in entry.Accounts)
            {
                if (account.Auth == FieldKeys.AuthSshKey)
                {
                    account.SshKeyId ??= legacyKey;
                    continue;
                }

                account.Auth = FieldKeys.AuthSshKey;
                account.SshKeyId ??= legacyKey;
            }
        }

        entry.SshKeyId = null;
        entry.SetField(FieldKeys.Auth, null);
    }

    public static IReadOnlyList<FieldSpec> Fields(VaultEntry entry) => entry.Kind switch
    {
        VaultItemKind.SecureNote =>
        [
            new("noteBody", "笔记正文", Sensitive: true, Multiline: true)
        ],
        VaultItemKind.Wifi =>
        [
            new("wifiPassword", "网络密码", Sensitive: true),
            new("ssid", "网络名称（SSID）", Sensitive: true)
        ],
        VaultItemKind.PaymentCard =>
        [
            new("cardNumber", "卡号", Sensitive: true),
            new("holder", "持卡人", Sensitive: true),
            new("expires", "有效期（月/年）", Sensitive: true),
            new("bank", "发卡行", Sensitive: true)
        ],
        VaultItemKind.Identity =>
        [
            new("documentNumber", "证件号码", Sensitive: true),
            new("legalName", "姓名", Sensitive: true),
            new("documentType", "证件类型", Sensitive: true),
            new("validUntil", "有效期", Sensitive: true)
        ],
        VaultItemKind.RecoveryCodes =>
        [
            new("codes", "恢复码（每行一个）", Sensitive: true, Multiline: true)
        ],
        VaultItemKind.Server => ServerFields(entry),
        VaultItemKind.Database => DatabaseFields(Driver(entry.Field(FieldKeys.Driver)).Code),
        VaultItemKind.SshKey =>
        [
            new(FieldKeys.PrivateKey, "私钥", Sensitive: true, Multiline: true, Placeholder: "粘贴私钥内容，例如 -----BEGIN OPENSSH PRIVATE KEY-----"),
            new(FieldKeys.PublicKey, "公钥", Multiline: true, Placeholder: "粘贴公钥，例如 ssh-ed25519 AAAA..."),
            new(FieldKeys.Passphrase, "密码短语", Sensitive: true, Placeholder: "私钥未加密时留空")
        ],
        VaultItemKind.ApiCredential =>
        [
            new(FieldKeys.Url, "服务地址", Placeholder: "https://api.example.com"),
            new(FieldKeys.ClientId, "账号 / Client ID"),
            new(FieldKeys.ApiKey, "API Key", Sensitive: true),
            new(FieldKeys.Secret, "Secret", Sensitive: true),
            new(FieldKeys.Token, "Token", Sensitive: true)
        ],
        VaultItemKind.Cluster =>
        [
            new(FieldKeys.Product, "服务类型", Placeholder: "例如 NebulaGraph、Kafka、Elasticsearch")
        ],
        _ =>
        [
            new(FieldKeys.Url, "网址", Placeholder: "https://example.com"),
            new(FieldKeys.BrowserMatch, "网址匹配", Placeholder: "留空沿用域名匹配，可填主机、来源或路径")
        ]
    };

    public static AccountLabels AccountLabelsOf(VaultEntry entry) =>
        entry.Kind == VaultItemKind.Database && entry.Field(FieldKeys.Driver) == "oss"
            ? new AccountLabels("AccessKey ID", "AccessKey Secret")
            : new AccountLabels("用户名", "密码");

    public static bool AccountNeedsPassword(VaultEntry entry, VaultAccount account) => !UsesKeyAuth(entry, account);

    private static IReadOnlyList<FieldSpec> ServerFields(VaultEntry entry) =>
    [
        new(FieldKeys.Host, "主机 / IP"),
        new(FieldKeys.Port, "端口")
    ];

    private static IReadOnlyList<FieldSpec> DatabaseFields(string driver)
    {
        return driver switch
        {
            "sqlite" =>
            [
                new(FieldKeys.Database, "数据库文件", Placeholder: @"C:\data\app.db")
            ],
            "redis" =>
            [
                new(FieldKeys.Host, "主机 / IP"),
                new(FieldKeys.Port, "端口"),
                new(FieldKeys.Database, "DB 编号", Placeholder: "0")
            ],
            "elasticsearch" =>
            [
                new(FieldKeys.Host, "主机 / IP"),
                new(FieldKeys.Port, "端口")
            ],
            "oss" =>
            [
                new(FieldKeys.Host, "Endpoint", Placeholder: "oss-cn-hangzhou.aliyuncs.com"),
                new(FieldKeys.Database, "Bucket")
            ],
            _ =>
            [
                new(FieldKeys.Host, "主机 / IP"),
                new(FieldKeys.Port, "端口"),
                new(FieldKeys.Database, "数据库名")
            ]
        };
    }

    public const string LegacyConnectionFieldName = "连接字符串";

    public static void MigrateLegacyFields(VaultEntry entry)
    {
        var legacy = entry.Field(FieldKeys.Connection);
        if (legacy.Length == 0)
        {
            return;
        }

        entry.Fields.Remove(FieldKeys.Connection);
        if (legacy.Trim().Length == 0)
        {
            return;
        }

        var name = LegacyConnectionFieldName;
        for (var i = 2; entry.CustomFields.Any(field => string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = $"{LegacyConnectionFieldName} {i}";
        }

        entry.CustomFields.Add(new VaultCustomField { Name = name, Value = legacy.Trim(), Sensitive = true });
    }

    public static string Summary(VaultEntry entry)
    {
        switch (entry.Kind)
        {
            case VaultItemKind.Server:
            {
                var protocol = Protocol(entry.Field(FieldKeys.Protocol));
                var host = entry.Field(FieldKeys.Host).Trim();
                var port = entry.Field(FieldKeys.Port).Trim();
                return host.Length == 0 ? protocol.Name : $"{protocol.Name} · {host}{(port.Length == 0 ? "" : ":" + port)}";
            }
            case VaultItemKind.Database:
            {
                var driver = Driver(entry.Field(FieldKeys.Driver));
                var target = driver.Code == "sqlite" ? entry.Field(FieldKeys.Database) : entry.Field(FieldKeys.Host);
                return target.Trim().Length == 0 ? driver.Name : $"{driver.Name} · {target.Trim()}";
            }
            case VaultItemKind.SshKey:
            {
                var type = entry.Field(FieldKeys.KeyType);
                return type.Length == 0 ? "SSH 密钥" : type;
            }
            case VaultItemKind.ApiCredential:
                return DomainGrouping.HostOf(entry.Url);
            case VaultItemKind.Cluster:
            {
                var product = entry.Field(FieldKeys.Product).Trim();
                var nodes = $"{entry.Nodes.Count} 个节点";
                return product.Length == 0 ? nodes : $"{product} · {nodes}";
            }
            default:
                return DomainGrouping.HostOf(entry.Url);
        }
    }
}
