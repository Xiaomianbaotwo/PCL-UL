using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Utils;
using PCL.Network;
using PCL.Network.Loaders;

namespace PCL;

/// <summary>
/// 从 PCL UL 的 GitHub Releases 读取更新，并把下载地址交给加速预设处理。
/// </summary>
public class UpdatesGitHubReleaseModel : IUpdateSource
{
    private const string ReleasesApi = "https://api.github.com/repos/Xiaomianbaotwo/PCL-UL/releases?per_page=30";
    private static readonly string[] ApiProxyPrefixes =
    {
        "https://gh-proxy.org/",
        "https://gh-proxy.com/"
    };

    private JsonArray? _releases;

    public string SourceName { get; set; } = "GitHub Releases";

    public bool IsAvailable()
    {
        return true;
    }

    public bool RefreshCache()
    {
        _releases = null;
        return true;
    }

    public VersionDataModel GetLatestVersion(UpdateChannel channel, UpdateArch arch)
    {
        var release = GetRelease(channel);
        var asset = GetAsset(release, arch)
                    ?? throw new Exception("GitHub Release 中找不到当前架构的更新文件");
        var assetName = asset["name"]?.ToString() ?? "";
        return new VersionDataModel
        {
            VersionName = GetVersionName(release),
            VersionCode = 0,
            Sha256 = GetSha256(asset, release, assetName),
            Source = SourceName,
            Changelog = release["body"]?.ToString() ?? ""
        };
    }

    public bool IsLatest(UpdateChannel channel, UpdateArch arch, SemVer currentVersion, int currentVersionCode)
    {
        return currentVersion >= SemVer.Parse(GetLatestVersion(channel, arch).VersionName);
    }

    public VersionAnnouncementDataModel GetAnnouncementList()
    {
        return new VersionAnnouncementDataModel { Content = new List<VersionAnnouncementContentModel>() };
    }

    public List<ModLoader.LoaderBase> GetDownloadLoader(UpdateChannel channel, UpdateArch arch, string output)
    {
        var release = GetRelease(channel);
        var asset = GetAsset(release, arch)
                    ?? throw new Exception("GitHub Release 中找不到当前架构的更新文件");
        var assetName = asset["name"]?.ToString() ?? "";
        var assetSize = asset["size"]?.GetValue<long>() ?? -1;
        var sha256 = GetSha256(asset, release, assetName);
        // 【修复】没有 SHA-256 时旧实现会把 null 传给下载器并跳过校验；
        // 现在直接拒绝，避免未校验的更新文件进入安装流程。
        if (string.IsNullOrWhiteSpace(sha256))
            throw new Exception("GitHub Release 未提供更新文件的 SHA-256，已拒绝下载未校验的更新");
        var url = asset["browser_download_url"]?.ToString();
        if (string.IsNullOrWhiteSpace(url))
            throw new Exception("GitHub Release 资产没有下载地址");

        var urls = UpdateAcceleration.BuildUrls(url);
        var loaders = new List<ModLoader.LoaderBase>();
        loaders.Add(new ModLoader.LoaderTask<int, List<DownloadFile>>(Lang.Text("Update.Task.GetDownloadInfo"),
            load =>
            {
                load.output = new List<DownloadFile>
                {
                    new(urls, output,
                        new ModBase.FileChecker(1024 * 1024, assetSize, sha256, canUseExistsFile: false))
                };
            }));
        loaders.Add(new LoaderDownload(Lang.Text("Update.Task.DownloadUpdateFile"), new List<DownloadFile>()));
        return loaders;
    }

    /// <summary>
    /// PCL UL：更新文件使用支持断点续传的下载器，失败后保留 .part 文件，下次继续。
    /// </summary>
    public List<ModLoader.LoaderBase> GetResumableDownloadLoader(UpdateChannel channel, UpdateArch arch, string output)
    {
        var release = GetRelease(channel);
        var asset = GetAsset(release, arch)
                    ?? throw new Exception("GitHub Release 中找不到当前架构的更新文件");
        var assetName = asset["name"]?.ToString() ?? "";
        var assetSize = asset["size"]?.GetValue<long>() ?? -1;
        var sha256 = GetSha256(asset, release, assetName);
        // 【修复】GitHub 资产没有 digest 且 Release 正文也没有哈希时，旧实现仍会下载并跳过校验；
        // 现在直接拒绝，避免未校验的更新文件进入安装流程。
        if (string.IsNullOrWhiteSpace(sha256))
            throw new Exception("GitHub Release 未提供更新文件的 SHA-256，已拒绝下载未校验的更新");
        var url = asset["browser_download_url"]?.ToString();
        if (string.IsNullOrWhiteSpace(url))
            throw new Exception("GitHub Release 资产没有下载地址");

        var urls = UpdateAcceleration.BuildUrls(url);
        return new List<ModLoader.LoaderBase>
        {
            new ModLoader.LoaderTask<int, int>(Lang.Text("Update.Task.DownloadUpdateFile"), _ =>
                UpdateResumableDownload.Download(urls, output, assetSize, sha256)),
            new ModLoader.LoaderTask<int, int>(Lang.Text("Update.Task.Check"), _ =>
            {
                if (string.IsNullOrWhiteSpace(sha256))
                {
                    // 【修复】下载后再次拦截无哈希的更新文件，避免调用方绕过上面的检查。
                    throw new Exception("GitHub Release 未提供更新文件的 SHA-256，已拒绝安装未校验的更新");
                }

                var curHash = ModBase.GetFileSHA256(output);
                if ((curHash ?? "") != sha256)
                    throw new Exception(Lang.Text("Update.Error.Sha256Mismatch", sha256, curHash));
            })
        };
    }

    private JsonObject GetRelease(UpdateChannel channel)
    {
        var releases = GetReleases();
        var wantBeta = channel != UpdateChannel.stable;
        JsonObject? fallback = null;

        foreach (var node in releases)
        {
            if (node is not JsonObject release) continue;
            if (release["draft"]?.GetValue<bool>() == true) continue;
            if (string.IsNullOrWhiteSpace(release["tag_name"]?.ToString())) continue;

            fallback ??= release;
            var isPrerelease = release["prerelease"]?.GetValue<bool>() == true;
            if (wantBeta == isPrerelease)
                return release;
        }

        if (fallback is not null)
            return fallback;

        throw new Exception("GitHub Releases 中没有可用版本");
    }

    private JsonArray GetReleases()
    {
        if (_releases is not null)
            return _releases;

        Exception? lastError = null;
        foreach (var url in GetApiUrls())
        {
            try
            {
                var json = Requester.FetchJson(url, new RequestParam
                {
                    Retries = 3,
                    UseBrowserUserAgent = true
                });
                if (json is JsonArray array)
                {
                    _releases = array;
                    return array;
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
                ModBase.Log(ex, $"[Update] GitHub Releases API 不可用：{url}");
            }
        }

        throw new Exception("无法连接 GitHub Releases API", lastError);
    }

    private static IEnumerable<string> GetApiUrls()
    {
        yield return ReleasesApi;
        foreach (var prefix in ApiProxyPrefixes)
            yield return prefix + ReleasesApi;
    }

    private static JsonObject? GetAsset(JsonObject release, UpdateArch arch)
    {
        var assets = release["assets"] as JsonArray;
        if (assets is null)
            return null;

        var archName = arch == UpdateArch.arm64 ? "ARM64" : "x64";
        var selfContained = Path.GetFileName(Basics.ExecutablePath)
            .Contains("With.NET", StringComparison.OrdinalIgnoreCase);
        var expected = $"PCL2-UL-Release-{archName}{(selfContained ? "-With.NET" : "")}.exe";

        var exact = assets.FirstOrDefault(node =>
            node is JsonObject asset &&
            string.Equals(asset["name"]?.ToString(), expected, StringComparison.OrdinalIgnoreCase));
        if (exact is JsonObject exactAsset)
            return exactAsset;

        var sameBuild = assets.FirstOrDefault(node =>
            node is JsonObject asset &&
            asset["name"]?.ToString()?.Contains(archName, StringComparison.OrdinalIgnoreCase) == true &&
            asset["name"]?.ToString()?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true &&
            asset["name"]?.ToString()?.Contains("With.NET", StringComparison.OrdinalIgnoreCase) == selfContained);
        if (sameBuild is JsonObject sameBuildAsset)
            return sameBuildAsset;

        var anyExe = assets.FirstOrDefault(node =>
            node is JsonObject asset &&
            asset["name"]?.ToString()?.Contains(archName, StringComparison.OrdinalIgnoreCase) == true &&
            asset["name"]?.ToString()?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true);
        return anyExe as JsonObject;
    }

    private static string GetVersionName(JsonObject release)
    {
        var tag = release["tag_name"]?.ToString()?.Trim() ?? "";
        if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            tag = tag[1..];
        if (string.IsNullOrWhiteSpace(tag))
            throw new Exception("GitHub Release 缺少版本号");
        return tag;
    }

    private static string? GetSha256(JsonObject asset, JsonObject release, string assetName)
    {
        var digest = asset["digest"]?.ToString();
        if (!string.IsNullOrWhiteSpace(digest))
        {
            var colon = digest.IndexOf(':');
            if (colon >= 0 && colon + 1 < digest.Length)
                return digest[(colon + 1)..];
        }

        var body = release["body"]?.ToString() ?? "";
        var match = Regex.Match(body,
            $@"`{Regex.Escape(assetName)}`[^\r\n]*?`([0-9a-fA-F]{{64}})`");
        return match.Success ? match.Groups[1].Value : null;
    }
}
