using System;
using System.Collections.Generic;
using PCL.Core.App;
using PCL.Core.App.Configuration;
using PCL.Core.App.IoC;

namespace PCL.Core.UI.Theme;

/// <summary>
/// 配色模式更改事件。
/// </summary>
/// <param name="isDarkMode">当前是否为深色模式</param>
/// <param name="theme">当前配色主题</param>
public delegate void ColorModeChangedEvent(bool isDarkMode, ColorTheme theme);

/// <summary>
/// 配色主题更改事件。
/// </summary>
/// <param name="theme">当前配色主题</param>
public delegate void ColorThemeChangedEvent(ColorTheme theme);

[LifecycleScope("theme", "主题", false)]
[LifecycleService(LifecycleState.WindowCreating)]
public sealed partial class ThemeService
{
    [AnyConfigItem<ToneProfileConfig>("UiToneProfiles", ConfigSource.Local)]
    public static partial ToneProfileConfig ToneProfiles { get; set; }

    [RegisterConfigEvent]
    public static ConfigEventRegistry OnColorModeConfigChanged => new(
        scope: Config.Preference.Theme.ColorModeConfig,
        trigger: ConfigEvent.Update,
        handler: _ => RefreshColorMode()
    );

    [RegisterConfigEvent]
    public static ConfigEventRegistry OnColorThemeConfigChanged => new(
        scope: [Config.Preference.Theme.DarkColorConfig, Config.Preference.Theme.LightColorConfig],
        trigger: ConfigEvent.Update,
        handler: e =>
        {
            // ignore no change or non-current color theme change
            if (e.OldValue == e.Value) return;
            if (IsDarkMode) { if (e.Item == Config.Preference.Theme.LightColorConfig) return; }
            else { if (e.Item == Config.Preference.Theme.DarkColorConfig) return; }
            // trigger color refresh
            if (Lifecycle.CurrentState > LifecycleState.Loading)
            {
                Lifecycle.CurrentApplication.Dispatcher.BeginInvoke(() =>
                {
                    ApplyColorResources();
                    ColorThemeChanged?.Invoke(CurrentTheme);
                    _UpdateDynamicTimer(); // PCL UL：切换主题时同步启停变色动画
                    _AprilFoolLogic();
                });
            }
        }
    );

    [LifecycleStart]
    private static void _Start()
    {
        IsDarkMode = _IsDarkMode();
        _LogStatus();
        _RefreshAll();
        _UpdateDynamicTimer(); // PCL UL：若当前是动态主题则启动变色动画
    }

    private static void _LogStatus()
    {
        Context.Debug($"当前状态: {(IsDarkMode ? "Dark" : "Light")}, {CurrentTheme}");
    }

    private static bool _IsDarkMode() => Config.Preference.Theme.ColorMode switch
    {
        ColorMode.Light => false,
        ColorMode.Dark => true,
        ColorMode.System => SystemThemeHelper.IsSystemInDarkMode(),
        _ => false
    };

    /// <summary>
    /// 当前是否为深色主题。
    /// </summary>
    public static bool IsDarkMode { get; private set; }

    /// <summary>
    /// 配色模式更改事件。
    /// </summary>
    public static event ColorModeChangedEvent? ColorModeChanged;

    /// <summary>
    /// 配色主题更改事件。
    /// </summary>
    public static event ColorThemeChangedEvent? ColorThemeChanged;

    private static void _RefreshAll()
    {
        ApplyGrayResources();
        ApplyColorResources();
        ColorModeChanged?.Invoke(IsDarkMode, CurrentTheme);
        _UpdateDynamicTimer(); // PCL UL：明暗模式或主题变化后重新校准动态配色
        _AprilFoolLogic();
    }

    private static void _AprilFoolLogic()
    {
        // for HMCL theme on April Fools' Day
        if (Basics.IsAprilFool) Config.Preference.WindowTitleTypeConfig.TriggerEvent(ConfigEvent.Changed, null);
        // PCL.FLT：不再强制把 HMCL 主题重置为猫蓝，所有主题均可长期使用
    }

    /// <summary>
    /// 刷新配色模式，若检测到当前配色模式有实际更改，则会触发主题刷新。
    /// </summary>
    public static void RefreshColorMode()
    {
        var isDarkMode = _IsDarkMode();
        if (IsDarkMode == isDarkMode) return;
        Context.Info("正在更改配色模式");
        IsDarkMode = isDarkMode;
        _LogStatus();
        if (Lifecycle.CurrentState > LifecycleState.Loading)
        {
            Lifecycle.CurrentApplication.Dispatcher.BeginInvoke(_RefreshAll);
        }
    }

    /// <summary>
    /// 当前使用的色彩属性。
    /// </summary>
    public static ToneProfile CurrentTone => IsDarkMode ? ToneProfiles.Dark : ToneProfiles.Light;

    /// <summary>
    /// 当前使用的主题色。
    /// </summary>
    public static ColorTheme CurrentTheme
    {
        get
        {
            var theme = Config.Preference.Theme;
            return IsDarkMode ? theme.DarkColor : theme.LightColor;
        }
        set
        {
            var theme = Config.Preference.Theme;
            var config = IsDarkMode ? theme.DarkColorConfig : theme.LightColorConfig;
            config.SetValue(value);
        }
    }

    /// <summary>
    /// PCL.FLT：各预设主题的代表色（对应主题第 3 级强调色），用于从 PCL 2.14 移植主题与新增主题。
    /// </summary>
    private static readonly Dictionary<ColorTheme, string> _ThemeSeedColors = new()
    {
        [ColorTheme.PineappleYellow] = "#FFC93C", // 菠萝黄
        [ColorTheme.SweetLimeCyan] = "#2ED6C4",   // 甜柠青
        [ColorTheme.GrassGreen] = "#43B581",      // 小草绿
        [ColorTheme.OakBrown] = "#A0663B",        // 橡木棕
        [ColorTheme.XuanSuBlack] = "#2B2D31",     // 玄素黑
        [ColorTheme.IronPink] = "#FF7FA8",        // 铁杆粉
        [ColorTheme.MysticPurple] = "#9B59D0",    // 神秘紫
        [ColorTheme.AutumnGold] = "#D4A72C",      // 秋仪金
        [ColorTheme.ActiveOrange] = "#FF8A3D",    // 活跃橙
        [ColorTheme.DelayRed] = "#E5484D",        // 跳票红
        [ColorTheme.GeekBlue] = "#1E6BE6",        // 极客蓝
        [ColorTheme.FunnyRainbow] = "#F5D90A",    // 滑稽彩
        [ColorTheme.LuckyRainbow] = "#FFD700",    // 欧皇彩
        [ColorTheme.FltBlue] = "#0094FF",         // FLT 标志色
        [ColorTheme.CloudWhite] = "#A9C9FF",      // 云海白
        [ColorTheme.SakuraPink] = "#FFAFC5",      // 樱花粉
        [ColorTheme.MintGreen] = "#3EB489",       // 薄荷绿
        [ColorTheme.NeonPurple] = "#B366FF",      // 霓虹紫
        [ColorTheme.ObsidianBlack] = "#23252B",   // 曜石黑
        // PCL UL 新增：动态主题的静态回退色（未启动动画或动画未开始时使用）
        [ColorTheme.RainbowFlow] = "#FF3B30",     // 流转彩虹
        [ColorTheme.SpectrumFlow] = "#0094FF"     // 光谱渐变
    };

    /// <summary>
    /// 获取当前色彩主题对应的各种参数。
    /// </summary>
    public static (int Hue, double LightAdjust, double ChromaAdjust) GetCurrentThemeArgs()
    {
        var theme = CurrentTheme;
        // PCL UL：动态主题优先使用动画当前色相
        if (IsDynamicTheme(theme) && _DynamicHue is { } animatedHue) return (animatedHue, 0, 0);
        switch (theme)
        {
            // ---- PCL-CE 原有主题，保持原有参数 ----
            case ColorTheme.SkyBlue: return (235, 0.36, 0.2);
            case ColorTheme.CatBlue: return (255, 0, -0.2);
            case ColorTheme.DeathBlue: return (268, -0.05, -0.1);
            case ColorTheme.HmclBlue: return (275, -0.03, -0.35);
        }

        // ---- PCL.FLT：移植 / 新增 / 自定义主题，按代表色反推 OKLCH 参数 ----
        if (_ThemeSeedColors.TryGetValue(theme, out var seed))
            return _GetThemeArgsFromSeed(seed);
        if (theme == ColorTheme.Custom)
            return _GetThemeArgsFromSeed(Config.Preference.Theme.ThemeCustomColor);
#if DEBUG
        return ((int)theme, 0, 0);
#else
        throw new IndexOutOfRangeException($"Invalid theme index: {(int)theme}");
#endif
    }

    /// <summary>
    /// 将十六进制代表色换算为当前亮/暗色调下的 (色相, 明度偏移, 彩度偏移)。
    /// </summary>
    private static (int Hue, double LightAdjust, double ChromaAdjust) _GetThemeArgsFromSeed(string hex)
    {
        var color = _ParseHexColor(hex);
        var lab = LabColor.FromWpfColor(color);
        var tone = CurrentTone;
        var chroma = Math.Sqrt(lab.A * lab.A + lab.B * lab.B);
        var hue = Math.Atan2(lab.B, lab.A) * 180d / Math.PI;
        if (hue < 0) hue += 360d;
        var hueInt = ((int)Math.Round(hue) % 360 + 360) % 360;
        return (hueInt, _SolveLinearAdjust(lab.L, tone.L3), _SolveLinearAdjust(chroma, tone.C3));
    }

    /// <summary>
    /// 反推 <see cref="_AdjustLinear"/> 的自变量，使基准值经过调整后尽量接近目标值。
    /// </summary>
    private static double _SolveLinearAdjust(double target, double baseValue)
    {
        double adjust;
        if (target >= baseValue)
            adjust = 1d - baseValue < 1e-6 ? 0d : (target - baseValue) / (1d - baseValue);
        else
            adjust = baseValue < 1e-6 ? 0d : (target - baseValue) / baseValue;
        return Math.Clamp(adjust, -1d, 1d);
    }

    /// <summary>
    /// 解析 #RRGGBB / RRGGBB 颜色，失败时回退到 FLT 蓝 #0094FF。
    /// </summary>
    private static System.Windows.Media.Color _ParseHexColor(string? hex)
    {
        var fallback = System.Windows.Media.Color.FromRgb(0x00, 0x94, 0xFF);
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var value = hex.Trim().TrimStart('#');
        if (value.Length != 6) return fallback;
        try
        {
            return System.Windows.Media.Color.FromRgb(
                Convert.ToByte(value.Substring(0, 2), 16),
                Convert.ToByte(value.Substring(2, 2), 16),
                Convert.ToByte(value.Substring(4, 2), 16));
        }
        catch
        {
            return fallback;
        }
    }

    private static double _AdjustLinear(double value, double adjustment)
    {
        if (adjustment == 0) return value;
        // 确保输入在合理范围内
        value = Math.Clamp(value, 0.0, 1.0);
        adjustment = Math.Clamp(adjustment, -1.0, 1.0);
        // 非对称线性插值
        return adjustment switch
        {
            > 0 => value + (1.0 - value) * adjustment,
            _ => value + value * adjustment
        };
    }

    #region PCL UL 动态主题（颜色随时间变化）

    /// <summary>
    /// 动画当前覆盖的色相（0-359）；为 null 表示未启用动画，使用主题的静态代表色。
    /// </summary>
    private static int? _DynamicHue;

    /// <summary>
    /// 驱动动态主题的定时器。
    /// </summary>
    private static System.Windows.Threading.DispatcherTimer? _DynamicTimer;

    /// <summary>
    /// 动画计时起点。
    /// </summary>
    private static DateTime _DynamicStart = DateTime.Now;

    /// <summary>
    /// 流转彩虹的色相序列：红、橙、黄、绿、青、蓝、紫，之后接粉、棕等其余颜色。
    /// </summary>
    private static readonly int[] _RainbowHueStops = [0, 30, 55, 120, 180, 240, 285, 330, 20];

    /// <summary>
    /// 流转彩虹走完一整圈所需秒数。
    /// </summary>
    private const double RainbowCycleSeconds = 30d;   // 【修改】原 90 秒偏慢，加快到 30 秒

    /// <summary>
    /// 光谱渐变走完 360 度色相所需秒数。
    /// </summary>
    private const double SpectrumCycleSeconds = 60d;  // 【修改】原 150 秒偏慢，加快到 60 秒

    /// <summary>
    /// 判断主题是否为随时间变色的动态主题。
    /// </summary>
    public static bool IsDynamicTheme(ColorTheme theme) =>
        theme is ColorTheme.RainbowFlow or ColorTheme.SpectrumFlow;

    /// <summary>
    /// 根据当前主题启停动态配色动画。
    /// </summary>
    private static void _UpdateDynamicTimer()
    {
        try
        {
            if (!IsDynamicTheme(CurrentTheme))
            {
                _DynamicTimer?.Stop();
                _DynamicHue = null;
                return;
            }

            _DynamicStart = DateTime.Now;
            _DynamicHue ??= 0;

            if (_DynamicTimer is null)
            {
                _DynamicTimer = new System.Windows.Threading.DispatcherTimer(
                    System.Windows.Threading.DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(120)  // 【修改】原 200ms 刷新太跳，改为 120ms 过渡更顺
                };
                _DynamicTimer.Tick += (_, _) => _TickDynamicTheme();
            }

            if (!_DynamicTimer.IsEnabled) _DynamicTimer.Start();
        }
        catch
        {
            // 动画异常不影响主题本身的显示
        }
    }

    /// <summary>
    /// 每帧推进一次动态主题的色相并刷新配色资源。
    /// </summary>
    private static void _TickDynamicTheme()
    {
        var theme = CurrentTheme;
        if (!IsDynamicTheme(theme))
        {
            _DynamicTimer?.Stop();
            return;
        }

        var elapsed = (DateTime.Now - _DynamicStart).TotalSeconds;
        int hue;
        if (theme == ColorTheme.RainbowFlow)
        {
            var progress = elapsed % RainbowCycleSeconds / RainbowCycleSeconds * _RainbowHueStops.Length;
            var index = (int)Math.Floor(progress);
            var frac = progress - index;
            var from = _RainbowHueStops[index % _RainbowHueStops.Length];
            var to = _RainbowHueStops[(index + 1) % _RainbowHueStops.Length];
            var eased = frac * frac * (3d - 2d * frac);
            var delta = to - from;
            // 环形插值：走最短方向，避免从紫跳到红时出现回扫
            if (delta < -180) delta += 360;
            else if (delta > 180) delta -= 360;
            hue = (int)Math.Round(from + delta * eased);
        }
        else
        {
            hue = (int)Math.Round(elapsed % SpectrumCycleSeconds / SpectrumCycleSeconds * 360d);
        }

        hue = (hue % 360 + 360) % 360;
        if (_DynamicHue == hue) return;
        _DynamicHue = hue;
        ApplyColorResources();
    }

    #endregion

    private static CatColorResource[] _CalculateGrays(ToneProfile tone) => [
        LabColor.FromLch(tone.L1).ToCatColor("Gray1"),
        LabColor.FromLch(tone.L2).ToCatColor("Gray2"),
        LabColor.FromLch(tone.L3).ToCatColor("Gray3"),
        LabColor.FromLch(tone.L4).ToCatColor("Gray4"),
        LabColor.FromLch(tone.L5).ToCatColor("Gray5"),
        LabColor.FromLch(tone.L6).ToCatColor("Gray6"),
        LabColor.FromLch(tone.L7).ToCatColor("Gray7"),
        LabColor.FromLch(tone.L8).ToCatColor("Gray8"),
        LabColor.FromLch(tone.LWhite, alpha:tone.AHalfWhite).ToCatColor("HalfWhite", false),
        LabColor.FromLch(tone.LWhite, alpha:tone.ASemiWhite).ToCatColor("SemiWhite", false),
        LabColor.FromLch(tone.LWhite).ToCatColor("White", false),
        LabColor.FromLch(tone.LWhite, alpha:tone.ATransparent).ToCatColor("Transparent", false),
        LabColor.FromLch(tone.LBackground, alpha:tone.ABackground).ToCatColor("TransparentBackground", false),
        LabColor.FromLch(tone.LBackground).ToCatColor("Background", false),
        LabColor.FromLch(tone.LBackground, alpha:tone.AToolTip).ToCatColor("ToolTip", false),
        LabColor.FromLch(tone.L7, 0.25, 30, tone.AHalfTransparent).ToCatColor("RedBack", false),
        LabColor.FromLch(tone.LForeground).ToCatColor("Memory", false),
    ];

    private static CatColorResource[] _CalculateColors(ToneProfile tone, (int hue, double lightAdj, double chromaAdj) args) => [
        LabColor.FromLch(_AdjustLinear(tone.L1, args.lightAdj * 0.1), _AdjustLinear(tone.C1, args.chromaAdj * 0.25), args.hue).ToCatColor("1"),
        LabColor.FromLch(_AdjustLinear(tone.L2, args.lightAdj), _AdjustLinear(tone.C2, args.chromaAdj), args.hue).ToCatColor("2"),
        LabColor.FromLch(_AdjustLinear(tone.L3, args.lightAdj), _AdjustLinear(tone.C3, args.chromaAdj), args.hue).ToCatColor("3"),
        LabColor.FromLch(_AdjustLinear(tone.L4, args.lightAdj), _AdjustLinear(tone.C4, args.chromaAdj), args.hue).ToCatColor("4"),
        LabColor.FromLch(_AdjustLinear(tone.L5, args.lightAdj), _AdjustLinear(tone.C5, args.chromaAdj), args.hue).ToCatColor("5"),
        LabColor.FromLch(_AdjustLinear(tone.L6, args.lightAdj), _AdjustLinear(tone.C6, args.chromaAdj), args.hue).ToCatColor("6"),
        LabColor.FromLch(_AdjustLinear(tone.L7, args.lightAdj), _AdjustLinear(tone.C7, args.chromaAdj), args.hue).ToCatColor("7"),
        LabColor.FromLch(_AdjustLinear(tone.L8, args.lightAdj), _AdjustLinear(tone.C8, args.chromaAdj), args.hue).ToCatColor("8"),
        LabColor.FromLch(_AdjustLinear(tone.L8, args.lightAdj), _AdjustLinear(tone.C8, args.chromaAdj), args.hue, tone.ASemiTransparent).ToCatColor("SemiTransparent", false),
        LabColor.FromLch(_AdjustLinear(tone.L5, args.lightAdj), _AdjustLinear(tone.C5, args.chromaAdj), args.hue).ToCatColor("Bg0"),
        LabColor.FromLch(_AdjustLinear(tone.L7, args.lightAdj), _AdjustLinear(tone.C7, args.chromaAdj), args.hue, tone.ASemiWhite).ToCatColor("Bg1"),
    ];

    private static CatColorResource[] LightGrayCache { get => field ??= _CalculateGrays(ToneProfiles.Light); set; } = null!;

    private static CatColorResource[] DarkGrayCache { get => field ??= _CalculateGrays(ToneProfiles.Dark); set; } = null!;

    /// <summary>
    /// 清除灰度配色的计算缓存。
    /// </summary>
    public static void InvalidateGrayCache()
    {
        LightGrayCache = null!;
        DarkGrayCache = null!;
    }

    /// <summary>
    /// 应用灰度配色到 WPF 资源字典。
    /// </summary>
    public static void ApplyGrayResources()
    {
        var cache = IsDarkMode ? DarkGrayCache : LightGrayCache;
        foreach (var c in cache) c.Apply();
    }

    /// <summary>
    /// 应用彩色配色到 WPF 资源字典。
    /// </summary>
    public static void ApplyColorResources()
    {
        var colors = _CalculateColors(CurrentTone, GetCurrentThemeArgs());
        foreach (var c in colors) c.Apply();
    }
}
