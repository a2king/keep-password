namespace KeepPassword.Core.Vault;

public enum VaultItemKind
{
    Login,
    Server,
    Database,
    SshKey,
    ApiCredential,
    Cluster,
    SecureNote,
    Wifi,
    PaymentCard,
    Identity,
    RecoveryCodes
}

public static class VaultItemKinds
{
    public static IReadOnlyList<VaultItemKind> All { get; } =
    [
        VaultItemKind.Login,
        VaultItemKind.Server,
        VaultItemKind.Database,
        VaultItemKind.SshKey,
        VaultItemKind.ApiCredential,
        VaultItemKind.SecureNote,
        VaultItemKind.Wifi,
        VaultItemKind.PaymentCard,
        VaultItemKind.Identity,
        VaultItemKind.RecoveryCodes,
        VaultItemKind.Cluster
    ];

    public static string Code(VaultItemKind kind) => kind switch
    {
        VaultItemKind.Server => "server",
        VaultItemKind.Database => "database",
        VaultItemKind.SshKey => "sshKey",
        VaultItemKind.ApiCredential => "api",
        VaultItemKind.Cluster => "cluster",
        VaultItemKind.SecureNote => "note",
        VaultItemKind.Wifi => "wifi",
        VaultItemKind.PaymentCard => "card",
        VaultItemKind.Identity => "identity",
        VaultItemKind.RecoveryCodes => "recovery",
        _ => "login"
    };

    public static VaultItemKind Parse(string? code) => code switch
    {
        "server" => VaultItemKind.Server,
        "database" => VaultItemKind.Database,
        "sshKey" => VaultItemKind.SshKey,
        "api" => VaultItemKind.ApiCredential,
        "cluster" => VaultItemKind.Cluster,
        "note" => VaultItemKind.SecureNote,
        "wifi" => VaultItemKind.Wifi,
        "card" => VaultItemKind.PaymentCard,
        "identity" => VaultItemKind.Identity,
        "recovery" => VaultItemKind.RecoveryCodes,
        _ => VaultItemKind.Login
    };

    public static string DisplayName(VaultItemKind kind) => kind switch
    {
        VaultItemKind.Server => "服务器",
        VaultItemKind.Database => "数据库",
        VaultItemKind.SshKey => "SSH 密钥",
        VaultItemKind.ApiCredential => "API 凭据",
        VaultItemKind.Cluster => "集群服务",
        VaultItemKind.SecureNote => "安全笔记",
        VaultItemKind.Wifi => "Wi-Fi",
        VaultItemKind.PaymentCard => "银行卡",
        VaultItemKind.Identity => "身份证件",
        VaultItemKind.RecoveryCodes => "恢复码",
        _ => "登录"
    };

    public static string Badge(VaultItemKind kind) => kind switch
    {
        VaultItemKind.Server => "SRV",
        VaultItemKind.Database => "DB",
        VaultItemKind.SshKey => "KEY",
        VaultItemKind.ApiCredential => "API",
        VaultItemKind.Cluster => "CLU",
        VaultItemKind.SecureNote => "TXT",
        VaultItemKind.Wifi => "WIFI",
        VaultItemKind.PaymentCard => "CARD",
        VaultItemKind.Identity => "ID",
        VaultItemKind.RecoveryCodes => "SOS",
        _ => "WEB"
    };

    public static bool IsPersonal(VaultItemKind kind) => kind is VaultItemKind.SecureNote or VaultItemKind.Wifi
        or VaultItemKind.PaymentCard or VaultItemKind.Identity or VaultItemKind.RecoveryCodes;

    public static bool UsesSshKey(VaultItemKind kind) => kind is VaultItemKind.Server or VaultItemKind.Cluster;

    public static bool HasAccounts(VaultItemKind kind) =>
        kind is VaultItemKind.Login or VaultItemKind.Server or VaultItemKind.Database or VaultItemKind.Cluster;
}
