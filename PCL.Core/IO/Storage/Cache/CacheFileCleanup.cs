using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PCL.Core.IO.Storage.Cache;

internal static class CacheFileCleanup
{
    // 【修复】缓存文件按内容哈希共享，删除条目前需以数据库剩余引用为准，不能依赖仅存在内存中的引用计数
    public static async Task DeleteUnreferencedFilesAsync(
        SqliteCacheStorage db,
        FileCacheStorage files,
        IEnumerable<string?> fileHashes,
        CancellationToken ct = default)
    {
        foreach (var hash in fileHashes
                     .Where(static hash => !string.IsNullOrWhiteSpace(hash))
                     .Distinct(StringComparer.Ordinal))
        {
            if (!await db.IsFileHashReferencedAsync(hash!, ct).ConfigureAwait(false))
            {
                await files.ForceDeleteAsync(hash!).ConfigureAwait(false);
            }
        }
    }
}