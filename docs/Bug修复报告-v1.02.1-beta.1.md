# PCL UL 1.02.1-beta.1 Bug 修复报告

生成时间：2026-12-09 01:36（Asia/Shanghai）

本轮在 Beta.1 收尾阶段做了代码检查与修复。以下问题均已落到源码，主项目 `dotnet build` 结果为 `Build succeeded`、`0 Errors`。

## 已修复

### 1. 反馈入口仍被旧拦截逻辑挡住

- 位置：`Plain Craft Launcher 2/Pages/PageSetup/PageSetupLeft.xaml.cs`
- 现象：点击设置左侧“反馈”不会进入页面，而是提示“此功能暂未开放”。
- 原因：`PanItem_PreviewMouseLeftButtonDown` 仍保留 `SetupFeedback` 拦截分支。
- 修复：删除事件订阅和整个拦截方法，反馈页恢复为正常页面切换。
- 验证：主项目编译通过；反馈页 XAML 与事件绑定可解析。
- 影响范围：设置 → 关于 → 反馈。

### 2. 断点续传下载器无法从更新源包装类中取到

- 位置：`Plain Craft Launcher 2/Modules/Updates/UpdateManager.cs`、`UpdatesWrapperModel.cs`
- 现象：`remoteServer` 实际是 `UpdatesWrapperModel`，直接做 `is UpdatesGitHubReleaseModel` 永远不成立，断点续传下载器不会被使用。
- 原因：缺少从包装类访问当前版本源的能力。
- 修复：`UpdatesWrapperModel` 增加 `VersionSource` 属性；`UpdateManager` 改为 `remoteServer.VersionSource is UpdatesGitHubReleaseModel`。
- 验证：编译通过；类型分支可静态确定。
- 影响范围：启动器更新下载。

### 3. 续传时未校验服务器返回的 Range 起点

- 位置：`Plain Craft Launcher 2/Modules/Updates/UpdateResumableDownload.cs`
- 现象：部分代理返回 206，但 `Content-Range` 起点不是本地 `.part` 长度，继续追加会把错误字节写进更新包。
- 原因：只判断了 206，没有校验 `ContentRange.From`。
- 修复：校验 `From == existingLength`；不一致时删除 `.part` 并抛出异常，由外层换源重新下载。
- 验证：编译通过；逻辑上不会再把错误分段拼进更新文件。
- 影响范围：所有走 `UpdateResumableDownload` 的更新下载。

### 4. 已存在的更新文件可能被误判为有效

- 位置：`Plain Craft Launcher 2/Modules/Updates/UpdateResumableDownload.cs`
- 现象：更新源没有提供 SHA256 时，任意已存在的输出文件都会被当成完整更新包。
- 原因：只检查哈希，未检查预期大小。
- 修复：同时检查 `sizeMatches` 和 `hashMatches`；大小不符则删除重下。
- 验证：编译通过；无 SHA256 时仍保留大小校验。
- 影响范围：无 SHA256 的更新源。

### 5. 引导器创建目录失败被静默忽略

- 位置：`Tools/Bootstrapper/bootstrap.c`
- 现象：`SHCreateDirectoryExW` 返回非 `ERROR_ALREADY_EXISTS` 的错误时，代码继续执行，后续解压才失败，错误信息不明确。
- 原因：原逻辑只写了注释，没有返回失败。
- 修复：直接检查 `SHCreateDirectoryExW` 返回值，非成功且非已存在时关闭文件句柄并返回 `FALSE`。
- 验证：x64 / ARM64 引导器均重新编译成功。
- 影响范围：首次解压内置启动器到 `%LOCALAPPDATA%`。

### 6. 引导器构建脚本使用相对路径会失败

- 位置：`Tools/Bootstrapper/build_bootstrapper.sh`
- 现象：在仓库根目录执行脚本时，脚本先 `cd` 到自身目录，传入的相对主程序路径变成无效路径。
- 原因：参数路径没有先转绝对路径。
- 修复：对 `APP`、`OUT` 使用 `realpath -m` 归一化为绝对路径。
- 验证：x64 与 ARM64 引导器均构建成功。
- 影响范围：本地和 CI 构建引导器。

### 7. 恢复联机后设置页可用项统计漏算

- 位置：`Plain Craft Launcher 2/Pages/PageSetup/PageSetupUI.xaml.cs`
- 现象：`setupCount` 没有统计 `SetupGameLink`，在只显示联机设置时可能把整个设置面板误判为可用项不足两个并隐藏。
- 原因：恢复联机入口时只恢复了可见性，没有同步统计。
- 修复：补上 `if (!conf.SetupGameLink) setupCount += 1;`。
- 验证：编译通过；可见性与统计逻辑一致。
- 影响范围：设置页左栏折叠判断。

### 8. 联机工具入口的隐藏开关仍被强制折叠

- 位置：`Plain Craft Launcher 2/Pages/PageSetup/PageSetupUI.xaml`
- 现象：`CheckHiddenToolsGameLink` 带 `Visibility="Collapsed"`，用户无法在“功能隐藏”里控制联机大厅。
- 原因：FLT 定制时期遗留的强制隐藏。
- 修复：移除 `Visibility="Collapsed"`，恢复为普通复选框。
- 验证：编译通过；`PageToolsLeft` 与 `PageSetupUI` 字段匹配。
- 影响范围：设置 → 界面 → 功能隐藏。

### 9. 主题预设网格列数不足

- 位置：`Plain Craft Launcher 2/Pages/PageSetup/PageSetupUI.xaml`
- 现象：新增第 5 套主题时放到不存在的第 7 列，XAML 会布局异常或主题不可见。
- 原因：网格只有 7 列（0-6）。
- 修复：新增第 5 行并调整主题项位置，标题 `Grid.RowSpan` 改为 5。
- 验证：编译通过；5 套主题均有独立单元格。
- 影响范围：设置 → 界面 → 主题配色。

## 未修复 / 待实机验证

1. WPF 界面未在 Windows 实机点按验证：云主机为 Linux，无法启动 WPF 窗口。
2. 联机大厅仍依赖 EasyTier/联机服务可用性，未做真实房间创建与加入测试。
3. 更新断点续传只做了编译和静态逻辑检查，未对真实 GitHub Release 大文件做中断恢复测试。
4. `.NET` 引导器已构建 x64/ARM64，但未在干净 Windows 环境验证“缺运行时 → 下载 → 安装 → 启动”全流程。
5. GitHub API 在部分网络下仍可能触发限流，反馈页列表可能显示空状态或加载失败。

## 构建验证

```text
dotnet build "Plain Craft Launcher 2/Plain Craft Launcher 2.csproj" -c Release -p:EnableWindowsTargeting=true
Build succeeded.
0 Error(s)
```

## 产物

- `out/publish-x64/PCLUL.exe`
- `out/publish-arm64/PCLUL.exe`
- `out/bootstrap/PCL2-UL-Release-x64.exe`（26,816,002 字节）
- `out/bootstrap/PCL2-UL-Release-ARM64.exe`（26,443,786 字节）
