<div align="center">

<img src="Plain Craft Launcher 2/Images/icon.ico" alt="Logo" width="80" height="80">

# PCL Ultra

![GitHub Release](https://img.shields.io/github/v/release/Xiaomianbaotwo/PCL-UL?label=release&logo=github&style=for-the-badge)

[下载最新版本](https://github.com/Xiaomianbaotwo/PCL-UL/releases/latest) |
[上游存储库](https://github.com/PCL-Community/PCL-CE) |
[原始项目](https://github.com/Meloong-Git/PCL)

</div>

PCL UL（PCL Ultra）是第三方基于 **PCL CE 2.15.1** 源码修改的 Minecraft 启动器，界面标识为 **PCL UL**，不是 PCL 官方作品，与 PCL 官方及 PCL CE 开发团队均无从属或合作关系。

上游链路：PCL（Plain Craft Launcher 2，作者 龙腾猫跃）→ PCL CE（社区二次开发版）→ PCL UL（本项目）。

## ✨ 与上游的差异

- 保留原版 PCL 的主题系统，并新增「极光蓝」（`#0094FF`）
- 顶部新增独立「开发者」页面：微软登录 / 调试与诊断 / 运行环境，左栏每项带初始化或刷新按钮
  - 微软登录：客户端 ID 下拉（PCL / HMCL / PolyMC / 备用 / 自定义）
  - 调试与诊断：强制显示已隐藏项、配置与日志目录快捷入口、复制诊断信息、进程状态
  - 运行环境：启动器与 .NET 版本、电脑配置（系统 / 架构 / 处理器 / 内存 / 屏幕 / 缩放）
- 「软件更新」页换用 PCL UL 自己的图标，更新日志指向本项目仓库
- 「关于」页重排，保留原作者署名与赞助入口，并补充项目来源与许可说明
- 修复联网主页预设加载失败：外部主页中写死的旧程序集名会在加载时自动改写
- 屏蔽已失效的第三方主页预设入口，避免选中后只得到「下载主页失败」
- 关闭在线更新检查与公告加载，不会在右下角弹出更新提示

## 💻 支持平台

| 系统 | 架构 | 说明 |
| --- | --- | --- |
| Windows 10 1809 (17763) 或更高 | x64 | 下载 `PCL2-UL-Release-x64.exe` |
| Windows 10 on ARM | ARM64 | 下载 `PCL2-UL-Release-ARM64.exe`，ARM 设备原生运行，无需转译 |
| Windows 8 - Windows 10 1809 | x64 | 理论能跑，不保证功能完全可用 |
| Windows 7 或更低 | / | 不支持 |

运行前需安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10)。发布包为精简版单文件（framework-dependent），不打包 .NET 运行时。

## 🌐 翻译

PCL UL 的界面翻译通过 Hosted Weblate 管理：

https://hosted.weblate.org/projects/pcl-ul/

- 源语言：简体中文（`zh-CN`）
- 翻译文件：`PCL.Core/App/Localization/Languages/*.xaml`
- 欢迎在 Weblate 上参与翻译、校对或对单个词条提出建议；修改经维护者审核后合并。

## 🔧 编译

```
dotnet build "Plain Craft Launcher 2.slnx" -c Release -p:Platform=AnyCPU
```

产物：`Plain Craft Launcher 2/bin/Release/net10.0-windows/PCLUL.exe`

发布单文件（不打包运行时）：

```
dotnet publish "Plain Craft Launcher 2/Plain Craft Launcher 2.csproj" -c Release -r win-x64 --self-contained false -o dist/x64
dotnet publish "Plain Craft Launcher 2/Plain Craft Launcher 2.csproj" -c Release -r win-arm64 --self-contained false -o dist/arm64
```

运行时数据目录：`%LOCALAPPDATA%\PCLUL`

## 📁 目录

| 目录 | 说明 |
| --- | --- |
| `Plain Craft Launcher 2` | 主程序（WPF 界面、页面、启动逻辑） |
| `PCL.Core` | 核心库（配置、主题、本地化、下载、网络） |
| `PCL.Core.SourceGenerators` | 源码生成器 |
| `PCL.Core.Test` | 单元测试 |

## 🔒 许可证与署名

- `Plain Craft Launcher 2/`：沿用《PCL 分发有限许可》与《PCL 存储库合理使用指南》
- 其余目录（含本项目新增与修改的部分）：[Apache License 2.0](LICENSE)

上游作者为龙腾猫跃（成都瓜皮龙科技有限公司）。「关于」页保留了原作者署名与赞助入口，PCL UL 与 PCL 官方、PCL CE 开发团队均无从属关系。

本项目完整源代码已托管在本仓库，构建方式见上方「编译」一节。
