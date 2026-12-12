using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using PCL.Core.App;

namespace PCL;

public enum BedrockPlatform
{
    Windows,
    Linux
}

public enum BedrockChannel
{
    Stable,
    Preview
}

public enum BedrockDownloadStage
{
    Preparing,
    Connecting,
    Downloading,
    Verifying,
    Installing,
    Completed,
    Cancelled,
    Failed
}

public sealed record BedrockRelease(
    string Version,
    BedrockPlatform Platform,
    BedrockChannel Channel,
    string DownloadUrl,
    string FileName,
    string DownloadType)
{
    public bool IsPreview => Channel == BedrockChannel.Preview;

    public string RequiredServerFile => Platform == BedrockPlatform.Windows ? "bedrock_server.exe" : "bedrock_server";
}

public sealed record BedrockAssetMetadata(
    long ContentLength,
    string? ContentMd5Base64,
    string? ETag,
    DateTimeOffset? LastModified,
    bool SupportsRanges);

public sealed record BedrockDownloadProgress(
    BedrockDownloadStage Stage,
    long DownloadedBytes,
    long? TotalBytes,
    double BytesPerSecond)
{
    public double? Percentage => TotalBytes is > 0
        ? Math.Clamp(DownloadedBytes * 100d / TotalBytes.Value, 0d, 100d)
        : null;
}

public sealed record BedrockVerifiedFile(string Path, string Sha256, BedrockAssetMetadata? Metadata);

public sealed record BedrockCatalogResult(IReadOnlyList<BedrockRelease> Releases, bool UsedCache, string? Warning);

public sealed class BedrockInstallManifest
{
    public string Version { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Platform { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string ContentMd5 { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public DateTimeOffset InstalledAt { get; set; }
    public int FileCount { get; set; }
}

/// <summary>
/// PCL UL：Minecraft 基岩版服务端（Bedrock Dedicated Server）下载与安装。
/// 下载地址全部指向 Mojang 官方 CDN；历史版本清单取自 Bedrock-OSS 维护的版本索引（只索引官方链接），
/// 不抓取第三方站点，也不分发客户端安装包。
/// </summary>
public static class BedrockDownloadService
{
    public const string OfficialLinksApi = "https://net-secondary.web.minecraft-services.net/api/v1.0/download/links";
    public const string VersionHistoryApi = "https://raw.githubusercontent.com/Bedrock-OSS/BDS-Versions/main/versions.json";
    private const string DefaultCdnRoot = "https://www.minecraft.net/bedrockdedicatedserver";
    public const string OfficialDownloadPage = "https://www.minecraft.net/en-us/download/server/bedrock";
    public const string OfficialStorePage = "ms-windows-store://pdp/?productid=9NBLGGH2JHXJ";
    private const string UserAgent = "PCLUL-Bedrock/1.02.1 Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
    private const int MaxAttempts = 6;
    private const int MaxDownloadSegments = 4;
    private const long SegmentThreshold = 4L * 1024 * 1024;
    private const int MaxRedirects = 5;
    private static readonly JsonSerializerOptions CacheJsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly Regex VersionRegex = new(@"bedrock-server-(\d+(?:\.\d+){1,3})\.zip$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HttpClient MetadataClient = CreateClient(TimeSpan.FromSeconds(40));
    private static readonly HttpClient DownloadClient = CreateClient(TimeSpan.FromMinutes(30));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = MaxRedirects,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        return new HttpClient(handler) { Timeout = timeout };
    }

    public static async Task<BedrockCatalogResult> FetchCatalogAsync(CancellationToken cancellationToken = default)
    {
        Exception? liveError = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OfficialLinksApi);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await MetadataClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var releases = ParseCatalog(json);
            SaveCache(releases);
            return new BedrockCatalogResult(releases, false, null);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient 超时也会抛 TaskCanceledException，不能当成用户取消。
            liveError = ex;
            ModBase.Log(ex, "[Bedrock] 官方下载索引请求超时，尝试使用本地缓存", ModBase.LogLevel.Debug);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            liveError = ex;
            ModBase.Log(ex, "[Bedrock] 官方下载索引获取失败，尝试使用本地缓存", ModBase.LogLevel.Debug);
        }

        var cached = TryLoadCache();
        if (cached is not null)
        {
            return new BedrockCatalogResult(cached, true,
                $"官方索引不可用，已使用 {cached.Count} 条本地缓存。原因：{liveError?.Message ?? "未知错误"}");
        }

        throw new IOException("无法获取 Minecraft 基岩版服务端版本列表，请检查网络后重试。", liveError);
    }


    /// <summary>
    ///     获取完整历史版本清单。官方索引只返回“最新一条”，这里改用 Bedrock-OSS 维护的版本索引
    ///     （只记录 Mojang 官方 CDN 的版本号，下载地址按官方固定路径拼出），失败时退回官方索引或本地缓存。
    /// </summary>
    public static async Task<BedrockCatalogResult> FetchVersionListAsync(
        CancellationToken cancellationToken = default)
    {
        Exception? liveError = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, VersionHistoryApi);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await MetadataClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var releases = ParseVersionHistory(json);
            if (releases.Count < 2)
                throw new FormatException("版本索引内容不足，已回退到官方索引。");
            SaveCache(releases);
            return new BedrockCatalogResult(releases, false, null);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            liveError = ex;
            ModBase.Log(ex, "[Bedrock] 历史版本索引请求超时，尝试使用缓存", ModBase.LogLevel.Debug);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            liveError = ex;
            ModBase.Log(ex, "[Bedrock] 历史版本索引获取失败，尝试使用缓存", ModBase.LogLevel.Debug);
        }

        var cached = TryLoadCache();
        if (cached is { Count: > 2 })
        {
            return new BedrockCatalogResult(cached, true,
                $"历史版本索引不可用，已使用 {cached.Count} 条本地缓存。原因：{liveError?.Message ?? "未知错误"}");
        }

        var fallback = await FetchCatalogAsync(cancellationToken).ConfigureAwait(false);
        return fallback with
        {
            Warning = $"历史版本索引不可用，只能列出最新版本。原因：{liveError?.Message ?? "未知错误"}"
        };
    }

    private static IReadOnlyList<BedrockRelease> ParseVersionHistory(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var cdnRoot = root.TryGetProperty("cdn_root", out var cdnElement)
            ? cdnElement.GetString() ?? DefaultCdnRoot
            : DefaultCdnRoot;
        cdnRoot = cdnRoot.TrimEnd('/');

        var platforms = new[]
        {
            (Key: "windows", Platform: BedrockPlatform.Windows, Folder: "bin-win",
                StableType: "serverBedrockWindows", PreviewType: "serverBedrockPreviewWindows"),
            (Key: "linux", Platform: BedrockPlatform.Linux, Folder: "bin-linux",
                StableType: "serverBedrockLinux", PreviewType: "serverBedrockPreviewLinux")
        };

        var releases = new List<BedrockRelease>();
        foreach (var item in platforms)
        {
            if (!root.TryGetProperty(item.Key, out var node) || node.ValueKind != JsonValueKind.Object)
                continue;

            var versions = new List<string>();
            if (node.TryGetProperty("versions", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                versions.AddRange(list.EnumerateArray()
                    .Select(element => element.GetString())
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!));
            }

            var stable = node.TryGetProperty("stable", out var stableElement) ? stableElement.GetString() : null;
            if (!string.IsNullOrWhiteSpace(stable) &&
                !versions.Contains(stable!, StringComparer.OrdinalIgnoreCase))
                versions.Add(stable!);

            foreach (var version in versions)
                AddHistoryRelease(releases, cdnRoot, item.Folder, item.Platform, BedrockChannel.Stable,
                    item.StableType, version);

            var preview = node.TryGetProperty("preview", out var previewElement)
                ? previewElement.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(preview))
                AddHistoryRelease(releases, cdnRoot, item.Folder, item.Platform, BedrockChannel.Preview,
                    item.PreviewType, preview!);
        }

        if (releases.Count == 0)
            throw new FormatException("版本索引格式不正确：没有解析到任何版本。");

        return releases
            .GroupBy(release => (release.Platform, release.Version), StringTupleComparer.Instance)
            .Select(group => group.OrderBy(release => release.Channel == BedrockChannel.Stable ? 0 : 1).First())
            .OrderByDescending(release => ParseVersionNumber(release.Version))
            .ThenBy(release => release.Platform == BedrockPlatform.Windows ? 0 : 1)
            .ToArray();
    }

    private static void AddHistoryRelease(ICollection<BedrockRelease> releases, string cdnRoot, string folder,
        BedrockPlatform platform, BedrockChannel channel, string downloadType, string version)
    {
        version = version.Trim();
        var fileName = $"bedrock-server-{version}.zip";
        if (!VersionRegex.IsMatch(fileName))
            return;

        var url = $"{cdnRoot}/{folder}/{fileName}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !IsTrustedDownloadHost(uri.Host))
            return;

        releases.Add(new BedrockRelease(version, platform, channel, uri.AbsoluteUri, fileName, downloadType));
    }

    private static Version ParseVersionNumber(string version)
    {
        var parts = version.Split('.');
        var numbers = new int[4];
        for (var i = 0; i < parts.Length && i < 4; i++)
            int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[i]);
        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    private sealed class StringTupleComparer : IEqualityComparer<(BedrockPlatform Platform, string Version)>
    {
        public static readonly StringTupleComparer Instance = new();

        public bool Equals((BedrockPlatform Platform, string Version) x, (BedrockPlatform Platform, string Version) y)
        {
            return x.Platform == y.Platform && string.Equals(x.Version, y.Version, StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode((BedrockPlatform Platform, string Version) obj)
        {
            return HashCode.Combine(obj.Platform, obj.Version.ToLowerInvariant());
        }
    }

    private static IReadOnlyList<BedrockRelease> ParseCatalog(string json)    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("links", out var links) ||
            links.ValueKind != JsonValueKind.Array)
            throw new FormatException("官方下载索引格式不正确：缺少 result.links。");

        var expectedTypes = new[]
        {
            "serverBedrockWindows",
            "serverBedrockLinux",
            "serverBedrockPreviewWindows",
            "serverBedrockPreviewLinux"
        };
        // 【修复】只强制要求 Windows/Linux 正式版两条：官方索引在两次预览版发布之间会缺少
        // serverBedrockPreview* 条目，原实现要求四条齐全，会让整个基岩版下载页直接报
        // “获取版本列表失败”，连可用的正式版也一起无法下载（UI 本身已支持缺项）。
        var requiredTypes = new[]
        {
            "serverBedrockWindows",
            "serverBedrockLinux"
        };
        var releases = new Dictionary<string, BedrockRelease>(StringComparer.OrdinalIgnoreCase);

        foreach (var link in links.EnumerateArray())
        {
            if (!link.TryGetProperty("downloadType", out var typeElement) ||
                !link.TryGetProperty("downloadUrl", out var urlElement))
                continue;

            var type = typeElement.GetString() ?? "";
            if (!expectedTypes.Contains(type, StringComparer.OrdinalIgnoreCase))
                continue;

            var url = urlElement.GetString() ?? "";
            var release = TryCreateRelease(type, url);
            if (release is not null)
                releases[type] = release;
        }

        var missing = requiredTypes.Where(type => !releases.ContainsKey(type)).ToArray();
        if (missing.Length > 0)
            throw new FormatException("官方下载索引缺少条目：" + string.Join(", ", missing));

        return releases.Values
            .OrderBy(release => release.Channel == BedrockChannel.Stable ? 0 : 1)
            .ThenBy(release => release.Platform == BedrockPlatform.Windows ? 0 : 1)
            .ToArray();
    }

    private static BedrockRelease? TryCreateRelease(string downloadType, string downloadUrl)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !IsTrustedDownloadHost(uri.Host))
            return null;

        var fileName = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
            return null;

        var match = VersionRegex.Match(fileName);
        if (!match.Success)
            return null;

        BedrockPlatform platform;
        BedrockChannel channel;
        switch (downloadType.ToLowerInvariant())
        {
            case "serverbedrockwindows":
                platform = BedrockPlatform.Windows;
                channel = BedrockChannel.Stable;
                break;
            case "serverbedrocklinux":
                platform = BedrockPlatform.Linux;
                channel = BedrockChannel.Stable;
                break;
            case "serverbedrockpreviewwindows":
                platform = BedrockPlatform.Windows;
                channel = BedrockChannel.Preview;
                break;
            case "serverbedrockpreviewlinux":
                platform = BedrockPlatform.Linux;
                channel = BedrockChannel.Preview;
                break;
            default:
                return null;
        }

        return new BedrockRelease(match.Groups[1].Value, platform, channel, uri.AbsoluteUri, fileName, downloadType);
    }

    private static bool IsTrustedDownloadHost(string host)
    {
        return host.Equals("www.minecraft.net", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("minecraft.net", StringComparison.OrdinalIgnoreCase);
    }

    private static string CachePath => Path.Combine(ModBase.pathTemp, "Cache", "Bedrock", "links.json");

    private static void SaveCache(IReadOnlyList<BedrockRelease> releases)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var model = new CacheModel
            {
                SavedAt = DateTimeOffset.Now,
                Releases = releases.Select(release => new CacheRelease
                {
                    Version = release.Version,
                    Platform = release.Platform.ToString(),
                    Channel = release.Channel.ToString(),
                    DownloadUrl = release.DownloadUrl,
                    FileName = release.FileName,
                    DownloadType = release.DownloadType
                }).ToList()
            };
            var tempPath = CachePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(model, CacheJsonOptions));
            File.Move(tempPath, CachePath, true);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 写入版本缓存失败", ModBase.LogLevel.Debug);
        }
    }

    private static IReadOnlyList<BedrockRelease>? TryLoadCache()
    {
        try
        {
            if (!File.Exists(CachePath))
                return null;
            var json = File.ReadAllText(CachePath);
            var model = JsonSerializer.Deserialize<CacheModel>(json);
            if (model?.Releases is null || model.Releases.Count == 0)
                return null;

            var releases = model.Releases
                .Select(item =>
                {
                    var expectedFileName = $"bedrock-server-{item.Version}.zip";
                    if (!VersionRegex.IsMatch(expectedFileName) ||
                        !string.Equals(item.FileName, expectedFileName, StringComparison.OrdinalIgnoreCase) ||
                        !Enum.TryParse<BedrockPlatform>(item.Platform, true, out var platform) ||
                        !Enum.TryParse<BedrockChannel>(item.Channel, true, out var channel))
                        return null;
                    var release = TryCreateRelease(item.DownloadType, item.DownloadUrl);
                    return release is not null && release.Platform == platform && release.Channel == channel &&
                           string.Equals(release.Version, item.Version, StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(release.FileName, item.FileName, StringComparison.OrdinalIgnoreCase)
                        ? release
                        : null;
                })
                .Where(release => release is not null)
                .Cast<BedrockRelease>()
                .ToArray();

            // 【修复】缓存同样只要求 Windows/Linux 正式版两条：预览条目暂时缺失时缓存仍应可用，
            // 否则会判定“无缓存可用”，让整个页面在官方索引缺项时一起失败。
            var hasStableWindows = releases.Any(release =>
                release.Platform == BedrockPlatform.Windows && release.Channel == BedrockChannel.Stable);
            var hasStableLinux = releases.Any(release =>
                release.Platform == BedrockPlatform.Linux && release.Channel == BedrockChannel.Stable);
            return hasStableWindows && hasStableLinux ? releases : null;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 读取版本缓存失败", ModBase.LogLevel.Debug);
            return null;
        }
    }

    /// <summary>
    ///     下载地址候选：配置了镜像时先走镜像，失败重试时自动回退到 minecraft.net 官方地址。
    /// </summary>
    private static IReadOnlyList<string> GetDownloadUrls(BedrockRelease release)
    {
        var urls = new List<string>();
        var mirror = (Config.Download.BedrockMirror ?? "").Trim();
        if (mirror.Length > 0 &&
            Uri.TryCreate(mirror, UriKind.Absolute, out var mirrorUri) &&
            mirrorUri.Scheme == Uri.UriSchemeHttps &&
            Uri.TryCreate(release.DownloadUrl, UriKind.Absolute, out var officialUri) &&
            Uri.TryCreate(mirrorUri, officialUri.PathAndQuery.TrimStart('/'), out var mirroredUri))
        {
            urls.Add(mirroredUri.AbsoluteUri);
        }

        if (!urls.Contains(release.DownloadUrl, StringComparer.OrdinalIgnoreCase))
            urls.Add(release.DownloadUrl);
        return urls;
    }

    public static string GetCachePath(BedrockRelease release)
    {
        var folder = Path.Combine(ModBase.pathTemp, "Cache", "Bedrock",
            release.Platform.ToString().ToLowerInvariant() + "-" + release.Channel.ToString().ToLowerInvariant());
        return Path.Combine(folder, release.FileName);
    }

    public static async Task<BedrockAssetMetadata?> ProbeAsync(BedrockRelease release, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, release.DownloadUrl);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await MetadataClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return BuildMetadata(response, true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ModBase.Log("[Bedrock] HEAD 探测超时，改用 Range 探测：" + release.DownloadUrl, ModBase.LogLevel.Debug);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] HEAD 探测失败，改用 Range 探测：" + release.DownloadUrl, ModBase.LogLevel.Debug);
        }

        try
        {
            using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, release.DownloadUrl);
            rangeRequest.Headers.UserAgent.ParseAdd(UserAgent);
            rangeRequest.Headers.Range = new RangeHeaderValue(0, 0);
            using var rangeResponse = await MetadataClient.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (rangeResponse.StatusCode == HttpStatusCode.PartialContent)
                return BuildMetadata(rangeResponse, true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ModBase.Log("[Bedrock] Range 探测超时：" + release.DownloadUrl, ModBase.LogLevel.Debug);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] Range 探测失败：" + release.DownloadUrl, ModBase.LogLevel.Debug);
        }

        return null;
    }

    private static BedrockAssetMetadata BuildMetadata(HttpResponseMessage response, bool supportsRanges)
    {
        var contentLength = response.Content.Headers.ContentLength ?? 0;
        if (response.StatusCode == HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentRange?.Length is > 0)
            contentLength = response.Content.Headers.ContentRange.Length.Value;

        var md5Bytes = response.Content.Headers.ContentMD5;
        return new BedrockAssetMetadata(
            contentLength,
            md5Bytes is { Length: > 0 } ? Convert.ToBase64String(md5Bytes) : null,
            response.Headers.ETag?.Tag,
            response.Content.Headers.LastModified,
            supportsRanges || response.Headers.AcceptRanges.Contains("bytes"));
    }

    public static async Task<BedrockVerifiedFile> DownloadAsync(BedrockRelease release, string outputPath,
        BedrockAssetMetadata? metadata, IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? throw new IOException("基岩版下载路径无效"));

        if (File.Exists(outputPath))
        {
            var existingHash = await TryVerifyFileAsync(outputPath, release, metadata, cancellationToken).ConfigureAwait(false);
            if (existingHash is not null)
            {
                var length = new FileInfo(outputPath).Length;
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Verifying, length, length, 0));
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Completed, length, length, 0));
                return new BedrockVerifiedFile(outputPath, existingHash, metadata);
            }
            TryDelete(outputPath);
        }

        metadata ??= await TryProbeAsync(release, cancellationToken).ConfigureAwait(false);
        var expectedSize = metadata?.ContentLength > 0 ? metadata.ContentLength : -1;
        var partPath = outputPath + ".part";
        Exception? lastError = null;

        if (expectedSize > 0 && File.Exists(partPath) && new FileInfo(partPath).Length == expectedSize)
        {
            try
            {
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Verifying, expectedSize, expectedSize, 0));
                var hash = await VerifyPartAsync(partPath, release, metadata, cancellationToken).ConfigureAwait(false);
                Promote(partPath, outputPath);
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Completed, expectedSize, expectedSize, 0));
                return new BedrockVerifiedFile(outputPath, hash, metadata);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                TryDelete(partPath);
            }
        }

        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Preparing, 0, expectedSize > 0 ? expectedSize : null, 0));
        var downloadUrls = GetDownloadUrls(release);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var currentUrl = downloadUrls[Math.Min(attempt, downloadUrls.Count - 1)];
                await DownloadFromUrlAsync(currentUrl, partPath, expectedSize, progress, cancellationToken)
                    .ConfigureAwait(false);
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Verifying,
                    new FileInfo(partPath).Length, expectedSize > 0 ? expectedSize : null, 0));
                var hash = await VerifyPartAsync(partPath, release, metadata, cancellationToken).ConfigureAwait(false);
                Promote(partPath, outputPath);
                var length = new FileInfo(outputPath).Length;
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Completed, length, length, 0));
                return new BedrockVerifiedFile(outputPath, hash, metadata);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 到达这里的 OperationCanceledException 是 HttpClient 超时，按可重试错误处理。
                lastError = ex;
                ModBase.Log(ex, $"[Bedrock] 下载失败（第 {attempt + 1} 次）：{release.FileName}", ModBase.LogLevel.Debug);
                if (attempt == 0)
                {
                    var refreshed = await TryProbeAsync(release, cancellationToken).ConfigureAwait(false);
                    if (refreshed is not null)
                    {
                        metadata = refreshed;
                        expectedSize = refreshed.ContentLength > 0 ? refreshed.ContentLength : -1;
                    }
                }
            }

            if (attempt < MaxAttempts - 1)
                await Task.Delay(500 + attempt * 400, cancellationToken).ConfigureAwait(false);
        }

        throw new IOException("Minecraft 基岩版服务端下载失败，已保留断点文件以便重试。", lastError);
    }

    private static async Task<BedrockAssetMetadata?> TryProbeAsync(BedrockRelease release, CancellationToken cancellationToken)
    {
        try
        {
            return await ProbeAsync(release, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 无法获取文件元数据，继续下载并在完成后做 ZIP 校验", ModBase.LogLevel.Debug);
            return null;
        }
    }

    /// <summary>
    ///     下载文件。文件足够大且长度已知时使用分段（多连接）下载，否则退回单连接；
    ///     两种情况都保留断点续传：单连接靠 <c>.part</c> 的长度，分段靠每个分段的 <c>.segN</c> 文件。
    /// </summary>
    private static async Task DownloadFromUrlAsync(string url, string partPath, long expectedSize,
        IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (existing > 0 || expectedSize <= SegmentThreshold)
        {
            DeleteSegments(partPath);
            await DownloadSingleStreamAsync(url, partPath, expectedSize, progress, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        try
        {
            await DownloadSegmentedAsync(url, partPath, expectedSize, progress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // 主动取消：保留 .segN 分段文件，下次继续续传
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 分段下载不可用，退回单连接下载", ModBase.LogLevel.Debug);
            DeleteSegments(partPath);
            await DownloadSingleStreamAsync(url, partPath, expectedSize, progress, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static string GetSegmentPath(string partPath, int index)
    {
        return partPath + ".seg" + index;
    }

    private static void DeleteSegments(string partPath)
    {
        for (var i = 0; i < MaxDownloadSegments; i++) TryDelete(GetSegmentPath(partPath, i));
    }

    private static long GetSegmentStart(long totalSize, int count, int index)
    {
        return totalSize * index / count;
    }

    private static long GetSegmentSize(long totalSize, int count, int index)
    {
        return GetSegmentStart(totalSize, count, index + 1) - GetSegmentStart(totalSize, count, index);
    }

    private static async Task DownloadSegmentedAsync(string url, string partPath, long totalSize,
        IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var count = MaxDownloadSegments;
        var lengths = new long[count];
        for (var i = 0; i < count; i++)
        {
            var segmentSize = GetSegmentSize(totalSize, count, i);
            var segmentPath = GetSegmentPath(partPath, i);
            var have = File.Exists(segmentPath) ? new FileInfo(segmentPath).Length : 0;
            if (have > segmentSize)
            {
                TryDelete(segmentPath);
                have = 0;
            }

            lengths[i] = have;
        }

        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Connecting, lengths.Sum(), totalSize, 0));

        using var reporterCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reporter = ReportSegmentedProgressAsync(lengths, totalSize, progress, reporterCts.Token);
        try
        {
            var tasks = new Task[count];
            for (var i = 0; i < count; i++)
            {
                var index = i;
                tasks[index] = DownloadSegmentAsync(url, partPath, totalSize, count, index, lengths,
                    cancellationToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            await reporterCts.CancelAsync().ConfigureAwait(false);
            try
            {
                await reporter.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 进度上报被取消属于正常结束路径
            }
        }

        await using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                         64 * 1024, FileOptions.Asynchronous))
        {
            for (var i = 0; i < count; i++)
            {
                await using var segment = new FileStream(GetSegmentPath(partPath, i), FileMode.Open, FileAccess.Read,
                    FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await segment.CopyToAsync(output, 64 * 1024, cancellationToken).ConfigureAwait(false);
            }
        }

        DeleteSegments(partPath);
        var mergedLength = new FileInfo(partPath).Length;
        if (mergedLength != totalSize)
            throw new IOException($"分段合并后大小不符：{mergedLength}，应为 {totalSize}。");
    }

    private static async Task DownloadSegmentAsync(string url, string partPath, long totalSize, int count, int index,
        long[] lengths, CancellationToken cancellationToken)
    {
        var segmentStart = GetSegmentStart(totalSize, count, index);
        var segmentSize = GetSegmentSize(totalSize, count, index);
        var segmentPath = GetSegmentPath(partPath, index);
        if (lengths[index] >= segmentSize) return;

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var from = segmentStart + lengths[index];
                var to = segmentStart + segmentSize - 1;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
                request.Headers.Range = new RangeHeaderValue(from, to);
                using var response = await DownloadClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.PartialContent)
                    throw new IOException($"下载源未按 Range 返回分段（{(int)response.StatusCode}）。");
                if (response.Content.Headers.ContentRange?.From != from)
                    throw new IOException(
                        $"分段起始位置不符（{response.Content.Headers.ContentRange?.From}，应为 {from}）。");

                await using var output = new FileStream(segmentPath, FileMode.Append, FileAccess.Write, FileShare.Read,
                    64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
                    .ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                        .ConfigureAwait(false);
                    if (read <= 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    Interlocked.Add(ref lengths[index], read);
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (lengths[index] >= segmentSize) return;
                throw new IOException($"分段未下载完整：{lengths[index]}/{segmentSize}。");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                if (attempt == MaxAttempts - 1) throw;
                await Task.Delay(400 + attempt * 300, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task ReportSegmentedProgressAsync(long[] lengths, long totalSize,
        IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        if (progress is null) return;

        var lastBytes = lengths.Sum();
        var lastTick = Stopwatch.GetTimestamp();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                var sum = lengths.Sum();
                var now = Stopwatch.GetTimestamp();
                var elapsed = (now - lastTick) / (double)Stopwatch.Frequency;
                var speed = elapsed > 0 ? Math.Max(0d, (sum - lastBytes) / elapsed) : 0d;
                progress.Report(new BedrockDownloadProgress(BedrockDownloadStage.Downloading, sum, totalSize, speed));
                lastBytes = sum;
                lastTick = now;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常结束
        }
    }

    private static async Task DownloadSingleStreamAsync(string url, string partPath, long expectedSize,
        IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (expectedSize > 0 && existing > expectedSize)
        {
            TryDelete(partPath);
            existing = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Connecting, existing,
            expectedSize > 0 ? expectedSize : null, 0));

        using var response = await DownloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && expectedSize > 0 && existing == expectedSize)
            return;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"下载请求失败：{(int)response.StatusCode} {response.ReasonPhrase}");

        var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
        if (isPartial && existing > 0)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.From != existing)
            {
                TryDelete(partPath);
                throw new IOException($"下载源返回了错误的 Range 起点（{range?.From}，应为 {existing}）。");
            }
        }
        else if (!isPartial && existing > 0)
        {
            ModBase.Log("[Bedrock] 下载源不支持 Range，改为从 0 重新下载", ModBase.LogLevel.Debug);
            TryDelete(partPath);
            existing = 0;
        }

        var actualTotal = isPartial
            ? response.Content.Headers.ContentRange?.Length
            : response.Content.Headers.ContentLength;
        if (expectedSize > 0 && actualTotal is > 0 && actualTotal != expectedSize)
            throw new IOException($"下载源文件大小发生变化：探测为 {expectedSize}，当前为 {actualTotal}。");

        var total = expectedSize;
        if (total <= 0 && isPartial && response.Content.Headers.ContentRange?.Length is > 0)
            total = response.Content.Headers.ContentRange.Length.Value;
        if (total <= 0)
            total = response.Content.Headers.ContentLength ?? -1;

        var append = isPartial && existing > 0;
        await using var output = new FileStream(partPath, append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!append)
            output.SetLength(0);

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        long downloaded = existing;
        long lastBytes = existing;
        long lastTick = Stopwatch.GetTimestamp();
        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Downloading, downloaded,
            total > 0 ? total : null, 0));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
            if (read <= 0)
                break;

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            downloaded += read;

            var now = Stopwatch.GetTimestamp();
            var elapsed = (now - lastTick) / (double)Stopwatch.Frequency;
            if (elapsed >= 0.25)
            {
                var speed = Math.Max(0d, (downloaded - lastBytes) / elapsed);
                progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Downloading, downloaded,
                    total > 0 ? total : null, speed));
                lastBytes = downloaded;
                lastTick = now;
            }
        }

        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (total > 0 && downloaded != total)
            throw new IOException($"下载未完整：已写入 {downloaded}，应为 {total}。");
        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Downloading, downloaded,
            total > 0 ? total : downloaded, 0));
    }

    private static async Task<string> VerifyPartAsync(string path, BedrockRelease release,
        BedrockAssetMetadata? metadata, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path))
                throw new IOException("下载未产生临时文件。");
            var length = new FileInfo(path).Length;
            if (metadata?.ContentLength is > 0 && length != metadata.ContentLength)
                throw new IOException($"文件大小不正确：{length}/{metadata.ContentLength}。");

            if (!string.IsNullOrWhiteSpace(metadata?.ContentMd5Base64))
            {
                await using var md5Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var hash = await MD5.HashDataAsync(md5Stream, cancellationToken).ConfigureAwait(false);
                var actual = Convert.ToBase64String(hash);
                if (!string.Equals(actual, metadata.ContentMd5Base64, StringComparison.Ordinal))
                    throw new IOException("文件 MD5 校验失败，官方 Content-MD5 不匹配。");
            }

            var sha256 = await ComputeSha256Async(path, cancellationToken).ConfigureAwait(false);
            await ValidateZipAsync(path, release, cancellationToken).ConfigureAwait(false);
            return sha256;
        }
        catch (OperationCanceledException)
        {
            // 用户取消校验时保留 .part，下一次还能继续断点续传。
            throw;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private static async Task<string?> TryVerifyFileAsync(string path, BedrockRelease release,
        BedrockAssetMetadata? metadata, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var length = new FileInfo(path).Length;
            if (metadata?.ContentLength is > 0 && length != metadata.ContentLength)
                return null;
            if (!string.IsNullOrWhiteSpace(metadata?.ContentMd5Base64))
            {
                await using var md5Stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var hash = await MD5.HashDataAsync(md5Stream, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(Convert.ToBase64String(hash), metadata.ContentMd5Base64, StringComparison.Ordinal))
                    return null;
            }

            var sha256 = await ComputeSha256Async(path, cancellationToken).ConfigureAwait(false);
            await ValidateZipAsync(path, release, cancellationToken).ConfigureAwait(false);
            return sha256;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ValidateZipAsync(string path, BedrockRelease release, CancellationToken cancellationToken)
    {
        await Task.Run(() => ValidateZipCore(path, release), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>安装前再次验证 ZIP，避免安装过程拿到被替换或损坏的文件。</summary>
    public static void ValidateZipAsyncForInstall(string path, BedrockRelease release)
    {
        ValidateZipCore(path, release);
    }

    private static void ValidateZipCore(string path, BedrockRelease release)
    {
        using var archive = ZipFile.OpenRead(path);
        if (archive.Entries.Count == 0 || archive.Entries.Count > 20000)
            throw new InvalidDataException($"ZIP 条目数量异常：{archive.Entries.Count}。");

        long totalLength = 0;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            var segments = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (Path.IsPathRooted(name) || segments.Any(segment => segment == "..") ||
                name.Contains('\0') || segments.Any(segment => segment.Contains(':')))
                throw new InvalidDataException("ZIP 包含非法路径：" + entry.FullName);

            totalLength += entry.Length;
            if (totalLength > 2L * 1024 * 1024 * 1024)
                throw new InvalidDataException("ZIP 解压后总大小超过 2 GiB。");
            if (entry.CompressedLength > 0 && entry.Length / Math.Max(1L, entry.CompressedLength) > 2000)
                throw new InvalidDataException("ZIP 包含异常高压缩比条目：" + entry.FullName);
        }

        if (!archive.Entries.Any(entry =>
                string.Equals(Path.GetFileName(entry.FullName.Replace('\\', '/')), release.RequiredServerFile,
                    StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"ZIP 中缺少服务端主程序 {release.RequiredServerFile}。");
    }

    private static void Promote(string partPath, string outputPath)
    {
        if (File.Exists(outputPath))
            File.Delete(outputPath);
        File.Move(partPath, outputPath);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        // 【修复】只读或被占用的缓存文件会抛 UnauthorizedAccessException，原实现只吞 IOException，
        // 会让删除失败从校验/下载的 catch 分支再次抛出，把“ZIP 校验失败”等真实原因掩盖成“拒绝访问”。
        catch (UnauthorizedAccessException ex)
        {
            ModBase.Log(ex, "[Bedrock] 删除缓存文件失败（权限不足）：" + path, ModBase.LogLevel.Debug);
        }
    }

    internal sealed class CacheModel
    {
        public DateTimeOffset SavedAt { get; set; }
        public List<CacheRelease> Releases { get; set; } = [];
    }

    internal sealed class CacheRelease
    {
        public string Version { get; set; } = "";
        public string Platform { get; set; } = "";
        public string Channel { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string FileName { get; set; } = "";
        public string DownloadType { get; set; } = "";
    }
}

/// <summary>
/// PCL UL：基岩版服务端安装、目录与启动。安装时保留服务器配置和世界存档。
/// </summary>
public static class BedrockInstallService
{
    public const string ManifestFileName = ".pcl-bedrock.json";
    public const string InstallingMarkerFileName = ".pcl-bedrock.installing";
    // 【修复】packetlimitconfig.json 是服务端网络包限速配置，管理员会手动调整；
    // 更新服务端时若不保护，会被官方包里的默认文件覆盖，导致自定义限速规则丢失。
    private static readonly HashSet<string> ProtectedRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "server.properties", "whitelist.json", "permissions.json", "allowlist.json", "ops.json",
        "packetlimitconfig.json"
    };
    private static readonly HashSet<string> ProtectedRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "worlds", "development_behavior_packs", "development_resource_packs"
    };

    public static string ResolveRootFolder()
    {
        var configured = Config.Download.BedrockInstallFolder;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                return Path.GetFullPath(configured.Trim());
            }
            catch (Exception ex)
            {
                ModBase.Log(ex, "[Bedrock] 配置的安装目录无效，回退到默认目录", ModBase.LogLevel.Debug);
            }
        }

        var baseFolder = ModFolder.mcFolderSelected;
        if (string.IsNullOrWhiteSpace(baseFolder))
            baseFolder = Path.Combine(ModBase.DataPath);
        return Path.Combine(baseFolder, "bedrock");
    }

    public static string GetInstallFolder(BedrockRelease release)
    {
        return Path.Combine(ResolveRootFolder(),
            release.Platform.ToString().ToLowerInvariant() + "-" + release.Channel.ToString().ToLowerInvariant());
    }

    public static bool IsInstallIncomplete(string folder)
    {
        return File.Exists(Path.Combine(folder, InstallingMarkerFileName));
    }

    public static BedrockInstallManifest? ReadManifest(string folder)
    {
        try
        {
            var path = Path.Combine(folder, ManifestFileName);
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<BedrockInstallManifest>(json);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 读取安装清单失败：" + folder, ModBase.LogLevel.Debug);
            return null;
        }
    }

    public static async Task<BedrockInstallManifest> InstallAsync(string zipPath, BedrockRelease release,
        string sha256, BedrockAssetMetadata? metadata, IProgress<BedrockDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() => InstallCore(zipPath, release, sha256, metadata, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private static BedrockInstallManifest InstallCore(string zipPath, BedrockRelease release, string sha256,
        BedrockAssetMetadata? metadata, IProgress<BedrockDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(zipPath))
            throw new IOException("安装包不存在，请先下载。");
        BedrockDownloadService.ValidateZipAsyncForInstall(zipPath, release);
        if (!string.IsNullOrWhiteSpace(sha256))
        {
            using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.SequentialScan);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA256 与下载校验结果不一致，可能被替换。");
        }
        var folder = GetInstallFolder(release);
        if (IsServerRunning(folder))
            throw new InvalidOperationException("检测到该目录下的基岩版服务端正在运行，请先关闭服务器再更新。");

        var tempRoot = Path.Combine(Path.GetTempPath(), "PCLUL", "Bedrock", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Installing, 0, null, 0));

        try
        {
            ZipFile.ExtractToDirectory(zipPath, tempRoot, true);
            var sourceRoot = FindExtractedRoot(tempRoot, release.RequiredServerFile);
            Directory.CreateDirectory(folder);
            var markerPath = Path.Combine(folder, InstallingMarkerFileName);
            File.WriteAllText(markerPath, DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));

            var copied = 0;
            foreach (var sourceFile in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(sourceRoot, sourceFile);
                var destination = Path.Combine(folder, relative);
                if (IsProtected(relative) && File.Exists(destination))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(sourceFile, destination, true);
                copied++;
            }

            var manifest = new BedrockInstallManifest
            {
                Version = release.Version,
                Channel = release.Channel.ToString(),
                Platform = release.Platform.ToString(),
                FileName = release.FileName,
                Sha256 = sha256,
                ContentMd5 = metadata?.ContentMd5Base64 ?? "",
                SourceUrl = release.DownloadUrl,
                InstalledAt = DateTimeOffset.Now,
                FileCount = copied
            };
            var manifestPath = Path.Combine(folder, ManifestFileName);
            var tempManifest = manifestPath + ".tmp";
            File.WriteAllText(tempManifest,
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tempManifest, manifestPath, true);
            File.Delete(markerPath);

            progress?.Report(new BedrockDownloadProgress(BedrockDownloadStage.Completed, 0, null, 0));
            return manifest;
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    private static string FindExtractedRoot(string tempRoot, string requiredFile)
    {
        if (File.Exists(Path.Combine(tempRoot, requiredFile)))
            return tempRoot;

        var candidates = Directory.EnumerateDirectories(tempRoot, "*", SearchOption.AllDirectories)
            .Where(folder => File.Exists(Path.Combine(folder, requiredFile)))
            .OrderBy(folder => folder.Length)
            .ToArray();
        if (candidates.Length >= 1)
            return candidates[0];

        throw new InvalidDataException($"解压后找不到服务端主程序 {requiredFile}。");
    }

    private static bool IsProtected(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        if (ProtectedRootFolders.Contains(segments[0]))
            return true;
        return segments.Length == 1 && ProtectedRootFiles.Contains(segments[0]);
    }

    public static bool IsServerRunning(string folder)
    {
        var root = Path.GetFullPath(folder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcessesByName("bedrock_server"))
        {
            try
            {
                var fileName = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(fileName) &&
                    Path.GetFullPath(fileName).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch
            {
                // 无权读取进程路径时忽略，避免把无权限当成正在运行。
            }
            finally
            {
                process.Dispose();
            }
        }

        return false;
    }

    public static Process StartServer(string folder, BedrockRelease release)
    {
        if (release.Platform != BedrockPlatform.Windows)
            throw new InvalidOperationException("Linux 服务端不能直接从 Windows 启动，请复制启动命令到 Linux 终端。");
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("当前系统不是 Windows，无法直接启动基岩版服务端。");
        if (IsServerRunning(folder))
            throw new InvalidOperationException("该目录下的基岩版服务端已经在运行。");

        var executable = Path.Combine(folder, release.RequiredServerFile);
        if (!File.Exists(executable))
            throw new FileNotFoundException("找不到 bedrock_server.exe，请先下载并安装。", executable);

        var info = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = false
        };
        return Process.Start(info) ?? throw new InvalidOperationException("服务端进程启动失败。");
    }

    public static string GetLinuxCommand(string folder)
    {
        var normalized = Path.GetFullPath(folder).Replace('\\', '/').Replace("\"", "\\\"");
        return $"cd \"{normalized}\" && chmod +x bedrock_server && LD_LIBRARY_PATH=. ./bedrock_server";
    }

    private static void TryDeleteDirectory(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// PCL UL：Microsoft Store 版 Minecraft 基岩版客户端的检测与启动。
/// 客户端安装包由 Microsoft Store 分发，PCL UL 不提供绕过商店的安装包。
/// </summary>
public static class BedrockClientService
{
    public const string StoreProductId = "9NBLGGH2JHXJ";
    public const string StoreUri = "ms-windows-store://pdp/?productid=" + StoreProductId;
    public const string StoreWebPage = "https://apps.microsoft.com/detail/" + StoreProductId;
    private const string PackageFamilyName = "Microsoft.MinecraftUWP_8wekyb3d8bbwe";
    private const string AppUserModelId = PackageFamilyName + "!App";

    public static async Task<string?> GetInstalledVersionAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                ArgumentList =
                {
                    "-NoProfile",
                    "-NonInteractive",
                    "-Command",
                    "(Get-AppxPackage -Name Microsoft.MinecraftUWP | Sort-Object Version -Descending | Select-Object -First 1 -ExpandProperty Version)"
                }
            }
        };
        if (!process.Start())
            return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));
        var outputTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var output = (await outputTask.ConfigureAwait(false)).Trim();
            _ = await errorTask.ConfigureAwait(false);
            return process.ExitCode == 0 && output.Length > 0 ? output.Split('\n')[0].Trim() : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException("检测 Microsoft Store 客户端超时。");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(true);
        }
        catch
        {
            // 进程可能已退出或权限不足，忽略清理失败。
        }
    }

    public static void LaunchClient()
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Minecraft 基岩版客户端只能在 Windows 上启动。");
        var process = Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = "shell:AppsFolder\\" + AppUserModelId,
            UseShellExecute = true
        });
        if (process is null)
            throw new InvalidOperationException("无法启动 Minecraft 基岩版客户端。");
    }

    public static void OpenStore()
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = StoreUri,
                UseShellExecute = true
            });
            if (process is not null)
                return;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 打开 Microsoft Store 失败，改用网页", ModBase.LogLevel.Debug);
        }

        ModBase.OpenWebsite(StoreWebPage);
    }
}

