using System;
using System.Windows;
using System.Windows.Controls;
using PCL.Core.App;
using PCL.Core.App.Localization;

namespace PCL;

/// <summary>
///     PCL UL：开发者页面 —— 微软登录。
/// </summary>
public partial class PageDeveloperMs
{
    // 默认使用 PCL 的公开客户端 ID
    private const string DefaultClientId = "fe72edc2-3a6f-4280-90e8-e2beb64ce7e1";

    private static readonly string[] PresetIds =
    {
        DefaultClientId,
        "6a3728d6-27a3-4180-99bb-479895b8f88e",
        "6b329578-bfec-42a3-b503-303ab3f2ac96",
        "4a07b708-b86d-4365-a55f-f4f23ecb85ab"
    };

    private bool _loading;

    public PageDeveloperMs()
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
            if (string.IsNullOrEmpty(current))
            {
                current = DefaultClientId;
                Config.Preference.MsClientId = current;
            }

            var index = Array.FindIndex(PresetIds,
                x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase));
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

            TextCurrentId.Text = Lang.Text("Setup.Developer.Ms.Current", current);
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
            TextCurrentId.Text = Lang.Text("Setup.Developer.Ms.Current", PresetIds[index]);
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
            TextCurrentId.Text = Lang.Text("Setup.Developer.Ms.Current", text);
        }
        finally
        {
            _loading = false;
        }
    }

    private void ButtonReset_OnClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        Reset();
    }

    /// <summary>
    ///     PCL UL：左栏「初始化」按钮调用，把客户端 ID 恢复为默认的 PCL 客户端 ID。
    /// </summary>
    public void Reset()
    {
        Config.Preference.MsClientId = DefaultClientId;
        Reload();
    }

    private void ButtonOpenLink_OnClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ModBase.OpenWebsite("https://www.microsoft.com/link");
    }
}