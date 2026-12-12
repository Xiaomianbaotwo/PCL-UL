using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PCL.Core.App.Localization;
using PCL.Core.Logging;
using PCL.Core.Utils.Exts;

namespace PCL;

/// <summary>
///     字体选择器的字形范围。
/// </summary>
public enum FontSelectorKind
{
    /// <summary>不筛选，列出全部字体。</summary>
    Any = 0,

    /// <summary>只列出包含汉字字形的字体。</summary>
    Chinese = 1,

    /// <summary>只列出不含汉字字形的字体，用于西文字体。</summary>
    Latin = 2
}

public partial class FontSelector
{
    public delegate void SelectionChangedEventHandler(object sender, SelectionChangedEventArgs e);

    /// <summary>
    ///     用于判定一个字体是否包含汉字字形的代表字符。
    /// </summary>
    private const char CjkProbeChar = '中';

    private static readonly object FontCacheLock = new();
    private static List<FontEntry> _fontCache;

    private bool _isFontListReady;
    private bool _isInitializing;
    private bool _isListeningLanguageChanged;
    private string _desiredTag = "";

    public FontSelector()
    {
        InitializeComponent();
        Loaded += FontSelector_Loaded;
        Unloaded += FontSelector_Unloaded;
        ComboFont.SelectionChanged += ComboFont_SelectionChanged;
    }

    public static readonly DependencyProperty TooltipProperty = DependencyProperty.Register(nameof(Tooltip),
        typeof(string), typeof(FontSelector), new PropertyMetadata(null, OnTooltipChanged));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind),
        typeof(FontSelectorKind), typeof(FontSelector),
        new PropertyMetadata(FontSelectorKind.Any, OnKindChanged));

    public string Tooltip
    {
        get => (string)GetValue(TooltipProperty);
        set => SetValue(TooltipProperty, value);
    }

    /// <summary>
    ///     字体列表的字形范围。
    /// </summary>
    public FontSelectorKind Kind
    {
        get => (FontSelectorKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public ObservableCollection<CustomFontProperties> CustomFontCollection { get; } = [];

    /// <summary>
    ///     当前选中字体的标识（字体族名）。空字符串表示「默认」。
    /// </summary>
    public string SelectedFontTag
    {
        get => ComboFont.SelectedItem is CustomFontProperties selected ? selected.Tag : "";
        set
        {
            // 无论字体列表是否就绪都先记录下来，列表就绪后必定会按这个值重新定位，
            // 避免在加载过程中设置的选中项被静默丢弃。
            _desiredTag = value ?? "";
            ApplyDesiredSelection();
        }
    }

    public int SelectedIndex
    {
        get => ComboFont.SelectedIndex;
        set => ComboFont.SelectedIndex = value;
    }

    public new bool IsEnabled
    {
        get => ComboFont.IsEnabled;
        set => ComboFont.IsEnabled = value;
    }

    public event SelectionChangedEventHandler? SelectionChanged;

    private static void OnTooltipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FontSelector control) control.ComboFont.ToolTip = e.NewValue;
    }

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FontSelector control || !control._isFontListReady) return;
        control.RebuildCollection();
        control.ApplyDesiredSelection();
    }

    private void FontSelector_Loaded(object sender, RoutedEventArgs e)
    {
        StartListeningLanguageChanged();

        if (_isFontListReady)
            RefreshDefaultFont();
        else
            LoadFonts();
    }

    private void FontSelector_Unloaded(object sender, RoutedEventArgs e)
    {
        StopListeningLanguageChanged();
    }

    private void StartListeningLanguageChanged()
    {
        if (_isListeningLanguageChanged) return;
        LocalizationService.LanguageChanged += LocalizationService_LanguageChanged;
        _isListeningLanguageChanged = true;
    }

    private void StopListeningLanguageChanged()
    {
        if (!_isListeningLanguageChanged) return;
        LocalizationService.LanguageChanged -= LocalizationService_LanguageChanged;
        _isListeningLanguageChanged = false;
    }

    private void LocalizationService_LanguageChanged()
    {
        RefreshDefaultFont();
    }

    private void RefreshDefaultFont()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(RefreshDefaultFont);
            return;
        }

        GetDefaultFont().Font = LocalizationFontService.BuildLaunchFontFamily();
    }

    /// <summary>
    ///     按当前 <see cref="Kind" /> 重建字体列表。
    /// </summary>
    private void RebuildCollection()
    {
        _isInitializing = true;
        CustomFontCollection.Clear();
        CustomFontCollection.Add(new CustomFontProperties
        {
            Name = Lang.Text("Common.Option.Default"),
            Font = LocalizationFontService.BuildLaunchFontFamily(),
            Tag = ""
        });

        foreach (var entry in _fontCache ?? [])
        {
            if (Kind == FontSelectorKind.Chinese && !entry.HasCjkGlyph) continue;
            if (Kind == FontSelectorKind.Latin && entry.HasCjkGlyph) continue;
            CustomFontCollection.Add(new CustomFontProperties { Name = entry.Name, Font = entry.Family, Tag = entry.Family.Source });
        }

        _isInitializing = false;
    }

    /// <summary>
    ///     把 <see cref="_desiredTag" /> 落到下拉框上。列表未就绪时不做任何事，等列表就绪后会再次调用。
    /// </summary>
    private void ApplyDesiredSelection()
    {
        if (!_isFontListReady) return;

        _isInitializing = true;
        var target = CustomFontCollection.FirstOrDefault(
                         item => string.Equals(item.Tag, _desiredTag, StringComparison.OrdinalIgnoreCase))
                     ?? CustomFontCollection.FirstOrDefault(
                         item => string.Equals(item.Name, _desiredTag, StringComparison.OrdinalIgnoreCase));

        if (target is null)
            ComboFont.SelectedIndex = 0;
        else
            ComboFont.SelectedItem = target;
        _isInitializing = false;
    }

    private void LoadFonts()
    {
        Dispatcher.BeginInvoke(async () =>
        {
            ComboFont.IsEnabled = false;
            _isInitializing = true;
            CustomFontCollection.Clear();
            CustomFontCollection.Add(new CustomFontProperties { Name = Lang.Text("Common.State.Loading") });
            ComboFont.SelectedIndex = 0;
            _isInitializing = false;

            try
            {
                await Task.Run(() => GetFontEntries());
            }
            catch (Exception ex)
            {
                LogWrapper.Error(ex, "[Font] 枚举系统字体失败");
                _isFontListReady = true;
                _isInitializing = true;
                CustomFontCollection.Clear();
                CustomFontCollection.Add(new CustomFontProperties
                {
                    Name = Lang.Text("Common.Option.Default"),
                    Font = LocalizationFontService.BuildLaunchFontFamily(),
                    Tag = ""
                });
                _isInitializing = false;
                ComboFont.IsEnabled = true;
                ApplyDesiredSelection();
                return;
            }

            _isFontListReady = true;
            RebuildCollection();
            ComboFont.IsEnabled = true;
            ApplyDesiredSelection();
        });
    }

    /// <summary>
    ///     枚举系统字体。结果按进程缓存，多个选择器与多次开关页面都不会重复扫描。
    /// </summary>
    private static List<FontEntry> GetFontEntries()
    {
        lock (FontCacheLock)
        {
            if (_fontCache is not null) return _fontCache;

            var entries = new List<FontEntry>();
            foreach (var font in Fonts.SystemFontFamilies)
                try
                {
                    if (font.Source.StartsWith("Global ")) continue;

                    var hasCjkGlyph = false;
                    foreach (var typeface in font.GetTypefaces())
                    {
                        if (!typeface.TryGetGlyphTypeface(out var glyph))
                            throw new NullReferenceException(
                                $"字形 {typeface.FaceNames.GetForCurrentUiCulture("(unknown)")} 无法加载");

                        _ = new GlyphTypeface(glyph.FontUri);
                        if (!hasCjkGlyph && glyph.CharacterToGlyphMap.ContainsKey(CjkProbeChar)) hasCjkGlyph = true;
                    }

                    entries.Add(new FontEntry(font.FamilyNames.GetForCurrentUiCulture(), font, hasCjkGlyph));
                }
                catch (Exception ex)
                {
                    LogWrapper.Error(ex, $"发现了一个无法加载的异常的字体：{font.Source}");
                }

            entries.Sort((l, r) => string.Compare(l.Name, r.Name, StringComparison.Ordinal));
            _fontCache = entries;
            return entries;
        }
    }

    private void ComboFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitializing) SelectionChanged?.Invoke(sender, e);
    }

    private CustomFontProperties GetDefaultFont()
    {
        return CustomFontCollection.FirstOrDefault(i => string.IsNullOrEmpty(i.Tag))
               ?? CustomFontCollection.FirstOrDefault()
               ?? new CustomFontProperties();
    }

    /// <summary>
    ///     系统字体条目。
    /// </summary>
    /// <param name="Name">当前 UI 文化下的字体显示名。</param>
    /// <param name="Family">字体族。</param>
    /// <param name="HasCjkGlyph">是否包含汉字字形。</param>
    private sealed record FontEntry(string Name, FontFamily Family, bool HasCjkGlyph);

    public class CustomFontProperties : INotifyPropertyChanged
    {
        public string Name
        {
            get;
            init => SetField(ref field, value);
        } = string.Empty;

        public FontFamily Font
        {
            get;
            set => SetField(ref field, value);
        } = LocalizationFontService.BuildLaunchFontFamily();

        public string Tag
        {
            get;
            set => SetField(ref field, value);
        } = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
