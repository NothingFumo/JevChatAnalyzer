using System.Text.RegularExpressions;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using JevChatAnalyzer.App.Services;
using JevChatAnalyzer.Core.Judge;
using JevChatAnalyzer.Core.Keys;
using JevChatAnalyzer.Core.Ledger;
using JevChatAnalyzer.Core.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using WinRT.Interop;

namespace JevChatAnalyzer.App.Views;

/// <summary>设置页：微信密钥 / 判读后端 / 本地引擎模型 / 语音转写 / 隐私与写回 / 关于。</summary>
public sealed partial class SettingsPage : Page
{
    private CancellationTokenSource? _judgeDownloadCts;
    private string? _judgeBusyModelId;
    private readonly Dictionary<string, string> _judgeErrors = new();
    private CancellationTokenSource? _voiceDownloadCts;
    private bool _loadingSettings;
    private int _judgeColumns = 2;

    public SettingsPage()
    {
        InitializeComponent();
        LoadSettings();
        AppState.Instance.ConnectionChanged += OnConnectionChanged;
        JudgeCards.SizeChanged += (_, e) => UpdateJudgeColumns(e.NewSize.Width);
    }

    private void OnConnectionChanged() => DispatcherQueue.TryEnqueue(RefreshAccounts);

    /// <summary>设置页不做导航缓存，离开时退订，避免每次进入都留一个旧页面实例。</summary>
    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        AppState.Instance.ConnectionChanged -= OnConnectionChanged;
        base.OnNavigatedFrom(e);
    }

    /// <summary>页面已开启导航缓存（订阅只注册一次），每次进入时刷新一次可见状态。</summary>
    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        LoadSettings();
        if (e.Parameter is string tag) SelectTab(tag);
    }

    private void SelectTab(string tag)
    {
        foreach (var obj in TabList.Items)
        {
            if (obj is ListViewItem item && item.Tag?.ToString() == tag)
            {
                item.IsSelected = true;
                return;
            }
        }
    }

    private void LoadSettings()
    {
        _loadingSettings = true;
        try
        {
            LoadSettingsCore();
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    private void LoadSettingsCore()
    {
        var s = AppState.Instance.Settings;
        VoiceSwitch.IsOn = s.VoiceEnabled;
        VoiceModelDirBox.Text = s.VoiceModelDir;
        WriteBackSwitch.IsOn = s.AutoWriteEnabled;
        DraftSwitch.IsOn = s.DraftEnabled;
        DraftEndpointBox.Text = s.DraftEndpoint;
        DraftModelBox.Text = s.DraftModel;
        DraftApiKeyEnvBox.Text = s.DraftApiKeyEnv;
        UpdateDraftKeyHint();
        ElevateButton.Visibility = Elevation.IsElevated ? Visibility.Collapsed : Visibility.Visible;

        RefreshAccounts();
        MirrorOfficial.IsChecked = s.ModelMirror != "hf-mirror";
        MirrorHf.IsChecked = s.ModelMirror == "hf-mirror";
        JudgeThreadsBox.Value = s.JudgeThreads;
        JudgeGpuSwitch.IsOn = s.JudgeUseGpu;
        BuildJudgeCards();
        ShowJudgeStatus();
        var transcriber = AppState.Instance.Transcriber;
        AutoSaveHint.Text = "设置更改后会自动保存";
        VoiceDirHint.Visibility = Visibility.Collapsed;
        var version = typeof(JevChatAnalyzer.App.App).Assembly.GetName().Version;
        VersionText.Text = $"版本 {version?.ToString(3) ?? "未知"}";
        PathsText.Text = "数据目录：" + Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JevChatAnalyzer") +
            "（判读台账、模型与日志）";
        VoiceModelStatus.Text = transcriber.IsModelReady
            ? $"模型已就绪：{transcriber.ModelFiles.ModelPath}（{FormatSize(new FileInfo(transcriber.ModelFiles.ModelPath).Length)}）"
            : "模型未下载。";
    }

    // ── 多账号：密钥持久化 / 切换 / 数据目录 ─────────────────────────

    private void RefreshAccounts()
    {
        var state = AppState.Instance;
        var current = state.Account?.WxId;
        var rows = new List<AccountRow>();
        foreach (var account in state.KeyVault.ListAccounts())
        {
            var isCurrent = string.Equals(account.WxId, current, StringComparison.Ordinal);
            var name = !string.IsNullOrWhiteSpace(account.NickName)
                ? account.NickName!
                : isCurrent && !string.IsNullOrWhiteSpace(state.Account?.DisplayName)
                    ? state.Account!.DisplayName
                    : "未命名账号";
            var path = string.IsNullOrWhiteSpace(account.DataPath) ? "数据目录：自动定位" : account.DataPath!;
            rows.Add(new AccountRow(account.WxId, name, path, isCurrent,
                isCurrent ? state.Account?.AvatarPath : null));
        }

        AccountList.ItemsSource = rows;
        AccountHint.Text = rows.Count == 0
            ? "还没有保存的账号。点「自动读取」或手动填写密钥后保存。"
            : "「连接」切换账号；铅笔图标编辑昵称、密钥与数据目录。所有密钥以 DPAPI 加密保存，可长期复用。";
    }

    private async void AccountConnect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AccountRow row }) return;
        KeyStatus.Text = $"正在连接 {row.DisplayName} …";
        try
        {
            var message = await Task.Run(() => AppState.Instance.OpenWeChatData(row.WxId));
            KeyStatus.Text = message;
            RefreshAccounts();
        }
        catch (Exception ex)
        {
            KeyStatus.Text = $"连接失败：{ex.Message}";
        }
    }

    private async void AccountEdit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AccountRow row }) return;
        var state = AppState.Instance;
        var account = state.KeyVault.ListAccounts().FirstOrDefault(a => a.WxId == row.WxId);
        if (account is null) return;

        var nameBox = new TextBox
        {
            Header = "昵称（界面显示用，留空则用联系人库解析）",
            Text = account.NickName ?? "",
            PlaceholderText = "昵称"
        };
        var keyBox = new TextBox
        {
            Header = "dbKey（64 位 hex，留空则不修改）",
            PlaceholderText = "48b985c8…",
            Text = ""
        };
        var pathBox = new TextBox
        {
            Header = "微信数据目录（留空 = 自动定位）",
            Text = account.DataPath ?? "",
            PlaceholderText = @"C:\Users\你\Documents\xwechat_files\账号目录",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var browse = new Button
        {
            Content = "浏览…",
            Height = 32,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        browse.Click += async (_, _) =>
        {
            var picked = await PickFolderAsync();
            if (picked is not null) pathBox.Text = picked;
        };
        var clearPath = new Button
        {
            Content = "清除",
            Height = 32,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        ToolTipService.SetToolTip(clearPath, "清除自定义目录，恢复自动定位");
        clearPath.Click += (_, _) => pathBox.Text = "";
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(pathBox, 0);
        Grid.SetColumn(browse, 1);
        Grid.SetColumn(clearPath, 2);
        pathRow.Children.Add(pathBox);
        pathRow.Children.Add(browse);
        pathRow.Children.Add(clearPath);

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(nameBox);
        panel.Children.Add(keyBox);
        panel.Children.Add(pathRow);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"编辑「{row.DisplayName}」",
            Content = panel,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowSerializedAsync() != ContentDialogResult.Primary) return;

        var newName = nameBox.Text.Trim();
        var newPath = string.IsNullOrWhiteSpace(pathBox.Text) ? null : pathBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(newName)) state.KeyVault.SetNickName(row.WxId, newName);
        var newKey = keyBox.Text.Trim();
        var keyChanged = false;
        if (newKey.Length > 0)
        {
            if (!state.KeyVault.SetDbKey(row.WxId, newKey))
            {
                _ = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "dbKey 格式不对",
                    Content = "需要 64 位十六进制字符串（32 字节）。",
                    CloseButtonText = "知道了"
                }.ShowSerializedAsync();
                return;
            }

            keyChanged = true;
        }

        var pathChanged = !string.Equals(account.DataPath, newPath, StringComparison.OrdinalIgnoreCase);
        state.KeyVault.SetDataPath(row.WxId, newPath);
        if ((pathChanged || keyChanged) && string.Equals(row.WxId, state.Account?.WxId, StringComparison.Ordinal))
            try
            {
                KeyStatus.Text = await Task.Run(() => state.OpenWeChatData(row.WxId));
            }
            catch (Exception ex)
            {
                KeyStatus.Text = $"重新连接失败：{ex.Message}";
            }

        RefreshAccounts();
    }

    private async void AccountDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AccountRow row }) return;
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除账号",
            Content = $"将从保管库移除「{row.DisplayName}」的密钥与目录设置。微信数据本身不受影响，下次使用需重新读取密钥。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirm.ShowSerializedAsync() != ContentDialogResult.Primary) return;
        var state = AppState.Instance;
        state.KeyVault.Delete(row.WxId);
        if (string.Equals(row.WxId, state.Account?.WxId, StringComparison.Ordinal)) state.CloseWeChatData();
        RefreshAccounts();
    }

    /// <summary>手动填写密钥时选择数据目录。</summary>
    private async void BrowseDataPath_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickFolderAsync();
        if (path is not null) ManualDataPath.Text = path;
    }

    /// <summary>选目录（WinUI 3 需要显式绑定窗口句柄）。</summary>
    private async Task<string?> PickFolderAsync()
    {
        var window = App.MainAppWindow;
        if (window is null) return null;
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker,
            WindowNative.GetWindowHandle(window));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private void TabList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // XAML 中首项 IsSelected="True" 会在解析期触发本事件，此时各分区元素尚未创建，
        // 必须判空（否则点开设置页直接闪退）
        if (TabList is null || PaneKeys is null || PaneDraft is null) return;
        if (TabList.SelectedItem is not ListViewItem item) return;
        PaneKeys.Visibility = VisibleIf(item.Tag?.ToString() == "keys");
        PaneModels.Visibility = VisibleIf(item.Tag?.ToString() == "models");
        PaneVoice.Visibility = VisibleIf(item.Tag?.ToString() == "voice");
        PaneDraft.Visibility = VisibleIf(item.Tag?.ToString() == "draft");
        PanePrivacy.Visibility = VisibleIf(item.Tag?.ToString() == "privacy");
        PaneAbout.Visibility = VisibleIf(item.Tag?.ToString() == "about");
    }

    private static Visibility VisibleIf(bool b)
    {
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>重建模型卡片（参考设置页的卡片式布局；状态实查文件）。</summary>
    private void BuildJudgeCards()
    {
        JudgeCards.Children.Clear();
        JudgeCards.RowDefinitions.Clear();
        var models = JudgeModelCatalog.All;
        var columns = _judgeColumns;
        for (var i = 0; i < models.Count; i++)
        {
            var row = i / columns;
            var col = i % columns;
            if (col == 0) JudgeCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = CreateJudgeCard(models[i]);
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            Grid.SetColumnSpan(card, columns == 1 ? 2 : 1);
            JudgeCards.Children.Add(card);
        }

        JudgeTotalUsage.Text = $"本地模型占用：{FormatSize(AppState.Instance.Judge.TotalSize())}";
    }

    /// <summary>窄窗口下两列卡片会互相挤压，按可用宽度切成一列。</summary>
    private void UpdateJudgeColumns(double width)
    {
        var columns = width > 0 && width < 700 ? 1 : 2;
        if (columns == _judgeColumns) return;
        _judgeColumns = columns;
        BuildJudgeCards();
    }

    private Border CreateJudgeCard(JudgeModelSpec spec)
    {
        var state = AppState.Instance;
        var selected = string.Equals(state.Settings.JudgeModelId, spec.Id, StringComparison.Ordinal);
        var (present, total, _) = state.Judge.Status(spec.Id);
        var ready = total > 0 && present == total;
        var active = string.Equals(state.Judge.Current?.ModelId, spec.Id, StringComparison.Ordinal);
        var busy = string.Equals(_judgeBusyModelId, spec.Id, StringComparison.Ordinal);
        _judgeErrors.TryGetValue(spec.Id, out var error);
        var view = JudgeCard.Describe(present, total, active, busy, error, state.Judge.SizeOf(spec.Id));

        var stateText = view.Status switch
        {
            JudgeCardStatus.Failed => "失败：" + Clip(view.Error!, 80),
            JudgeCardStatus.Downloading => "处理中…",
            JudgeCardStatus.Active => "使用中",
            JudgeCardStatus.Ready => "已就绪",
            _ => "未下载"
        };

        var radio = new RadioButton
        {
            GroupName = "judge-model",
            IsChecked = selected,
            Tag = spec.Id,
            VerticalAlignment = VerticalAlignment.Top,
            Width = 32,
            MinWidth = 0,
            Padding = new Thickness(0)
        };
        radio.Checked += (_, _) =>
        {
            if (radio.IsChecked == true) SelectJudgeModel(spec.Id);
        };

        var title = new StackPanel { Spacing = 4 };
        title.Children.Add(new TextBlock
        {
            Text = spec.DisplayName,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var tag in spec.Tags.Take(2))
            tagRow.Children.Add(CreateChip(tag));
        title.Children.Add(tagRow);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(radio);
        Grid.SetColumn(radio, 0);
        header.Children.Add(title);
        Grid.SetColumn(title, 1);

        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(header);
        stack.Children.Add(new TextBlock
        {
            Text = $"约 {FormatSize(spec.ApproxBytes)} · CPU · {stateText}",
            Style = (Style)Resources["JudgeMetaText"]
        });
        stack.Children.Add(new TextBlock
        {
            Text = spec.Description,
            Style = (Style)Resources["JudgeMetaText"],
            FontSize = 13
        });

        var actionText = view.Status switch
        {
            JudgeCardStatus.Downloading => "处理中…",
            JudgeCardStatus.Active => "使用中",
            JudgeCardStatus.Ready => "使用此模型",
            JudgeCardStatus.Failed => "重试下载",
            _ => "下载并使用"
        };
        var actionEnabled = view.CanActivate || view.CanDownload;

        var action = new Button
        {
            Content = actionText,
            Height = 32,
            Tag = spec.Id,
            IsEnabled = actionEnabled,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        action.Click += JudgeCardAction_Click;

        var delete = new Button
        {
            Content = "删除",
            Height = 32,
            Tag = spec.Id,
            IsEnabled = view.CanDelete,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        delete.Click += JudgeDelete_Click;

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(action);
        buttons.Children.Add(delete);
        stack.Children.Add(buttons);

        return new Border
        {
            Style = (Style)Resources[selected ? "JudgeCardSelected" : "JudgeCard"],
            Child = stack
        };
    }

    private Border CreateChip(string text)
    {
        return new Border
        {
            Style = (Style)Resources["JudgeChip"],
            Child = new TextBlock { Text = text, FontSize = 11 }
        };
    }

    private void SelectJudgeModel(string id)
    {
        if (_loadingSettings) return;
        var settings = AppState.Instance.Settings;
        if (string.Equals(settings.JudgeModelId, id, StringComparison.Ordinal)) return;
        settings.JudgeModelId = id;
        AppState.Instance.SaveSettings();
        ShowJudgeStatus();
    }

    /// <summary>当前模型与加载状态（判读在首次请求或「使用此模型」时加载）。</summary>
    private void ShowJudgeStatus()
    {
        var state = AppState.Instance;
        var spec = JudgeModelCatalog.Get(state.Settings.JudgeModelId);
        var (present, total, _) = state.Judge.Status(spec.Id);
        var loaded = state.Judge.Current?.ModelId;
        JudgeModelStatus.Text = string.Equals(loaded, spec.Id, StringComparison.Ordinal)
            ? $"当前模型：{spec.DisplayName}（已加载）"
            : present == total && total > 0
                ? $"当前模型：{spec.DisplayName}（已就绪，判读时加载）"
                : $"当前模型：{spec.DisplayName}（未下载完整 {present}/{total}）";
    }

    private void Mirror_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var settings = AppState.Instance.Settings;
        settings.ModelMirror = MirrorHf.IsChecked == true ? "hf-mirror" : "official";
        AppState.Instance.SaveSettings();
    }

    private void JudgeGpu_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        AppState.Instance.Settings.JudgeUseGpu = JudgeGpuSwitch.IsOn;
        AppState.Instance.SaveSettings();
    }

    private void JudgeThreads_Changed(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loadingSettings || double.IsNaN(args.NewValue)) return;
        AppState.Instance.Settings.JudgeThreads = (int)args.NewValue;
        AppState.Instance.SaveSettings();
    }

    // —— 密钥 ——

    private async void AutoRead_Click(object sender, RoutedEventArgs e)
    {
        AutoReadButton.IsEnabled = false;
        KeyStatus.Text = "正在扫描微信进程内存（几秒到十几秒）…";
        try
        {
            var accounts = await AppState.Instance.ReadKeysAsync();
            if (accounts.Count == 0)
            {
                KeyStatus.Text = "❌ 未读取到密钥：请确认微信（Weixin.exe）已运行并登录，或手动在下方输入。";
                return;
            }

            var first = accounts[0];
            ManualWxId.Text = first.WxId;
            ManualDbKey.Text = first.DbKey;
            ManualDataPath.Text = first.DataPath ?? "";
            KeyStatus.Text = "✅ 已读取并保存：" +
                             string.Join("；", accounts.Select(a => $"{a.WxId}（{a.NickName}）")) +
                             $"——已回填到输入框（{first.WxId}）。";
        }
        catch (Exception ex)
        {
            KeyStatus.Text = "❌ 密钥读取失败：" + ex.Message +
                             "（可在下方手动输入 wxid 与 dbKey 保存，不影响使用）";
        }
        finally
        {
            AutoReadButton.IsEnabled = true;
        }
    }

    private async void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (!Elevation.TryRestartElevated())
        {
            KeyStatus.Text = "❌ 已取消管理员权限请求。仍可在下方手动输入 wxid 与 dbKey。";
            return;
        }

        if (Application.Current is App app) await app.ShutdownAsync();
    }

    private void ManualSave_Click(object sender, RoutedEventArgs e)
    {
        var wxId = ManualWxId.Text.Trim();
        var dbKey = ManualDbKey.Text.Trim();
        if (wxId.Length == 0 || dbKey.Length != 64 || !dbKey.All(Uri.IsHexDigit))
        {
            KeyStatus.Text = "wxid 不能为空，dbKey 必须是 64 位 hex。";
            return;
        }

        AppState.Instance.KeyVault.SaveManual(wxId, dbKey,
            string.IsNullOrWhiteSpace(ManualDataPath.Text) ? null : ManualDataPath.Text.Trim());
        KeyStatus.Text = $"已保存 {wxId} 的手动密钥。";
    }

    // —— 本地判读模型 ——

    private async void JudgeCardAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var (present, total, _) = AppState.Instance.Judge.Status(id);
        if (present < total && !await DownloadJudgeAsync(id)) return;
        await SwitchJudgeAsync(id);
    }

    private async Task<bool> DownloadJudgeAsync(string id)
    {
        if (_judgeDownloadCts is not null) return false;
        var spec = JudgeModelCatalog.Get(id);
        _judgeBusyModelId = id;
        _judgeErrors.Remove(id);
        BuildJudgeCards();
        JudgeModelStatus.Text = $"正在下载「{spec.DisplayName}」（约 {FormatSize(spec.ApproxBytes)}）…";
        CancelJudgeButton.IsEnabled = true;
        _judgeDownloadCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (p.Percent is { } pct) JudgeProgress.Value = pct;
                JudgeModelStatus.Text = $"{p.FileName}: {p.BytesReceived / 1024 / 1024}MB" +
                                        (p.TotalBytes is { } t ? $" / {t / 1024 / 1024}MB" : "") +
                                        (p.SpeedBytesPerSecond is { } sp && sp > 0 ? $"（{FormatSize(sp)}/s）" : "");
            });
            await AppState.Instance.Judge.DownloadAsync(id, progress, _judgeDownloadCts.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            JudgeModelStatus.Text = "已取消。";
            return false;
        }
        catch (Exception ex)
        {
            _judgeErrors[id] = ex.Message;
            ShowJudgeInfo(InfoBarSeverity.Error, $"「{spec.DisplayName}」下载失败：{ex.Message}");
            return false;
        }
        finally
        {
            CancelJudgeButton.IsEnabled = false;
            _judgeDownloadCts.Dispose();
            _judgeDownloadCts = null;
            _judgeBusyModelId = null;
            BuildJudgeCards();
        }
    }

    private async Task SwitchJudgeAsync(string id)
    {
        var spec = JudgeModelCatalog.Get(id);
        _judgeBusyModelId = id;
        _judgeErrors.Remove(id);
        BuildJudgeCards();
        JudgeModelStatus.Text = $"正在加载「{spec.DisplayName}」…";
        try
        {
            await AppState.Instance.Judge.SwitchToAsync(id);
            AppState.Instance.SaveSettings();
            ShowJudgeInfo(InfoBarSeverity.Success, $"已切换到「{spec.DisplayName}」。");
        }
        catch (Exception ex)
        {
            _judgeErrors[id] = ex.Message;
            ShowJudgeInfo(InfoBarSeverity.Error, $"「{spec.DisplayName}」切换失败：{ex.Message}");
        }
        finally
        {
            _judgeBusyModelId = null;
            BuildJudgeCards();
            ShowJudgeStatus();
        }
    }

    private async void JudgeDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }) return;
        var spec = JudgeModelCatalog.Get(id);
        var size = AppState.Instance.Judge.SizeOf(id);
        if (size <= 0) return;

        var active = string.Equals(AppState.Instance.Judge.Current?.ModelId, id, StringComparison.Ordinal);
        var dialog = new ContentDialog
        {
            Title = "删除模型",
            Content = $"将删除「{spec.DisplayName}」的本地文件（{FormatSize(size)}）" +
                      (active ? "，并卸载当前模型。" : "。"),
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        if (await dialog.ShowSerializedAsync() != ContentDialogResult.Primary) return;

        _judgeBusyModelId = id;
        _judgeErrors.Remove(id);
        BuildJudgeCards();
        try
        {
            await AppState.Instance.Judge.DeleteAsync(id);
            AppState.Instance.SaveSettings();
            ShowJudgeInfo(InfoBarSeverity.Success, $"已删除「{spec.DisplayName}」。");
        }
        catch (Exception ex)
        {
            _judgeErrors[id] = ex.Message;
            ShowJudgeInfo(InfoBarSeverity.Error, $"「{spec.DisplayName}」删除失败：{ex.Message}");
        }
        finally
        {
            _judgeBusyModelId = null;
            BuildJudgeCards();
            ShowJudgeStatus();
        }
    }

    private void RefreshJudgeUsage_Click(object sender, RoutedEventArgs e)
    {
        BuildJudgeCards();
        ShowJudgeStatus();
    }

    private void ShowJudgeInfo(InfoBarSeverity severity, string message)
    {
        JudgeInfoBar.Severity = severity;
        JudgeInfoBar.Message = message;
        JudgeInfoBar.IsOpen = true;
    }

    private static string Clip(string text, int max)
    {
        return text.Length <= max ? text : text[..max] + "…";
    }

    private void CancelJudge_Click(object sender, RoutedEventArgs e)
    {
        _judgeDownloadCts?.Cancel();
    }

    private async void OpenVoiceModelDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.GetDirectoryName(AppState.Instance.Transcriber.ModelFiles.ModelPath)!;
        Directory.CreateDirectory(dir);
        await Launcher.LaunchFolderPathAsync(dir);
    }

    private static string FormatSize(double bytes)
    {
        return bytes switch
        {
            >= 1024 * 1024 * 1024 => $"{bytes / 1024 / 1024 / 1024:0.0}GB",
            >= 1024 * 1024 => $"{bytes / 1024 / 1024:0.0}MB",
            >= 1024 => $"{bytes / 1024:0}KB",
            _ => $"{bytes:0}B"
        };
    }

    private async void DownloadVoice_Click(object sender, RoutedEventArgs e)
    {
        DownloadVoiceButton.IsEnabled = false;
        _voiceDownloadCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<DownloadProgress>(p =>
            {
                if (p.Percent is { } pct) VoiceProgress.Value = pct;
                VoiceModelStatus.Text = $"{p.FileName}: {p.BytesReceived / 1024 / 1024}MB" +
                                        (p.SpeedBytesPerSecond is { } sp && sp > 0 ? $"（{FormatSize(sp)}/s）" : "");
            });
            await AppState.Instance.Transcriber.DownloadModelAsync(_voiceDownloadCts.Token, progress);
            VoiceModelStatus.Text = $"模型已就绪：{AppState.Instance.Transcriber.ModelFiles.ModelPath}";
        }
        catch (OperationCanceledException)
        {
            VoiceModelStatus.Text = "已取消。";
        }
        catch (Exception ex)
        {
            VoiceModelStatus.Text = $"下载失败：{ex.Message}";
        }
        finally
        {
            DownloadVoiceButton.IsEnabled = true;
        }
    }

    // —— 隐私与写回 ——

    private async void RestoreAll_Click(object sender, RoutedEventArgs e)
    {
        var state = AppState.Instance;
        if (state.WriteBack is not { } writeBack)
        {
            WriteBackListText.Text = "请先在「会话与监听」页打开微信数据。";
            return;
        }

        var committed = state.Ledger.ListByState(WriteState.Committed);
        if (committed.Count == 0)
        {
            WriteBackListText.Text = "当前没有生效中的写回。";
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "还原到修改前",
            Content = $"将按台账把 {committed.Count} 条被改写的消息逐条还原成原文（行级 SQL，" +
                      "不覆盖文件、不丢弃之后收到的新消息）。是否继续？",
            PrimaryButtonText = "还原",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirm.ShowSerializedAsync() != ContentDialogResult.Primary) return;
        try
        {
            var results = writeBack.RestoreAll();
            var ok = results.Count(r => r.Error is null);
            var failed = results.Where(r => r.Error is not null).ToList();
            WriteBackListText.Text = failed.Count == 0
                ? $"已还原 {ok} 条写回，微信库回到本应用修改之前。"
                : $"已还原 {ok} 条；{failed.Count} 条失败（台账保留，可稍后重试）：\n" +
                  string.Join("\n", failed.Select(f =>
                      $"· {AppState.Instance.SessionName(f.Entry.SessionId)}：{f.Error}"));
        }
        catch (Exception ex)
        {
            WriteBackListText.Text = $"还原失败：{ex.Message}";
        }
    }

    // —— 保存 ——

    /// <summary>设置即时生效：开关改完即存，文本框在失焦时存。</summary>
    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        PersistSettings();
        if (ReferenceEquals(sender, VoiceModelDirBox)) VoiceDirHint.Visibility = Visibility.Visible;
    }

    private void PersistSettings()
    {
        var state = AppState.Instance;
        var s = state.Settings;
        var autoWriteChanged = s.AutoWriteEnabled != WriteBackSwitch.IsOn;
        var corrected = string.IsNullOrWhiteSpace(DraftEndpointBox.Text)
                        || string.IsNullOrWhiteSpace(DraftModelBox.Text)
                        || string.IsNullOrWhiteSpace(DraftApiKeyEnvBox.Text);
        s.VoiceEnabled = VoiceSwitch.IsOn;
        s.VoiceModelDir = VoiceModelDirBox.Text.Trim();
        s.AutoWriteEnabled = WriteBackSwitch.IsOn;
        s.DraftEnabled = DraftSwitch.IsOn;
        s.DraftEndpoint = string.IsNullOrWhiteSpace(DraftEndpointBox.Text)
            ? "https://api.deepseek.com/chat/completions"
            : DraftEndpointBox.Text.Trim();
        s.DraftModel = string.IsNullOrWhiteSpace(DraftModelBox.Text) ? "deepseek-chat" : DraftModelBox.Text.Trim();
        s.DraftApiKeyEnv = string.IsNullOrWhiteSpace(DraftApiKeyEnvBox.Text) ? "LLM_API_KEY" : DraftApiKeyEnvBox.Text.Trim();
        state.SaveSettings();
        AutoSaveHint.Text = corrected
            ? "已保存；空值已恢复为默认"
            : $"已自动保存 {DateTimeOffset.Now:HH:mm:ss}";

        // 写回开关影响监听循环的落库分支，改完立即重启监听使其生效。
        if (autoWriteChanged && state.Account is not null) state.RestartMonitor();
    }

    private void DraftApiKeyEnvBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateDraftKeyHint();

    /// <summary>只提示密钥是否存在；密钥本身不落盘，避免在设置文件里存明文。</summary>
    private void UpdateDraftKeyHint()
    {
        if (DraftKeyHint is null) return;
        var name = DraftApiKeyEnvBox.Text.Trim();
        if (name.Length == 0)
        {
            DraftKeyHint.Text = "未填写环境变量名，起草会失败。";
            DraftKeyHint.Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
            return;
        }

        var present = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name));
        DraftKeyHint.Text = present
            ? $"已检测到环境变量 {name}；密钥只从环境变量读取，不写入设置文件。"
            : $"未检测到环境变量 {name}；先设置该环境变量，否则起草会失败。";
        DraftKeyHint.Foreground = (Brush)Application.Current.Resources[
            present ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush"];
    }

    /// <summary>账号行：头像 + 昵称（不显示 wxid）+ 数据目录 + 连接/目录/删除。</summary>
    private sealed class AccountRow
    {
        private static readonly SolidColorBrush[] Palette =
        [
            new(Color.FromArgb(255, 79, 107, 237)),
            new(Color.FromArgb(255, 47, 163, 107)),
            new(Color.FromArgb(255, 194, 65, 12)),
            new(Color.FromArgb(255, 124, 58, 237))
        ];

        public AccountRow(string wxId, string name, string path, bool isCurrent, string? avatarPath)
        {
            WxId = wxId;
            DisplayName = name;
            DataPath = path;
            IsCurrent = isCurrent;
            AvatarBrush = Palette[(wxId.GetHashCode() & int.MaxValue) % Palette.Length];
            if (avatarPath is not null && File.Exists(avatarPath)) AvatarImage = new BitmapImage(new Uri(avatarPath));
        }

        public string WxId { get; }

        public string DisplayName { get; }

        public string DataPath { get; }

        public bool IsCurrent { get; }

        public Brush AvatarBrush { get; }

        public ImageSource? AvatarImage { get; }

        public Visibility AvatarVisibility => AvatarImage is null ? Visibility.Collapsed : Visibility.Visible;

        public Visibility InitialVisibility => AvatarImage is null ? Visibility.Visible : Visibility.Collapsed;

        public string Initial => DisplayName.Length > 0 ? DisplayName[..1] : "?";

        public string Subtitle => IsCurrent ? $"已连接 · {MaskedPath}" : MaskedPath;

        /// <summary>路径里含 wxid，展示时打码（本软件界面不展示 wxid）。</summary>
        private string MaskedPath =>
            Regex.Replace(
                DataPath, @"wxid_[^\\/]+", "wxid_***", RegexOptions.IgnoreCase);

        public string ActionLabel => IsCurrent ? "已连接" : "连接";

        public bool CanConnect => !IsCurrent;
    }
}
