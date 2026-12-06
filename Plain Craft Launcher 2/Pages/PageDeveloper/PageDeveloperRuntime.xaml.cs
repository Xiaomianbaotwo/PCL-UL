using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using PCL.Core.App;

namespace PCL;

/// <summary>
///     PCL UL：开发者页面 —— 运行环境与电脑配置。
/// </summary>
public partial class PageDeveloperRuntime
{
    public PageDeveloperRuntime()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
    }

    /// <summary>
    ///     PCL UL：左栏「刷新」按钮调用。运行环境页全是只读信息，刷新即重新采集。
    /// </summary>
    public void Refresh()
    {
        Reload();
    }

    private void Reload()
    {
        TextRuntime.Text = typeof(PageDeveloperRuntime).Assembly.GetName().Version?.ToString() ?? "-";
        TextDotNet.Text = ".NET " + Environment.Version;
        TextPath.Text = Basics.ExecutableDirectory;

        TextOs.Text = RuntimeInformation.OSDescription;
        TextArch.Text = RuntimeInformation.OSArchitecture.ToString();
        TextCpu.Text = $"{Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}（{Environment.ProcessorCount} 线程）";
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        TextMemory.Text = (memory / 1024d / 1024d / 1024d).ToString("N1") + " GB";
        TextScreen.Text = $"{SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}";
        var dpi = VisualTreeHelper.GetDpi(this);
        TextDpi.Text = $"{dpi.DpiScaleX * 100:0}%";
    }
}