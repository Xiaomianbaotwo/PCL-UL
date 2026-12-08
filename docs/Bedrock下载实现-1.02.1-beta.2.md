# PCL UL 基岩版下载实现（1.02.1-beta.2）

## 1. 目标与范围

本次在下载页面新增“基岩版”入口，提供 Mojang 官方的 **Bedrock Dedicated Server（BDS）** 下载、校验、安装与启动流程。

- 服务端：Windows 正式版、Windows 预览版、Linux 正式版、Linux 预览版。
- 客户端：Windows 基岩版客户端由 Microsoft Store 分发，PCL UL 只做已安装版本检测、启动和打开商店入口，不提供绕过商店的客户端安装包。
- 不接入第三方下载站，不把外部网页当成“下载完成”。

## 2. 官方数据源

- 版本索引：`https://net-secondary.web.minecraft-services.net/api/v1.0/download/links`
- 官方页面：`https://www.minecraft.net/en-us/download/server/bedrock`
- 索引字段：
  - `serverBedrockWindows`
  - `serverBedrockLinux`
  - `serverBedrockPreviewWindows`
  - `serverBedrockPreviewLinux`
- 只接受 `https://www.minecraft.net` 或 `https://minecraft.net` 的下载地址；文件名必须匹配 `bedrock-server-<版本>.zip`。
- 官方索引只返回当前最新正式版和预览版，因此页面按“平台 + 渠道”选择，不做伪造的历史版本列表。
- 获取成功后会写入 `Cache/Bedrock/links.json`；官方索引临时不可用时使用最近一次缓存，并在页面显示缓存提示。

## 3. 下载流程

1. 页面加载或刷新时请求官方索引，得到四个平台/渠道组合。
2. 选择平台与渠道后，对目标 URL 发 `HEAD`，读取：
   - `Content-Length`
   - `Content-MD5`
   - `Last-Modified`
   - `Accept-Ranges`
3. `HEAD` 不可用时改用 `Range: bytes=0-0` 探测。
4. 下载到 `Cache/Bedrock/<platform>-<channel>/<官方文件名>`：
   - 使用 `.part` 临时文件。
   - 已存在 `.part` 时发送 `Range: bytes=<已有长度>-` 续传。
   - 服务端返回 `206` 时校验 `Content-Range.From` 是否等于已有长度。
   - 服务端不支持 Range、或返回错误起点时，删除临时文件并从 0 重新下载。
   - 最多 6 轮重试，轮间退避；失败保留 `.part`。
5. 下载完成后：
   - 校验文件大小。
   - 校验官方 `Content-MD5`（Base64 比较）。
   - 计算并保存 SHA256。
   - 打开 ZIP，检查条目数量、路径穿越、解压总大小、异常压缩比，并确认存在平台对应的主程序。
6. 校验通过后才把 `.part` 提升为正式缓存文件。

## 4. 安装流程

- 安装目录默认是当前 Minecraft 文件夹下的 `bedrock/<platform>-<channel>`，可以在页面中更改根目录。
- 安装前再次校验 ZIP，并重新核对调用方传入的 SHA256。
- 解压到临时目录，递归定位包含 `bedrock_server.exe` 或 `bedrock_server` 的根目录。
- 复制到目标目录时保留：
  - `server.properties`
  - `whitelist.json`
  - `allowlist.json`
  - `permissions.json`
  - `ops.json`
  - `worlds/`
  - `development_behavior_packs/`
  - `development_resource_packs/`
- 写入 `.pcl-bedrock.json` 安装清单，记录版本、平台、渠道、SHA256、Content-MD5、安装时间与文件数量。
- 更新前检测 `bedrock_server` 进程；检测到正在运行则拒绝覆盖。

## 5. 启动与客户端

- Windows 服务端：从安装目录启动 `bedrock_server.exe`，工作目录设为安装目录。
- Linux 服务端：页面提供 `LD_LIBRARY_PATH=. ./bedrock_server` 命令复制，不尝试在 Windows 上直接运行 Linux 二进制。
- Windows 客户端：
  - 通过 `Get-AppxPackage -Name Microsoft.MinecraftUWP` 检测已安装版本。
  - 已安装时用 `shell:AppsFolder\Microsoft.MinecraftUWP_8wekyb3d8bbwe!App` 启动。
  - 未安装时打开 `ms-windows-store://pdp/?productid=9NBLGGH2JHXJ`，失败再回退到微软商店网页。
  - 该入口只做官方商店跳转和已安装客户端启动，不下载客户端安装包。

## 6. 代码结构

- `Plain Craft Launcher 2/Modules/Minecraft/ModBedrock.cs`
  - `BedrockRelease`、`BedrockAssetMetadata`、`BedrockDownloadProgress`
  - `BedrockDownloadService`：官方索引、缓存、HEAD、断点下载、MD5/SHA256/ZIP 校验
  - `BedrockInstallService`：解压安装、清单、保留配置/世界、启动
  - `BedrockClientService`：Microsoft Store 客户端检测、启动、商店入口
- `Plain Craft Launcher 2/Pages/PageDownload/PageDownloadBedrock.xaml`
- `Plain Craft Launcher 2/Pages/PageDownload/PageDownloadBedrock.xaml.cs`
- `Plain Craft Launcher 2/Pages/PageDownload/PageDownloadLeft.xaml`：新增“基岩版”左栏入口
- `Plain Craft Launcher 2/Pages/PageDownload/PageDownloadLeft.xaml.cs`：路由与刷新
- `PCL.Core/App/Config.cs`：新增 `BedrockInstallFolder`
- `PCL.Core/App/Localization/Languages/{zh-CN,zh-TW,en-US,en-GB}.xaml`：四语言文案

## 7. 自检发现的 Bug 与修复

1. **安装按钮状态过期**：下载文件被删除后，`_verified` 仍非空，安装按钮仍可点。修复为同时检查 `File.Exists(_verified.Path)`。
2. **重试按钮动作错误**：下载失败或安装失败后，“重新获取”只会刷新版本列表，不会继续原操作。新增 `_retryAction`，按失败阶段重试下载或安装。
3. **安装完成进度显示错误**：安装完成时把“文件数量”当成字节数，页面显示“100% 100 B”。安装完成改为 `Completed + null total`，页面只显示“已完成”。
4. **安装前没有复核 SHA256**：此前只复核 ZIP 结构。安装前重新计算 SHA256 并与下载校验结果比较，防止缓存文件被替换。
5. **官方文件更新后仍使用旧元数据**：`HEAD` 的 `Content-Length`/MD5 过期时，重试一直使用旧值。首轮失败后重新探测元数据，并更新期望大小。
6. **缺少“正在校验”阶段**：下载完成后直接跳到“完成”，用户看不到校验过程。下载、已有缓存校验、`.part` 校验前都上报 `Verifying`。
7. **提示信息串台**：版本探测失败的提示会残留到下一个版本；缓存降级提示和元数据失败提示共用一个控件。拆成 `HintCache` 与 `HintSelection`，切换版本时清理。
8. **目录选择器初始目录不存在时抛异常**：`OpenFolderDialog.InitialDirectory` 指向不存在的目录会失败。选择前创建目录，失败回退到程序目录。
9. **嵌套 ZIP 只识别一层目录**：原实现只检查解压根目录的一级子目录。改为递归查找主程序所在目录，兼容带一层或多层包装目录的 ZIP。
10. **缓存版本字段未校验**：本地缓存可能被手工修改成任意版本号。加载缓存时校验 `bedrock-server-<version>.zip` 文件名、渠道、平台和下载类型必须一致。
11. **下载源大小变化未提前失败**：探测大小与实际响应头不一致时仍继续写入，最后才报错。现在在写文件前比较 `Content-Length`/`Content-Range.Length`，不一致立即失败并进入重试。
12. **缓存 DTO 可访问性风险**：`CacheModel`/`CacheRelease` 为私有嵌套类型，`System.Text.Json` 反序列化依赖反射可见性。改为 `internal`，确保缓存能稳定读取。
13. **HTTP 超时被当成用户取消**：`HttpClient` 超时抛出的 `TaskCanceledException` 也是 `OperationCanceledException`，原逻辑直接向上抛，导致官方索引超时不会回退缓存，下载超时不会重试。改为只在用户令牌真正取消时向上抛，其余按可重试错误处理。
14. **校验阶段取消会删断点**：`VerifyPartAsync` 的兜底 `catch` 把取消异常也捕获并删除 `.part`。用户取消 MD5/ZIP 校验后断点丢失。改为取消时保留 `.part`。
15. **Linux 启动命令缺少目录切换**：只复制 `LD_LIBRARY_PATH=. ./bedrock_server`，用户在新终端执行时不在安装目录。改为 `cd "<安装目录>" && chmod +x bedrock_server && LD_LIBRARY_PATH=. ./bedrock_server`。
16. **运行目录前缀误判**：`IsServerRunning` 用 `StartsWith(folder)` 比较路径，`bedrock\win` 会误匹配 `bedrock\windows`。改为在目录末尾补分隔符后再比较。
17. **客户端检测可能卡死**：PowerShell 只读 stdout、不读 stderr，错误输出填满缓冲区会死锁；且没有超时。改为同时读取 stdout/stderr，加 20 秒超时，超时后结束进程树并报错。
18. **版本缓存非原子写入**：直接覆盖 `links.json`，写入过程崩溃会留下半个 JSON，之后缓存也读不出来。改为写 `.tmp` 后原子替换。
19. **ZIP 路径校验遗漏 Windows 盘符/ADS**：原逻辑只查 `..` 和根路径，`C:/...`、`file.txt:stream` 可能绕过。增加 NUL、冒号和盘符段检查。
20. **探测结果为 null 时提示错误**：`ProbeSelectedAsync` 把 `HintSelection` 直接隐藏，用户不知道元数据获取失败。改为 null 时显示失败提示。
21. **清单存在但主程序丢失仍显示已安装**：只读 `.pcl-bedrock.json` 就判定安装成功。改为同时检查主程序；不存在时显示“安装文件不完整”。
22. **安装中断没有标记**：复制到一半失败会留下新旧混合目录，下次仍可能当成已安装。安装开始写 `.pcl-bedrock.installing` 标记，成功后删除；页面检测到标记直接显示不完整。
23. **配置目录无效会打断 UI 刷新**：`Path.GetFullPath` 对非法配置抛异常，刷新按钮状态时未捕获。配置无效时记录日志并回退默认目录。
24. **服务端可重复启动**：`StartServer` 只检查文件存在，不检查进程。增加运行中检查，避免同一目录启动多个 `bedrock_server`。
25. **安装校验失败后重试仍用坏缓存**：SHA256/ZIP 校验失败后 `_verified` 仍指向旧文件，重试会反复失败。检测到 `InvalidDataException` 时清空 `_verified` 并删除缓存，强制重新下载。
26. **页面卸载时提前释放取消令牌**：`Unloaded` 里 `Dispose` 了 `_metadataCts`，后台探测可能仍在使用令牌。改为只 `Cancel`，由探测方法自己释放。
27. **平台按钮显示错位**：Windows 显示 Linux 复制命令按钮，Linux 显示启动服务端按钮。按当前平台切换两个按钮的可见性，并在没有版本时隐藏。

## 8. 验证结果

- `dotnet build "Plain Craft Launcher 2/Plain Craft Launcher 2.csproj" -c Release -p:EnableWindowsTargeting=true`：成功，0 个 Error。
- 官方索引实测返回 4 个 BDS 条目：
  - Windows 正式版：`1.26.70.3`
  - Windows 预览版：`1.27.0.20`
  - Linux 正式版：`1.26.70.3`
  - Linux 预览版：`1.27.0.20`
- Windows 正式版实测：
  - 下载大小：92,909,918 字节
  - `Content-MD5`：`KC2T3Vc+oxxHhi6USw5FPQ==`
  - 本地 MD5 与响应头一致
  - ZIP 条目 4,197 个
  - 解压总大小 313,705,186 字节（约 292 MiB）
  - 最大压缩比约 46.5，低于 2,000 的安全阈值
  - ZIP 根目录存在 `bedrock_server.exe`
- 断点续传实测：先取 10 MiB，再用 `Range` 续传，拼接后的 ZIP 与完整下载 MD5 一致。

## 9. 剩余风险

- 当前执行环境是 Linux，无法在 Windows 实机启动 WPF 页面做点按验证；界面编译通过，但按钮布局和动画仍需 Windows 实机复验。
- Microsoft Store 客户端检测依赖 `powershell.exe` 与 `Get-AppxPackage`；精简版 Windows 或策略受限环境可能检测失败，此时只显示失败提示，不假装已安装。
- Store URI 在部分系统上可能被策略拦截，已回退到微软商店网页。
- 官方索引只提供当前最新正式版/预览版，不提供历史版本列表；如果用户需要旧版 BDS，需要另行设计合法来源。
- 官方 CDN 可能按 UA/地区限流；当前使用浏览器兼容 UA，失败会重试并保留断点，但没有第三方镜像回退。
- 未对真实 Windows 服务端执行启动、端口监听、世界创建测试；启动入口只验证到进程创建。
- 安装目录权限不足、文件被杀毒软件锁定、服务端正在运行时，安装会失败并给出错误，不做强制覆盖。
