using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Logging;

namespace PCL;

/// <summary>
///     PCL UL：开发者设置页，集中存放偏技术向、但普通用户也能使用的选项。
/// </summary>
public partial class PageSetupDeveloper
{
    // 下拉列表中内置的公开客户端 ID，顺序与界面中的选项一一对应
    private static readonly string[] PresetIds =
    {
        "fe72edc2-3a6f-4280-90e8-e2beb64ce7e1",
        "6a3728d6-27a3-4180-99bb-479895b8f88e",
        "6b329578-bfec-42a3-b503-303ab3f2ac96",
        "4a07b708-b86d-4365-a55f-f4f23ecb85ab"
    };

    private bool _loading;

    public PageSetupDeveloper()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _loading = true;
        try
        {
            var current = Config.Preference.MsClientId ?? "";
            var index = Array.FindIndex(PresetIds, x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                ComboMsClientId.SelectedIndex = index;
                TextMsClientId.Text = "";
            }
            else
            {
                ComboMsClientId.SelectedIndex = PresetIds.Length; // 自定义
                TextMsClientId.Text = current;
            }

            CheckForceShow.Checked = PageSetupUI.HiddenForceShow;

            TextRuntime.Text = Lang.Text("Setup.Developer.Runtime.Version",
                typeof(PageSetupDeveloper).Assembly.GetName().Version?.ToString() ?? "-");
            TextDotNet.Text = Lang.Text("Setup.Developer.Runtime.DotNet", Environment.Version.ToString());
            TextPath.Text = Basics.ExecutableDirectory;
        }
        finally
        {
            _loading = false;
        }
    }

    private void ComboMsClientId_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded)
            return;
        var index = ComboMsClientId.SelectedIndex;
        if (index < 0 || index >= PresetIds.Length)
            return;
        _loading = true;
        try
        {
            Config.Preference.MsClientId = PresetIds[index];
            TextMsClientId.Text = "";
        }
        finally
        {
            _loading = false;
        }
    }

    private void TextMsClientId_OnValidatedTextChanged(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        var text = TextMsClientId.Text?.Trim() ?? "";
        if (string.IsNullOrEmpty(text))
            return;
        Config.Preference.MsClientId = text;
        _loading = true;
        try
        {
            ComboMsClientId.SelectedIndex = PresetIds.Length;
        }
        finally
        {
            _loading = false;
        }
    }

    private void CheckForceShow_Change(object sender, bool user)
    {
        if (_loading)
            return;
        PageSetupUI.HiddenForceShow = user;
    }

    private void ButtonOpenConfig_OnClick(object sender, MouseButtonEventArgs e)
    {
        Basics.OpenPath(Path.Combine(Basics.ExecutableDirectory, "PCL"));
    }

    private void ButtonOpenLog_OnClick(object sender, MouseButtonEventArgs e)
    {
        Basics.OpenPath(LogService.Logger.Configuration.StoreFolder);
    }
}
