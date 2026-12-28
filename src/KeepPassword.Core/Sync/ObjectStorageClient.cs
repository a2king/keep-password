using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace KeepPassword.Core.Sync;

internal enum ObjectStorageProvider { S3, Oss, Cos, CustomS3 }

internal sealed record ObjectStorageConnection(ObjectStorageProvider Provider, string Endpoint, string Region,
    string Bucket, string Prefix, string AccessKey, string SecretKey, string SessionToken, bool PathStyle);

internal sealed record ObjectBackupVersion(string Name, DateTimeOffset Created, bool HasKey)
{
    public BackupSummary? Summary { get; init; }
    private const string DateFormat = "yyyyMMdd'T'HHmmssfff'Z'";

    internal static ObjectBackupVersion New(bool hasKey)
    {
        var now = DateTimeOffset.UtcNow;
        var mode = hasKey ? "key" : "data";
        return new ObjectBackupVersion($"{now.ToString(DateFormat, CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}-{mode}.kpb", now, hasKey);
    }

    internal static ObjectBackupVersion? Parse(string name)
    {
        var parts = name.Split('-', 3);
        if (parts.Length != 3 || parts[2] is not ("key.kpb" or "data.kpb") ||
            !Guid.TryParseExact(parts[1], "N", out _) ||
            !DateTimeOffset.TryParseExact(parts[0], DateFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date))
            return null;
        return new ObjectBackupVersion(name, date, parts[2] == "key.kpb");
    }

    public override string ToString() =>
        $"{Created.ToLocalTime():yyyy-MM-dd HH:mm:ss}  ·  {(HasKey ? "数据和密钥" : "仅数据")}  ·  {Name.Split('-')[1][..8]}" +
        (Summary is null ? "" : $"\n{Summary}");
}

internal sealed class ObjectStorageClient(ObjectStorageConnection connection, HttpClient? http = null)
{
    private static readonly HttpClient DefaultHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

    private readonly Uri _endpoint = Validate(connection);
    private readonly string _prefix = connection.Prefix.Trim('/') + "/keeppassword/backups/v1/";

    public static void CheckConnection(ObjectStorageConnection connection) => Validate(connection);

    private static Uri Validate(ObjectStorageConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection is not { Bucket: not null, Region: not null, Prefix: not null, AccessKey: not null,
                SecretKey: not null, SessionToken: not null })
            throw new ArgumentException("对象存储配置不完整。");
        if (!Enum.IsDefined(connection.Provider))
            throw new ArgumentException("请选择对象存储服务商。");
        if (!Uri.TryCreate(connection.Endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw new ArgumentException("请输入 HTTPS Endpoint，例如 https://s3.us-east-1.amazonaws.com。");
        if (connection.Bucket.Length is < 3 or > 63 || connection.Bucket[0] is '.' or '-' ||
            connection.Bucket[^1] is '.' or '-' || connection.Bucket.Contains("..", StringComparison.Ordinal) ||
            connection.Bucket.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.')))
            throw new ArgumentException("Bucket 名称不正确。腾讯云 COS 需包含 APPID。");
        if (connection.Region.Length is 0 or > 64 ||
            connection.Region.Any(c => c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '-')))
            throw new ArgumentException("请输入有效的 Region。");
        if (!HeaderValue(connection.AccessKey) || !HeaderValue(connection.SecretKey) ||
            (connection.SessionToken.Length != 0 && !HeaderValue(connection.SessionToken)))
            throw new ArgumentException("请输入有效的存储访问凭据。");
        if (Encoding.UTF8.GetByteCount(connection.Prefix) > 512 || connection.Prefix.Any(char.IsControl) ||
            connection.Prefix.Split('/').Any(segment => segment is "." or ".."))
            throw new ArgumentException("存储前缀不正确。");
        return uri;
    }

    private static bool HeaderValue(string value) => value.Length is > 0 and <= 8192 &&
        value.All(c => c is >= '!' and <= '~' && c is not (',' or '\\'));

    private string Root => _prefix.TrimStart('/');

    public async Task<IReadOnlyList<ObjectBackupVersion>> ListAsync(CancellationToken ct, bool testOnly = false)
    {
        var versions = new List<ObjectBackupVersion>();
        var marker = "";
        while (true)
        {
            var parameters = new Dictionary<string, string> { ["prefix"] = Root, ["max-keys"] = testOnly ? "1" : "1000" };
            if (marker.Length != 0)
                parameters["marker"] = marker;

            using var response = await SendAsync(HttpMethod.Get, null, parameters, null, ct).ConfigureAwait(false);
            var bytes = await ReadAsync(response, 8 * 1024 * 1024, ct).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var root = XElement.Load(reader);
            if (root.Name.LocalName != "ListBucketResult")
                throw new InvalidDataException("存储服务未返回对象列表。");
            if (testOnly)
                return [];

            var ns = root.Name.Namespace;
            var keys = root.Elements(ns + "Contents").Select(item => (string?)item.Element(ns + "Key")).OfType<string>().ToArray();
            foreach (var key in keys)
            {
                if (key.StartsWith(Root, StringComparison.Ordinal) && ObjectBackupVersion.Parse(key[Root.Length..]) is { } version)
                    versions.Add(version);
            }

            if (!string.Equals((string?)root.Element(ns + "IsTruncated"), "true", StringComparison.OrdinalIgnoreCase))
                return versions.OrderByDescending(item => item.Created).ThenByDescending(item => item.Name, StringComparer.Ordinal).ToArray();
            var next = (string?)root.Element(ns + "NextMarker");
            if (string.IsNullOrEmpty(next))
                next = keys.LastOrDefault();
            if (string.IsNullOrEmpty(next) || next == marker)
                throw new InvalidDataException("存储服务返回了无效的分页标记。");
            marker = next;
        }
    }

    public async Task<ObjectBackupVersion> DescribeAsync(ObjectBackupVersion version, CancellationToken ct)
    {
        if (connection.Provider != ObjectStorageProvider.Oss || version.Summary is not null) return version;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var response = await SendAsync(HttpMethod.Head, Root + version.Name, [], null, timeout.Token).ConfigureAwait(false);
            if (response.Headers.TryGetValues(BackupSummary.Header, out var values))
                return version with { Summary = BackupSummary.Parse(values.FirstOrDefault()) };
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            // Read-only policies and older objects may not supply HEAD metadata.
        }
        return version;
    }

    public async Task PutAsync(ObjectBackupVersion version, byte[] bytes, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Put, Root + version.Name, [], bytes, ct, version.Summary).ConfigureAwait(false);
    }

    public async Task<byte[]> DownloadAsync(ObjectBackupVersion version, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, Root + version.Name, [], null, ct).ConfigureAwait(false);
        return await ReadAsync(response, ObjectBackup.MaxBytes, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? key, Dictionary<string, string> parameters,
        byte[]? bytes, CancellationToken ct, BackupSummary? summary = null)
    {
        using var request = BuildRequest(method, key, parameters, bytes, DateTimeOffset.UtcNow, summary);
        var response = await (http ?? DefaultHttp).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return response;

        var status = response.StatusCode;
        response.Dispose();
        var message = status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "存储服务拒绝访问。请检查访问凭据、Region 和对象权限。",
            HttpStatusCode.NotFound => "找不到 Bucket 或所选备份。",
            HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect => "存储服务要求重定向，请检查 Endpoint 和 Region。",
            _ => $"对象存储请求失败（HTTP {(int)status}）。"
        };
        throw new HttpRequestException(message, null, status);
    }

    internal HttpRequestMessage BuildRequest(HttpMethod method, string? key, Dictionary<string, string> parameters,
        byte[]? bytes, DateTimeOffset now, BackupSummary? summary = null)
    {
        var pathStyle = connection.Provider switch
        {
            ObjectStorageProvider.S3 => connection.PathStyle || connection.Bucket.Contains('.'),
            ObjectStorageProvider.CustomS3 => connection.PathStyle,
            _ => false
        };
        var path = key is null ? "/" : "/" + EncodePath(key);
        var bucketPath = "/" + connection.Bucket + path;
        var canonicalQuery = string.Join('&', parameters.OrderBy(pair => Escape(pair.Key), StringComparer.Ordinal)
            .Select(pair => $"{Escape(pair.Key)}={Escape(pair.Value)}"));
        var host = pathStyle ? _endpoint.Authority : connection.Bucket + "." + _endpoint.Authority;
        var request = new HttpRequestMessage(method, new Uri("https://" + host + (pathStyle ? bucketPath : path) +
            (canonicalQuery.Length == 0 ? "" : "?" + canonicalQuery)));
        if (bytes is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }
        request.Headers.Host = host;
        switch (connection.Provider)
        {
            case ObjectStorageProvider.Cos:
                SignCos(request, path, parameters, now);
                break;
            case ObjectStorageProvider.Oss:
                SignV4(request, bucketPath, canonicalQuery, bytes, now, oss: true, summary);
                break;
            default:
                SignV4(request, pathStyle ? bucketPath : path, canonicalQuery, bytes, now, oss: false);
                break;
        }
        return request;
    }

    private void SignV4(HttpRequestMessage request, string path, string query, byte[]? bytes, DateTimeOffset now, bool oss, BackupSummary? summary = null)
    {
        var algorithm = oss ? "OSS4-HMAC-SHA256" : "AWS4-HMAC-SHA256";
        var headerPrefix = oss ? "x-oss-" : "x-amz-";
        var date = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = date[..8];
        var hash = oss ? "UNSIGNED-PAYLOAD" : Hex(SHA256.HashData(bytes ?? []));
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [headerPrefix + "content-sha256"] = hash,
            [headerPrefix + "date"] = date
        };
        if (oss && summary is not null && request.Method == HttpMethod.Put)
            headers[BackupSummary.Header] = summary.WireValue;
        if (connection.SessionToken.Length != 0)
            headers[headerPrefix + "security-token"] = connection.SessionToken;
        foreach (var pair in headers)
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        if (oss && request.Content is not null)
            headers["content-type"] = request.Content.Headers.ContentType!.MediaType!;
        if (!oss)
            headers["host"] = request.Headers.Host!;

        var signedHeaders = oss ? "" : string.Join(';', headers.Keys);
        var canonicalHeaders = string.Concat(headers.Select(pair => pair.Key + ":" + pair.Value + "\n"));
        var canonical = $"{request.Method}\n{path}\n{query}\n{canonicalHeaders}\n{signedHeaders}\n{hash}";
        var service = oss ? "oss" : "s3";
        var terminal = oss ? "aliyun_v4_request" : "aws4_request";
        var scope = $"{day}/{connection.Region}/{service}/{terminal}";
        var toSign = $"{algorithm}\n{date}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Encoding.UTF8.GetBytes((oss ? "aliyun_v4" : "AWS4") + connection.SecretKey);
        try
        {
            foreach (var part in new[] { day, connection.Region, service, terminal })
            {
                var next = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
                CryptographicOperations.ZeroMemory(key);
                key = next;
            }

            var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
            var authorization = oss
                ? $"{algorithm} Credential={connection.AccessKey}/{scope}, Signature={signature}"
                : $"{algorithm} Credential={connection.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private void SignCos(HttpRequestMessage request, string path, Dictionary<string, string> parameters, DateTimeOffset now)
    {
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = request.Headers.Host! };
        if (request.Content is { } content)
        {
            headers["content-length"] = content.Headers.ContentLength!.Value.ToString(CultureInfo.InvariantCulture);
            headers["content-type"] = content.Headers.ContentType!.MediaType!;
        }
        if (connection.SessionToken.Length != 0)
        {
            request.Headers.TryAddWithoutValidation("x-cos-security-token", connection.SessionToken);
            headers["x-cos-security-token"] = connection.SessionToken;
        }
        var query = string.Join('&', parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{Escape(pair.Key)}={Escape(pair.Value)}"));
        var canonicalHeaders = string.Join('&', headers.Select(pair => $"{pair.Key}={Escape(pair.Value)}"));
        // COS signs the decoded path, while the HTTP request URI uses encoded path segments.
        var canonical = $"{request.Method.Method.ToLowerInvariant()}\n{Uri.UnescapeDataString(path)}\n{query}\n{canonicalHeaders}\n";
        var time = $"{now.AddMinutes(-1).ToUnixTimeSeconds()}\u003b{now.AddMinutes(5).ToUnixTimeSeconds()}";
        var signKey = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(connection.SecretKey), Encoding.UTF8.GetBytes(time)));
        var toSign = $"sha1\n{time}\n{Hex(SHA1.HashData(Encoding.UTF8.GetBytes(canonical)))}\n";
        var signature = Hex(HMACSHA1.HashData(Encoding.UTF8.GetBytes(signKey), Encoding.UTF8.GetBytes(toSign)));
        var headerList = string.Join(';', headers.Keys);
        var queryList = string.Join(';', parameters.Keys.Order(StringComparer.Ordinal));
        request.Headers.TryAddWithoutValidation("Authorization", $"q-sign-algorithm=sha1&q-ak={connection.AccessKey}" +
            $"&q-sign-time={time}&q-key-time={time}&q-header-list={headerList}&q-url-param-list={queryList}&q-signature={signature}");
    }

    private static async Task<byte[]> ReadAsync(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("对象存储返回的内容超过大小上限。");

        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var result = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
        {
            if (result.Length + read > limit)
                throw new InvalidDataException("对象存储返回的内容超过大小上限。");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
    private static string EncodePath(string value) => string.Join('/', value.Split('/').Select(Escape));
    private static string Hex(byte[] value) => Convert.ToHexString(value).ToLowerInvariant();
}
