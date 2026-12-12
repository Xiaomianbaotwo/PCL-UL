using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace PCL;

/// <summary>
/// 更新文件下载器：在多个 GitHub 加速地址之间回退，并保留 .part 文件实现断点续传。
/// </summary>
public static class UpdateResumableDownload
{
    private static readonly HttpClient Client = CreateClient();
    private const int MaxAttempts = 6;

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
    }

    /// <summary>
    /// 下载更新文件。失败时保留 output + ".part"，下一次调用会从断点继续。
    /// </summary>
    public static void Download(IReadOnlyList<string> urls, string output, long expectedSize, string? sha256,
        Action<long, long>? progress = null, CancellationToken cancellationToken = default)
    {
        if (urls.Count == 0)
            throw new ArgumentException("没有可用的更新下载地址", nameof(urls));

        var partPath = output + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(output) ?? throw new IOException("更新路径无效"));

        // 【修复】更新源没有提供 SHA256 时，无法确认遗留的 .part 属于当前版本：
        // 旧版本残包的前缀拼接新包尾部后，长度恰好等于预期大小，会被当成完整更新执行。
        // 无哈希时放弃断点续传，宁可重新下载也不产出无法校验的文件。
        if (string.IsNullOrWhiteSpace(sha256) && File.Exists(partPath))
        {
            ModBase.Log("[Update] 当前更新源没有 SHA256，丢弃无法校验的断点文件并重新下载", ModBase.LogLevel.Debug);
            TryDelete(partPath);
        }

        if (File.Exists(output))
        {
            var outputLength = new FileInfo(output).Length;
            var sizeMatches = expectedSize <= 0 || outputLength == expectedSize;
            var hashMatches = string.IsNullOrWhiteSpace(sha256) ||
                              string.Equals(ModBase.GetFileSHA256(output), sha256, StringComparison.OrdinalIgnoreCase);
            if (sizeMatches && hashMatches)
            {
                TryDelete(partPath);
                progress?.Invoke(outputLength, expectedSize > 0 ? expectedSize : outputLength);
                return;
            }

            TryDelete(output);
        }

        Exception? lastError = null;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            for (var index = 0; index < urls.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var url = urls[index];
                try
                {
                    DownloadFromUrl(url, partPath, expectedSize, progress, cancellationToken);
                    VerifyAndPromote(partPath, output, expectedSize, sha256);
                    progress?.Invoke(expectedSize > 0 ? expectedSize : new FileInfo(output).Length,
                        expectedSize > 0 ? expectedSize : new FileInfo(output).Length);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    ModBase.Log(ex, $"[Update] 更新文件下载失败（第 {attempt + 1} 轮，{url}）", ModBase.LogLevel.Debug);
                }
            }

            if (attempt < MaxAttempts - 1)
                Thread.Sleep(500 + attempt * 400);
        }

        throw new IOException("更新文件下载失败，已保留断点文件", lastError);
    }

    private static void DownloadFromUrl(string url, string partPath, long expectedSize,
        Action<long, long>? progress, CancellationToken cancellationToken)
    {
        var existingLength = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (expectedSize > 0 && existingLength > expectedSize)
        {
            TryDelete(partPath);
            existingLength = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("PCLUL-Update/1.0");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
        if (existingLength > 0)
            request.Headers.Range = new RangeHeaderValue(existingLength, null);

        using var response = Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .GetAwaiter().GetResult();

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && expectedSize > 0 &&
            existingLength == expectedSize)
            return;

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"更新下载请求失败：{(int)response.StatusCode} {response.ReasonPhrase}");

        var isPartial = response.StatusCode == HttpStatusCode.PartialContent;
        if (isPartial && existingLength > 0)
        {
            var contentRange = response.Content.Headers.ContentRange;
            if (contentRange?.From != existingLength)
            {
                ModBase.Log($"[Update] 下载源返回了错误的 Range 起点（{contentRange?.From}，应为 {existingLength}），重新下载",
                    ModBase.LogLevel.Debug);
                TryDelete(partPath);
                throw new IOException("下载源返回了错误的 Range 起点");
            }
        }

        var append = isPartial && existingLength > 0;
        if (!isPartial && existingLength > 0)
        {
            ModBase.Log("[Update] 下载源不支持 Range，重新从 0 下载", ModBase.LogLevel.Debug);
            existingLength = 0;
        }

        var total = expectedSize;
        if (total <= 0)
        {
            if (isPartial)
            {
                var range = response.Content.Headers.ContentRange;
                if (range?.Length is > 0)
                    total = range.Length.Value;
            }
            else
            {
                total = response.Content.Headers.ContentLength ?? -1;
            }
        }

        using var input = response.Content.ReadAsStreamAsync(cancellationToken).GetAwaiter().GetResult();
        using var output = new FileStream(partPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write,
            FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        if (!append && total > 0)
            output.SetLength(0);

        var buffer = new byte[64 * 1024];
        long downloaded = existingLength;
        progress?.Invoke(downloaded, total);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read <= 0)
                break;
            output.Write(buffer, 0, read);
            downloaded += read;
            progress?.Invoke(downloaded, total);
        }

        output.Flush(true);
        if (expectedSize > 0 && downloaded < expectedSize)
            throw new IOException($"更新文件未下载完整：{downloaded}/{expectedSize}");
        if (expectedSize > 0 && downloaded > expectedSize)
            throw new IOException($"更新文件超过预期大小：{downloaded}/{expectedSize}");
    }

    private static void VerifyAndPromote(string partPath, string output, long expectedSize, string? sha256)
    {
        if (!File.Exists(partPath))
            throw new IOException("更新下载未产生临时文件");

        var length = new FileInfo(partPath).Length;
        if (expectedSize > 0 && length != expectedSize)
            throw new IOException($"更新文件大小不正确：{length}/{expectedSize}");

        if (!string.IsNullOrWhiteSpace(sha256))
        {
            var actual = ModBase.GetFileSHA256(partPath);
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partPath);
                throw new IOException($"更新文件 SHA256 校验失败：{actual}");
            }
        }

        if (File.Exists(output))
            File.Delete(output);
        File.Move(partPath, output);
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
    }
}
