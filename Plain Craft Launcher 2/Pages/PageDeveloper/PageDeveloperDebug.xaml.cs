using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using PCL.Core.App;
using PCL.Core.App.Localization;
using PCL.Core.Logging;

namespace PCL;

/// <summary>
///     PCL UL：开发者页面 —— 调试与诊断。
/// </summary>
public partial class PageDeveloperDebug
{
    public PageDeveloperDebug()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            CheckForceShow.Checked = PageSetupUI.HiddenForceShow;
            RefreshStatus();
        };
    }

    private void CheckForceShow_Change(object sender, bool user)
    {
        if (!IsLoaded)
            return;
        PageSetupUI.HiddenForceShow = user;
    }

    private void RefreshStatus()
    {
        var process = Process.GetCurrentProcess();
        TextArch.Text = RuntimeInformation.ProcessArchitecture.ToString();
        TextMemory.Text = (process.WorkingSet64 / 1024d / 1024d).ToString("N1") + " MB";
        TextThreads.Text = process.Threads.Count.ToString();
        var uptime = DateTime.Now - process.StartTime;
        TextUptime.Text = $"{(int)uptime.TotalHours:00}:{uptime.Minutes:00}:{uptime.Seconds:00}";
    }

    /// <summary>
    ///     PCL UL：左栏「初始化」按钮调用，恢复调试开关的默认状态。
    /// </summary>
    public void Reset()
    {
        PageSetupUI.HiddenForceShow = false;
        CheckForceShow.Checked = false;
        RefreshStatus();
    }

    private void ButtonOpenConfig_OnClick(object sender, MouseButtonEventArgs e)
    {
        Basics.OpenPath(Path.Combine(Basics.ExecutableDirectory, "PCUL"));
    }

    private void ButtonOpenLog_OnClick(object sender, MouseButtonEventArgs e)
    {
        Basics.OpenPath(LogService.Logger.Configuration.StoreFolder);
    }

    private void ButtonOpenApp_OnClick(object sender, MouseButtonEventArgs e)
    {
        Basics.OpenPath(Basics.ExecutableDirectory);
    }

    private void ButtonCopyInfo_OnClick(object sender, MouseButtonEventArgs e)
    {
        var version = typeof(PageDeveloperDebug).Assembly.GetName().Version?.ToString() ?? "-";
        var info = string.Join(Environment.NewLine, new[]
        {
            $"PCL UL {version}",
            $".NET {Environment.Version}",
            $"Process: {RuntimeInformation.ProcessArchitecture}",
            $"OS: {RuntimeInformation.OSDescription}",
            $"OS Arch: {RuntimeInformation.OSArchitecture}",
            $"Path: {Basics.ExecutableDirectory}"
        });
        Clipboard.SetText(info);
        HintService.Hint(Lang.Text("Setup.Developer.Debug.Copied"), HintType.Success, false);
    }
}
