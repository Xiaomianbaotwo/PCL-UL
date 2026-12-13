using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using PCL.Core.App;
using PCL.Core.App.Localization;

namespace PCL;

public partial class PageDownloadBedrock
{
    private BedrockCatalogResult? _catalog;
    private BedrockRelease? _selected;
    private BedrockAssetMetadata? _metadata;
    private BedrockVerifiedFile? _verified;
    private BedrockInstallManifest? _installed;
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _metadataCts;
    private Func<Task>? _retryAction;
    private readonly Dictionary<string, MyListItem> _versionItems = new();
    private bool _isBusy;
    private bool _initialized;
    private bool _suppressSelectionChanged;
    private string _searchText = "";
    private bool _stableOnly;
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(280) };

    public PageDownloadBedrock()
    {
        InitializeComponent();

        BtnRefresh.Click += (_, _) => _ = RefreshCatalogAsync();
        BtnDownload.Click += (_, _) => _ = StartDownloadAsync();
        BtnCancel.Click += (_, _) => CancelCurrentOperation();
        BtnInstall.Click += (_, _) => _ = StartInstallAsync();
        BtnChangeFolder.Click += BtnChangeFolder_Click;
        BtnOpenFolder.Click += BtnOpenFolder_Click;
        BtnStart.Click += BtnStart_Click;
        BtnCopyCommand.Click += BtnCopyCommand_Click;
        BtnClearCache.Click += (_, _) => ClearCache();
        TxtSearch.TextChanged += (_, _) =>
        {
            _searchDebounce.Stop();
            _searchDebounce.Start();
        };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            ApplyVersionFilter();
        };
        ChkStableOnly.Change += (_, _) =>
        {
            _stableOnly = ChkStableOnly.Checked == true;
            BuildVersionList(_selected?.Platform == SelectedPlatform ? _selected.Version : null);
        };
        BtnRetry.Click += (_, _) =>
        {
            var action = _retryAction ?? RefreshCatalogAsync;
            _retryAction = null;
            HideError();
            _ = action();
        };

        _suppressSelectionChanged = true;        ComboPlatform.Items.Add(Lang.Text("Download.Bedrock.Platform.Windows"));
        ComboPlatform.Items.Add(Lang.Text("Download.Bedrock.Platform.Linux"));
        ComboPlatform.SelectedIndex = 0;
        _suppressSelectionChanged = false;

        ComboPlatform.SelectionChanged += OnSelectionChanged;
        Loaded += (_, _) =>
        {
            if (_initialized)
            {
                UpdateInstallInfo();
                return;
            }

            _initialized = true;
            PanBack.ScrollToHome();
            RefreshCacheInfo();
            _ = RefreshCatalogAsync();
        };
        Unloaded += (_, _) =>
        {
            // 只取消，不释放：探测方法可能仍在使用取消令牌。
            _metadataCts?.Cancel();
            _metadataCts = null;
        };
    }

    /// <summary>由下载页左栏的刷新按钮调用。</summary>
    public void Refresh()
    {
        _ = RefreshCatalogAsync();
    }

    private BedrockPlatform SelectedPlatform => ComboPlatform.SelectedIndex == 1
        ? BedrockPlatform.Linux
        : BedrockPlatform.Windows;

    private static string KeyOf(BedrockRelease release)
    {
        return release.Platform + "/" + release.Channel + "/" + release.Version;
    }

    private string PlatformText(BedrockPlatform platform) => platform == BedrockPlatform.Windows
        ? Lang.Text("Download.Bedrock.Platform.Windows")
        : Lang.Text("Download.Bedrock.Platform.Linux");

    private string ChannelText(BedrockChannel channel) => channel == BedrockChannel.Preview
        ? Lang.Text("Download.Bedrock.Channel.Preview")
        : Lang.Text("Download.Bedrock.Channel.Stable");

    private async Task RefreshCatalogAsync()
    {
        if (_isBusy)
            return;

        PanBack.Visibility = Visibility.Collapsed;
        PanLoad.Visibility = Visibility.Visible;
        HideError();
        BtnDownload.IsEnabled = false;
        LabVersion.Text = Lang.Text("Download.Bedrock.Select.Loading");
        LabMeta.Text = Lang.Text("Download.Bedrock.Select.Loading");

        try
        {
            var previousVersion = _selected is { } previous && previous.Platform == SelectedPlatform
                ? previous.Version
                : null;
            _catalog = await BedrockDownloadService.FetchVersionListAsync();
            BuildVersionList(previousVersion);
            if (_catalog.Warning is { Length: > 0 })
            {
                HintCache.Visibility = Visibility.Visible;
                HintCache.Text = _catalog.Warning;
            }
            else
            {
                HintCache.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 获取版本列表失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            _catalog = null;
            _selected = null;
            _metadata = null;
            _verified = null;
            LabVersion.Text = Lang.Text("Download.Bedrock.Select.LoadFailed");
            LabMeta.Text = ex.Message;
            BtnDownload.IsEnabled = false;
            BtnInstall.IsEnabled = false;
            _retryAction = RefreshCatalogAsync;
            ShowError(Lang.Text("Download.Bedrock.Select.LoadFailed"), ex.Message);
        }
        finally
        {
            PanLoad.Visibility = Visibility.Collapsed;
            PanBack.Visibility = Visibility.Visible;
            UpdateActionState();
        }
    }

    private void ApplyVersionFilter()
    {
        _searchText = TxtSearch.Text ?? "";
        var keep = _selected is { } current && current.Platform == SelectedPlatform ? current.Version : null;
        BuildVersionList(keep);
    }

    private void BuildVersionList(string? previousVersion)
    {
        PanVersionList.Children.Clear();
        _versionItems.Clear();
        if (_catalog is null)
        {
            LabVersionCount.Text = "";
            return;
        }

        var platform = SelectedPlatform;
        var releases = _catalog.Releases.Where(item => item.Platform == platform).ToArray();
        var query = _searchText.Trim();
        var visible = releases
            .Where(item => !_stableOnly || item.Channel == BedrockChannel.Stable)
            .Where(item => query.Length == 0 || item.Version.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        LabVersionCount.Text = query.Length > 0 || _stableOnly
            ? Lang.Text("Download.Bedrock.Select.Matched", visible.Length, releases.Length)
            : Lang.Text("Download.Bedrock.Select.Total", releases.Length);

        AddVersionGroup(Lang.Text("Download.Bedrock.Channel.Preview"),
            visible.Where(item => item.Channel == BedrockChannel.Preview));
        AddVersionGroup(Lang.Text("Download.Bedrock.Channel.Stable"),
            visible.Where(item => item.Channel == BedrockChannel.Stable));

        if (visible.Length == 0)
        {
            PanVersionList.Children.Add(new TextBlock
            {
                Text = Lang.Text("Download.Bedrock.Search.Empty"),
                Margin = new Thickness(9, 14, 9, 9),
                Opacity = 0.62,
                TextWrapping = TextWrapping.Wrap
            });
            UpdateSelectedRelease(null);
            return;
        }

        var target = visible.FirstOrDefault(item => item.Version == previousVersion)
                     ?? visible.FirstOrDefault();
        SelectRelease(target, true);
    }

    private void AddVersionGroup(string title, IEnumerable<BedrockRelease> releases)
    {
        var items = releases.ToArray();
        if (items.Length == 0)
            return;

        PanVersionList.Children.Add(new TextBlock
        {
            Text = $"{title}（{items.Length}）",
            Margin = new Thickness(9, 10, 9, 5),
            Opacity = 0.62
        });
        foreach (var release in items)
        {
            var item = new MyListItem
            {
                Title = release.Version,
                Info = ChannelText(release.Channel),
                SvgIcon = release.Channel == BedrockChannel.Preview ? "lucide/flask-conical" : "lucide/server",
                Type = MyListItem.CheckType.RadioBox,
                Margin = new Thickness(0, 0, 0, 1),
                tag = release
            };
            item.Click += (sender, _) =>
            {
                if (((MyListItem)sender).tag is BedrockRelease clicked)
                    SelectRelease(clicked, true);
            };
            PanVersionList.Children.Add(item);
            _versionItems[KeyOf(release)] = item;
        }
    }

    private void SelectRelease(BedrockRelease? release, bool syncList)
    {
        UpdateSelectedRelease(release);
        if (!syncList || release is null)
            return;
        if (_versionItems.TryGetValue(KeyOf(release), out var item) && !item.Checked)
        {
            _suppressSelectionChanged = true;
            item.Checked = true;
            _suppressSelectionChanged = false;
        }
    }

    private void UpdateSelectedRelease(BedrockRelease? release)
    {
        _metadataCts?.Cancel();
        _metadataCts?.Dispose();
        _metadataCts = null;
        HintSelection.Visibility = Visibility.Collapsed;

        _selected = release;
        _metadata = null;
        _verified = null;

        if (release is null)
        {
            LabVersion.Text = Lang.Text("Download.Bedrock.Select.NoRelease");
            LabMeta.Text = "";
            BtnDownload.IsEnabled = false;
            BtnInstall.IsEnabled = false;
            BtnStart.Visibility = Visibility.Collapsed;
            BtnCopyCommand.Visibility = Visibility.Collapsed;
            UpdateInstallInfo();
            return;
        }

        BtnStart.Visibility = release.Platform == BedrockPlatform.Windows ? Visibility.Visible : Visibility.Collapsed;
        BtnCopyCommand.Visibility = release.Platform == BedrockPlatform.Linux ? Visibility.Visible : Visibility.Collapsed;
        LabVersion.Text = release.Version;
        LabMeta.Text = BuildMetaText(release, null);
        BtnDownload.IsEnabled = !_isBusy;
        BtnInstall.IsEnabled = false;
        UpdateInstallInfo();
        _ = ProbeSelectedAsync(release);
    }

    private async Task ProbeSelectedAsync(BedrockRelease release)
    {
        var cts = new CancellationTokenSource();
        _metadataCts = cts;
        try
        {
            var metadata = await BedrockDownloadService.ProbeAsync(release, cts.Token);
            if (_selected != release)
                return;
            _metadata = metadata;
            LabMeta.Text = BuildMetaText(release, metadata);
            if (metadata is null)
            {
                HintSelection.Visibility = Visibility.Visible;
                HintSelection.Text = Lang.Text("Download.Bedrock.Select.MetaFailed");
            }
            else
            {
                HintSelection.Visibility = Visibility.Collapsed;
            }
            UpdateActionState();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 获取文件信息失败", ModBase.LogLevel.Debug);
            if (_selected == release)
            {
                LabMeta.Text = BuildMetaText(release, null);
                HintSelection.Visibility = Visibility.Visible;
                HintSelection.Text = Lang.Text("Download.Bedrock.Select.MetaFailed");
            }
        }
        finally
        {
            if (ReferenceEquals(_metadataCts, cts))
                _metadataCts = null;
            cts.Dispose();
        }
    }

    private string BuildMetaText(BedrockRelease release, BedrockAssetMetadata? metadata)
    {
        var parts = new List<string>
        {
            PlatformText(release.Platform),
            ChannelText(release.Channel),
            release.FileName
        };
        if (metadata?.ContentLength is > 0)
            parts.Add(FormatSize(metadata.ContentLength));
        if (metadata?.LastModified is { } modified)
            parts.Add(Lang.Date(modified.LocalDateTime, "d"));
        if (!string.IsNullOrWhiteSpace(metadata?.ContentMd5Base64))
            parts.Add(Lang.Text("Download.Bedrock.Select.Md5Available"));
        return string.Join(" · ", parts);
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged || !_initialized)
            return;
        BuildVersionList(null);
    }

    private async Task StartDownloadAsync()
    {
        if (_isBusy || _selected is null)
            return;

        var release = _selected;
        var cachePath = BedrockDownloadService.GetCachePath(release);
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        HideError();
        SetBusyUi(true);
        CardProgress.Visibility = Visibility.Visible;

        try
        {
            var progress = new Progress<BedrockDownloadProgress>(UpdateProgress);
            _verified = await BedrockDownloadService.DownloadAsync(release, cachePath, _metadata, progress, cts.Token);
            _metadata = _verified.Metadata ?? _metadata;
            _retryAction = null;
            UpdateProgress(new BedrockDownloadProgress(BedrockDownloadStage.Completed,
                new FileInfo(cachePath).Length, new FileInfo(cachePath).Length, 0));
            HintService.Hint(Lang.Text("Download.Bedrock.Status.Downloaded"));
        }
        catch (OperationCanceledException)
        {
            UpdateProgress(new BedrockDownloadProgress(BedrockDownloadStage.Cancelled, 0, null, 0));
            HintService.Hint(Lang.Text("Download.Bedrock.Status.Cancelled"));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 下载失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            _retryAction = StartDownloadAsync;
            ShowError(Lang.Text("Download.Bedrock.Status.DownloadFailed"), ex.Message);
            UpdateProgress(new BedrockDownloadProgress(BedrockDownloadStage.Failed, 0, null, 0));
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
                _downloadCts = null;
            cts.Dispose();
            SetBusyUi(false);
            RefreshCacheInfo();
        }
    }

    private async Task StartInstallAsync()
    {
        if (_isBusy || _selected is null)
            return;

        var release = _selected;
        var cachePath = BedrockDownloadService.GetCachePath(release);
        if (_verified is null && !File.Exists(cachePath))
        {
            HintService.Hint(Lang.Text("Download.Bedrock.Status.NeedDownload"));
            return;
        }

        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        HideError();
        SetBusyUi(true);
        CardProgress.Visibility = Visibility.Visible;

        try
        {
            var progress = new Progress<BedrockDownloadProgress>(UpdateProgress);
            if (_verified is null || !File.Exists(_verified.Path))
                _verified = await BedrockDownloadService.DownloadAsync(release, cachePath, _metadata, progress, cts.Token);

            var manifest = await BedrockInstallService.InstallAsync(_verified.Path, release, _verified.Sha256,
                _verified.Metadata ?? _metadata, progress, cts.Token);
            _installed = manifest;
            _retryAction = null;
            UpdateInstallInfo();
            HintService.Hint(Lang.Text("Download.Bedrock.Status.Installed"));
        }
        catch (OperationCanceledException)
        {
            UpdateProgress(new BedrockDownloadProgress(BedrockDownloadStage.Cancelled, 0, null, 0));
            HintService.Hint(Lang.Text("Download.Bedrock.Status.Cancelled"));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 安装失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            if (ex is InvalidDataException)
            {
                // 缓存文件被替换或损坏时，强制下一次从官方重新下载。
                _verified = null;
                try
                {
                    File.Delete(cachePath);
                }
                catch (IOException)
                {
                }
                // 【修复】缓存文件只读时 File.Delete 抛 UnauthorizedAccessException，原实现只忽略 IOException，
                // 异常会从 catch 分支再次抛出，用户看不到“安装失败”提示，只在日志里留下未观察的异步任务异常。
                catch (UnauthorizedAccessException deleteEx)
                {
                    ModBase.Log(deleteEx, "[Bedrock] 清理损坏缓存失败：" + cachePath, ModBase.LogLevel.Debug);
                }
            }
            _retryAction = StartInstallAsync;
            ShowError(Lang.Text("Download.Bedrock.Status.InstallFailed"), ex.Message);
            UpdateProgress(new BedrockDownloadProgress(BedrockDownloadStage.Failed, 0, null, 0));
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts))
                _downloadCts = null;
            cts.Dispose();
            SetBusyUi(false);
            RefreshCacheInfo();
        }
    }

    private void CancelCurrentOperation()
    {
        _downloadCts?.Cancel();
        BtnCancel.IsEnabled = false;
    }

    private void SetBusyUi(bool busy)
    {
        _isBusy = busy;
        BtnRefresh.IsEnabled = !busy;
        ComboPlatform.IsEnabled = !busy;
        PanVersionList.IsEnabled = !busy;
        BtnChangeFolder.IsEnabled = !busy;
        TxtSearch.IsEnabled = !busy;
        ChkStableOnly.IsEnabled = !busy;
        BtnClearCache.IsEnabled = !busy;
        BtnCancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BtnCancel.IsEnabled = busy;
        UpdateActionState();
    }

    private void UpdateActionState()
    {
        if (_isBusy)
        {
            BtnDownload.IsEnabled = false;
            BtnInstall.IsEnabled = false;
            BtnStart.IsEnabled = false;
            return;
        }

        BtnDownload.IsEnabled = _selected is not null;
        var cachePath = _selected is null ? null : BedrockDownloadService.GetCachePath(_selected);
        var verifiedFileExists = _verified is not null && File.Exists(_verified.Path);
        BtnInstall.IsEnabled = _selected is not null &&
                               (verifiedFileExists || (cachePath is not null && File.Exists(cachePath)));
        BtnStart.IsEnabled = false;
        if (_selected is null || _selected.Platform != BedrockPlatform.Windows)
            return;
        try
        {
            var folder = BedrockInstallService.GetInstallFolder(_selected);
            BtnStart.IsEnabled = File.Exists(Path.Combine(folder, _selected.RequiredServerFile)) &&
                                 !BedrockInstallService.IsInstallIncomplete(folder) &&
                                 !BedrockInstallService.IsServerRunning(folder);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 刷新启动按钮状态失败", ModBase.LogLevel.Debug);
        }
    }

    private void UpdateInstallInfo()
    {
        if (_selected is null)
        {
            LabFolder.Text = BedrockInstallService.ResolveRootFolder();
            LabInstalled.Text = Lang.Text("Download.Bedrock.Install.NotInstalled");
            BtnStart.IsEnabled = false;
            return;
        }

        var folder = BedrockInstallService.GetInstallFolder(_selected);
        LabFolder.Text = folder;
        _installed = BedrockInstallService.ReadManifest(folder);
        var executable = Path.Combine(folder, _selected.RequiredServerFile);
        if (BedrockInstallService.IsInstallIncomplete(folder))
        {
            LabInstalled.Text = Lang.Text("Download.Bedrock.Install.Incomplete");
        }
        else if (_installed is not null)
        {
            if (!File.Exists(executable))
            {
                LabInstalled.Text = Lang.Text("Download.Bedrock.Install.Incomplete");
            }
            else
            {
                LabInstalled.Text = Lang.Text("Download.Bedrock.Install.Installed", _installed.Version,
                    Lang.Date(_installed.InstalledAt.LocalDateTime, "g"));
                if (!string.Equals(_installed.Version, _selected.Version, StringComparison.OrdinalIgnoreCase))
                    LabInstalled.Text += " " + Lang.Text("Download.Bedrock.Install.UpdateAvailable", _selected.Version);
            }
        }
        else if (File.Exists(executable))
        {
            LabInstalled.Text = Lang.Text("Download.Bedrock.Install.InstalledUnknown");
        }
        else
        {
            LabInstalled.Text = Lang.Text("Download.Bedrock.Install.NotInstalled");
        }

        UpdateActionState();
    }

    private void UpdateProgress(BedrockDownloadProgress progress)
    {
        CardProgress.Visibility = Visibility.Visible;
        var total = progress.TotalBytes;
        var percentage = progress.Percentage;
        BarProgress.Value = percentage ?? 0;
        BarProgress.IsIndeterminate = progress.Stage == BedrockDownloadStage.Downloading && total is null;

        var stage = progress.Stage switch
        {
            BedrockDownloadStage.Preparing => Lang.Text("Download.Bedrock.Progress.Preparing"),
            BedrockDownloadStage.Connecting => Lang.Text("Download.Bedrock.Progress.Connecting"),
            BedrockDownloadStage.Downloading => Lang.Text("Download.Bedrock.Progress.Downloading"),
            BedrockDownloadStage.Verifying => Lang.Text("Download.Bedrock.Progress.Verifying"),
            BedrockDownloadStage.Installing => Lang.Text("Download.Bedrock.Progress.Installing"),
            BedrockDownloadStage.Completed => Lang.Text("Download.Bedrock.Progress.Completed"),
            BedrockDownloadStage.Cancelled => Lang.Text("Download.Bedrock.Progress.Cancelled"),
            _ => Lang.Text("Download.Bedrock.Progress.Failed")
        };

        if (progress.Stage == BedrockDownloadStage.Installing)
        {
            BarProgress.IsIndeterminate = true;
            BarProgress.Value = 0;
            LabProgress.Text = stage;
            LabSpeed.Text = "";
            return;
        }

        if (progress.Stage == BedrockDownloadStage.Completed)
        {
            BarProgress.IsIndeterminate = false;
            BarProgress.Value = 100;
            LabProgress.Text = stage;
            LabSpeed.Text = "";
            return;
        }

        var bytes = total is > 0
            ? $"{FormatSize(progress.DownloadedBytes)} / {FormatSize(total.Value)}"
            : progress.DownloadedBytes > 0 ? FormatSize(progress.DownloadedBytes) : "";
        LabProgress.Text = percentage is null
            ? $"{stage} {bytes}"
            : $"{stage} {percentage:0.0}% {bytes}";
        LabSpeed.Text = progress.BytesPerSecond > 0
            ? Lang.Text("Download.Bedrock.Progress.Speed", FormatSize((long)progress.BytesPerSecond))
            : "";
    }


    private void BtnChangeFolder_Click(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy)
            return;
        try
        {
            var initialFolder = BedrockInstallService.ResolveRootFolder();
            try
            {
                Directory.CreateDirectory(initialFolder);
            }
            catch
            {
                initialFolder = ModBase.exePath;
            }

            var dialog = new OpenFolderDialog
            {
                Title = Lang.Text("Download.Bedrock.Install.ChangeFolder"),
                InitialDirectory = initialFolder
            };
            if (dialog.ShowDialog() != true)
                return;
            Config.Download.BedrockInstallFolder = dialog.FolderName;
            UpdateInstallInfo();
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 选择安装目录失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            ShowError(Lang.Text("Download.Bedrock.Install.ChangeFolder"), ex.Message);
        }
    }

    private void BtnOpenFolder_Click(object sender, MouseButtonEventArgs e)
    {
        try
        {
            var folder = _selected is null
                ? BedrockInstallService.ResolveRootFolder()
                : BedrockInstallService.GetInstallFolder(_selected);
            Directory.CreateDirectory(folder);
            ModBase.OpenExplorer(folder);
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 打开安装目录失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            ShowError(Lang.Text("Download.Bedrock.Install.OpenFolder"), ex.Message);
        }
    }

    private void BtnStart_Click(object sender, MouseButtonEventArgs e)
    {
        if (_selected is null)
            return;
        try
        {
            var folder = BedrockInstallService.GetInstallFolder(_selected);
            BedrockInstallService.StartServer(folder, _selected);
            HintService.Hint(Lang.Text("Download.Bedrock.Status.ServerStarted"));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 启动服务端失败", ModBase.LogLevel.Feedback,
                userSummary: Lang.Text("Download.Error.OperationFailed"));
            ShowError(Lang.Text("Download.Bedrock.Status.StartFailed"), ex.Message);
        }
    }

    private void BtnCopyCommand_Click(object sender, MouseButtonEventArgs e)
    {
        try
        {
            var folder = _selected is null
                ? BedrockInstallService.ResolveRootFolder()
                : BedrockInstallService.GetInstallFolder(_selected);
            Clipboard.SetText(BedrockInstallService.GetLinuxCommand(folder));
            HintService.Hint(Lang.Text("Download.Bedrock.Status.CommandCopied"));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 复制启动命令失败", ModBase.LogLevel.Debug);
            ShowError(Lang.Text("Download.Bedrock.Status.CopyFailed"), ex.Message);
        }
    }

    private void ShowError(string title, string message)
    {
        CardError.Visibility = Visibility.Visible;
        LabError.Text = title + "\n" + message;
    }

    private void HideError()
    {
        CardError.Visibility = Visibility.Collapsed;
        LabError.Text = "";
    }

    private static string CacheFolder => Path.Combine(ModBase.pathTemp, "Cache", "Bedrock");

    private static long GetCacheSize()
    {
        try
        {
            if (!Directory.Exists(CacheFolder))
                return 0;
            var total = 0L;
            foreach (var file in Directory.EnumerateFiles(CacheFolder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return total;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 统计缓存占用失败", ModBase.LogLevel.Debug);
            return 0;
        }
    }

    private void RefreshCacheInfo()
    {
        try
        {
            LabCache.Text = Lang.Text("Download.Bedrock.Cache.Label", FormatSize(GetCacheSize()));
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 刷新缓存信息失败", ModBase.LogLevel.Debug);
        }
    }

    private void ClearCache()
    {
        if (_isBusy)
            return;
        HintCacheCleared.Visibility = Visibility.Collapsed;
        var size = GetCacheSize();
        if (size <= 0)
        {
            RefreshCacheInfo();
            HintCacheCleared.Text = Lang.Text("Download.Bedrock.Cache.Empty");
            HintCacheCleared.Visibility = Visibility.Visible;
            return;
        }
        try
        {
            if (Directory.Exists(CacheFolder))
                Directory.Delete(CacheFolder, true);
            _verified = null;
            HintCacheCleared.Text = Lang.Text("Download.Bedrock.Cache.Cleared", FormatSize(size));
            HintCacheCleared.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ModBase.Log(ex, "[Bedrock] 清理缓存失败", ModBase.LogLevel.Debug);
            HintCacheCleared.Text = Lang.Text("Download.Bedrock.Cache.Failed");
            HintCacheCleared.Visibility = Visibility.Visible;
        }
        RefreshCacheInfo();
        UpdateActionState();
    }

    private static string FormatSize(long bytes)
    {
        const double kb = 1024d;
        const double mb = kb * 1024d;
        const double gb = mb * 1024d;
        if (bytes >= gb)
            return (bytes / gb).ToString("0.00") + " GB";
        if (bytes >= mb)
            return (bytes / mb).ToString("0.0") + " MB";
        if (bytes >= kb)
            return (bytes / kb).ToString("0.0") + " KB";
        return bytes.ToString(CultureInfo.InvariantCulture) + " B";
    }
}
