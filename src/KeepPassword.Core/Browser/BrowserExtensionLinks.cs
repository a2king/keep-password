namespace KeepPassword.Core.Browser;

/// <summary>商店扩展和本地侧载扩展的标识。</summary>
public static class BrowserExtensionLinks
{
    public const string ChromeStoreExtensionId = "ecbikdbafaiflkgkniadmgeoklaaadfd";
    public const string EdgeCrxId = "lbkhkkkmnbhnnmimhadmjappokdfkpgd";

    /// <summary>安装包里的扩展带固定公钥，本地安装的 ID 不随目录变化。</summary>
    public const string SideloadExtensionId = "bibdfccmihfikkeofkdelgkafliopchk";
    public const string EdgeStoreId = "0RDCKGQT5LVS";
    public const string EdgeProductId = "86f41962-78cf-4dae-a65f-19bd2bad5e8a";

    public const string EdgeStoreUrl =
        "https://microsoftedge.microsoft.com/addons/detail/lbkhkkkmnbhnnmimhadmjappokdfkpgd";

    /// <summary>私有扩展：需通过商店页连接/邀请后才能打开。</summary>
    public const bool EdgeStoreIsPrivate = true;
}
