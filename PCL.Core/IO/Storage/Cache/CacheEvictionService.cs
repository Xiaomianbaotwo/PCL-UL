using PCL.Core.IO.Storage.Cache.Model;
using PCL.Core.Logging;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace PCL.Core.IO.Storage.Cache;

internal class CacheEvictionService(SqliteCacheStorage db, FileCacheStorage files, CacheOptions options)
{
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly object _startLock = new();

    public void Start()
    {
        lock (_startLock)
        {
            if (_loop is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _loop = Task.Run(() => _EvictionLoopAsync(_cts.Token));
        }
    }

    public void Stop()
    {
        lock (_startLock)
        {
            if (_cts is not null)
            {
                _cts.Cancel();
                _cts.Dispose();
                _cts = null;
            }

            _loop = null;
        }
    }

    public void CheckThreshold()
    {
        // NOTE: this method will not be implemented
        // because current eviction strategy is enough to keep the cache size under control without checking threshold after each write operation.
    }

    private async Task _EvictionLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.EvictionInterval, ct).ConfigureAwait(false);
                var now = DateTime.UtcNow;
                var expiredFileHashes = await db.GetExpiredFileHashesAsync(now, ct).ConfigureAwait(false);
                await db.DeleteExpiredAsync(now, ct).ConfigureAwait(false);
                await CacheFileCleanup.DeleteUnreferencedFilesAsync(db, files, expiredFileHashes, ct).ConfigureAwait(false);

                var stats = await db.GetStatsAsync(ct).ConfigureAwait(false);
                var excess = stats.TotalSizeBytes - (options.MaxCacheSize - options.ReserveBytes);
                if (excess > 0)
                {
                    await _EvictAsync(excess, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                LogWrapper.Warn(ex, "CacheEviction", $"An error occurred while evicting cache entries:");
            }
        }
    }

    private async Task _EvictAsync(long targetBytes, CancellationToken ct)
    {
        var freed = 0L;
        const int batchSize = 50;

        while (freed < targetBytes && !ct.IsCancellationRequested)
        {
            var candidates = await db.GetEvictionCandidatesAsync(batchSize, ct).ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                return;
            }

            foreach (var can in candidates)
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                await db.DeleteAsync(can.CacheKey!, ct).ConfigureAwait(false);

                if (can.EntryType is EntryType.FileRef && can.FileHash is not null)
                {
                    // 【修复】同一内容可能被多个缓存键共享文件，淘汰前需确认数据库已无其他条目引用
                    await CacheFileCleanup.DeleteUnreferencedFilesAsync(db, files, [can.FileHash], ct).ConfigureAwait(false);
                }

                freed += can.DataSize;
                // 【修复】达到需要释放的容量后立即停止，避免把同一批次中多余的缓存条目一并淘汰
                if (freed >= targetBytes) break;
            }
        }
    }
}

public record CacheEntryEvictedEventArgs(string Key, long DataSize, int Priority, long HitCount);