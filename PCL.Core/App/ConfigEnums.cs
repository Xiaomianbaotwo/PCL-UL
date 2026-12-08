namespace PCL.Core.App;

/// <summary>
/// 联机协议偏好
/// </summary>
public enum LinkProtocolPreference
{
    Tcp,
    Udp
}

/// <summary>
/// 文件下载使用的 HTTP 协议模式。
/// </summary>
public enum DownloadHttpMode
{
    Auto = 0,
    Http11 = 1,
    Http2 = 2
}

/// <summary>
/// 主题模式（亮/暗/系统）
/// </summary>
public enum ColorMode
{
    Light = 0,
    Dark = 1,
    System = 2
}

/// <summary>
/// 配色主题
/// </summary>
public enum ColorTheme
{
    // ---- 原有主题（保持数值不变，兼容旧配置）----
    SkyBlue = 0,
    CatBlue = 1,
    DeathBlue = 2,
    HmclBlue = 3,

    // ---- PCL 2.14 经典主题（完整移植）----
    PineappleYellow = 4,
    SweetLimeCyan = 5,
    GrassGreen = 6,
    OakBrown = 7,
    XuanSuBlack = 8,
    IronPink = 9,
    MysticPurple = 10,
    AutumnGold = 11,
    ActiveOrange = 12,
    DelayRed = 13,
    GeekBlue = 14,
    FunnyRainbow = 15,
    LuckyRainbow = 16,

    // ---- PCL.FLT 新增主题 ----
    FltBlue = 17,       // 主色 #0094FF，FLT 标志色
    CloudWhite = 18,
    SakuraPink = 19,
    MintGreen = 20,
    NeonPurple = 21,
    ObsidianBlack = 22,

    // ---- 自定义主题色 ----
    Custom = 23,

    // ---- PCL UL 新增：动态主题（颜色随时间变化）----
    RainbowFlow = 24,   // 流转彩虹：红橙黄绿青蓝紫，再接粉、棕等其余颜色，循环变化
    SpectrumFlow = 25   // 光谱渐变：任意颜色之间缓慢平滑过渡
}

/// <summary>
/// 更新通道
/// </summary>
public enum UpdateChannel
{
    Release = 0,
    Beta = 1,
    Dev = 2
}

/// <summary>
/// 更新下载加速预设。
/// </summary>
public enum UpdateAccelerationPreset
{
    Auto = 0,
    Ghfast = 1,
    GhProxyCom = 2,
    GhProxyNet = 3,
    GhProxyOrg = 4,
    GhProxyImciel = 5,
    Direct = 6,
    Custom = 7
}

/// <summary>
/// 游戏窗口大小模式
/// </summary>
public enum GameWindowSizeMode
{
    Fullscreen = 0,
    Default = 1,
    Launcher = 2,
    Custom = 3,
    Maximized = 4
}

/// <summary>
/// 游戏进程优先级
/// </summary>
public enum GameProcessPriority
{
    AboveNormal = 0,
    Normal = 1,
    BelowNormal = 2,
    High = 3,
    RealTime = 4
}

/// <summary>
/// 游戏启动后启动器可见性
/// </summary>
public enum LauncherVisibility
{
    ExitImmediately = 0,
    ObsoleteCaseDoNotUse = 1,
    HideAndExit = 2,
    HideAndReopen = 3,
    MinimizeAndReopen = 4,
    DoNothing = 5
}

/// <summary>
/// JVM 优先 IP 栈类型
/// </summary>
public enum JvmPreferredIpStack
{
    PreferV4 = 0,
    Default = 1,
    PreferV6 = 2
}

/// <summary>
/// 联机中继行为
/// </summary>
public enum LinkRelayBehavior
{
    Default = 0,
    ForceRelay = 1
}

/// <summary>
/// 启动器更新行为
/// </summary>
public enum LauncherAutoUpdateBehavior
{
    DownloadAndInstall = 0,
    DownloadAndAnnounce = 1,
    AnnounceOnly = 2,
    Disable = 3
}

public enum LauncherTitleType
{
    None = 0,
    Default = 1,
    Text = 2,
    Image = 3
}
