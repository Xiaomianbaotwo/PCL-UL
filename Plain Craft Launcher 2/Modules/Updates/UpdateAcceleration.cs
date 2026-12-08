using PCL.Core.App;

namespace PCL;

/// <summary>
/// GitHub Release 下载加速预设。所有站点都只转发公开文件，不参与账号或凭据。
/// </summary>
public static class UpdateAcceleration
{
    public sealed record Preset(UpdateAccelerationPreset Id, string Prefix);

    /// <summary>
    /// 已验证可用的公共加速节点。下载时会按“当前选择 → 直连 → 其余预设”的顺序回退。
    /// </summary>
    public static readonly IReadOnlyList<Preset> Presets = new[]
    {
        new Preset(UpdateAccelerationPreset.Ghfast, "https://ghfast.top/"),
        new Preset(UpdateAccelerationPreset.GhProxyCom, "https://gh-proxy.com/"),
        new Preset(UpdateAccelerationPreset.GhProxyNet, "https://ghproxy.net/"),
        new Preset(UpdateAccelerationPreset.GhProxyOrg, "https://gh-proxy.org/"),
        new Preset(UpdateAccelerationPreset.GhProxyImciel, "https://ghproxy.imciel.com/")
    };

    public static string GetPrefix(UpdateAccelerationPreset preset)
    {
        return Presets.FirstOrDefault(x => x.Id == preset)?.Prefix;
    }

    /// <summary>
    /// 生成按优先级排列的下载地址。排除空值并去重。
    /// </summary>
    public static IReadOnlyList<string> BuildUrls(string originalUrl)
    {
        var urls = new List<string>();
        var selected = Config.Update.AccelerationPreset;

        if (selected == UpdateAccelerationPreset.Custom)
        {
            var custom = Config.Update.AccelerationCustomUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(custom))
                Add(ApplyPrefix(custom, originalUrl));
        }
        else if (selected == UpdateAccelerationPreset.Direct)
        {
            Add(originalUrl);
        }
        else if (selected == UpdateAccelerationPreset.Auto)
        {
            foreach (var preset in Presets)
                Add(ApplyPrefix(preset.Prefix, originalUrl));
        }
        else
        {
            Add(ApplyPrefix(GetPrefix(selected), originalUrl));
        }

        // 无论选了什么，都保留直连与其余节点作为回退，避免单一公益节点挂掉后无法更新。
        Add(originalUrl);
        foreach (var preset in Presets)
            Add(ApplyPrefix(preset.Prefix, originalUrl));

        return urls;

        void Add(string url)
        {
            if (!string.IsNullOrWhiteSpace(url) && !urls.Contains(url, StringComparer.OrdinalIgnoreCase))
                urls.Add(url);
        }
    }

    private static string ApplyPrefix(string prefix, string originalUrl)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return originalUrl;

        prefix = prefix.Trim();
        if (prefix.Contains("{url}", StringComparison.OrdinalIgnoreCase))
            return prefix.Replace("{url}", originalUrl, StringComparison.OrdinalIgnoreCase);

        if (!prefix.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !prefix.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            prefix = "https://" + prefix;

        return prefix.TrimEnd('/') + "/" + originalUrl;
    }
}
