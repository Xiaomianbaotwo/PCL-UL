using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace PCL.Core.App.Essentials;

public static class UpdateHelper
{
    /// <summary>
    /// 更新启动器（替换文件）
    /// </summary>
    /// <param name="source">用于替换的来源文件路径</param>
    /// <param name="target">目标文件路径</param>
    public static Exception? Replace(string source, string target)
    {
        var backup = $"{target}.bak.{DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}";
        Exception? lastEx = null;
        try
        {
            source = Path.GetFullPath(source);
            target = Path.GetFullPath(target);
            // 备份目标文件
            File.Copy(target, backup);
            if (!File.Exists(backup)) throw new FileNotFoundException("备份目标文件失败", backup);
            // 删除原文件并等待文件删除事件
            var watcher = new FileSystemWatcher(Basics.GetParentPathOrEmpty(target), Path.GetFileName(target));
            var deletedEvent = new ManualResetEventSlim(false);
            watcher.Deleted += (_, _) => deletedEvent.Set();
            watcher.EnableRaisingEvents = true;
            File.Delete(target);
            if (!deletedEvent.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("删除目标文件失败");
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
            // 复制到目标文件
            File.Copy(source, target);
            if (!File.Exists(target)) throw new FileNotFoundException("复制到目标文件失败", target);
        }
        catch (Exception ex)
        {
            // 【修复】替换失败时必须用备份把目标文件恢复原样。
            // 原先只有“目标文件不存在”才恢复，而复制中途失败会留下半截文件，
            // 此时会跳过恢复，并在末尾把唯一的备份删掉，导致启动器原 exe 永久丢失。
            if (File.Exists(backup))
            {
                try
                {
                    File.Copy(backup, target, true);
                }
                catch (Exception restoreEx)
                {
                    // 恢复也失败：保留备份文件，交给上层提示用户手动恢复
                    return new IOException($"替换启动器失败，且自动恢复失败；原文件备份保留在 {backup}",
                        new AggregateException(ex, restoreEx));
                }
            }

            lastEx = ex;
        }

        // 【修复】只有替换成功才删除备份；失败时保留，避免原文件无从恢复。
        if (lastEx is null && File.Exists(backup)) File.Delete(backup);
        return lastEx;
    }
}
