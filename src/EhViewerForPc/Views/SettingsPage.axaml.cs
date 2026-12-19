using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Input.Platform;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Views;

public partial class SettingsPage : UserControl
{
    private SettingsViewModel? _hooked;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        AddHandler(LostFocusEvent, OnEditorLostFocus, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnEditorKeyDown, handledEventsToo: true);
        Unloaded += OnUnloaded;
    }

    public event Func<Task>? DownloadDirectoryChanged;

    private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is TextBox or Slider) _hooked?.FlushPendingEdits();
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.Source is TextBox { AcceptsReturn: false }) _hooked?.FlushPendingEdits();
    }

    /// <summary>Raised by the "网页登录" button; the shell owns the login window.</summary>
    public event EventHandler? WebLoginRequested;
    public event EventHandler? MangaTranslationSettingsRequested;

    /// <summary>Raised by "开始扫描"; the shell runs the full library rescan.</summary>
    public event EventHandler? RescanRequested;

    /// <summary>Raised by "取消"; the shell cancels the running scan.</summary>
    public event EventHandler? CancelRescanRequested;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel || ReferenceEquals(viewModel, _hooked)) return;
        Unhook();
        _hooked = viewModel;
        viewModel.RescanRequested += OnViewModelRescan;
        viewModel.CancelRescanRequested += OnViewModelCancelRescan;
        viewModel.RefreshCacheUsage();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_hooked != null)
        {
            _hooked.FlushPendingEdits();
            _hooked.ShowCookieNotice = false;
            _hooked.ConfirmResetQuota = false;
        }
        OldPin.Text = NextPin.Text = RepeatPin.Text = "";
        Unhook();
    }

    private async void OnCopySession(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        string value = vm.ConsumeConfirmedCookie();
        if (value.Length == 0) return;
        try
        {
            await clipboard.SetTextAsync(value);
            vm.AccountMessage = "已复制，请在使用后清除剪贴板及其历史";
        }
        catch (Exception) { vm.AccountMessage = "剪贴板不可用"; }
    }

    private async void OnPickSidebar(object? sender, RoutedEventArgs e)
    {
        if (_hooked == null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
        try
        {
            using var file = (await provider.OpenFilePickerAsync(new() { Title = "选择侧栏背景", FileTypeFilter = [FilePickerFileTypes.ImageAll] })).FirstOrDefault();
            if (file?.TryGetLocalPath() is { } path && _hooked != null) _hooked.SidebarBackground = path;
        }
        catch (Exception error) { if (_hooked != null) _hooked.PrivacyMessage = error.Message; }
    }

    private void OnClearSidebar(object? sender, RoutedEventArgs e)
    {
        if (_hooked != null) _hooked.SidebarBackground = "";
    }

    private async void OnChangePin(object? sender, RoutedEventArgs e) => await ChangePinAsync(false);
    private async void OnRemovePin(object? sender, RoutedEventArgs e) => await ChangePinAsync(true);
    private async Task ChangePinAsync(bool disable)
    {
        if (_hooked == null) return;
        var operation = _hooked.ChangePinAsync(OldPin.Text ?? "", NextPin.Text ?? "", RepeatPin.Text ?? "", disable);
        OldPin.Text = NextPin.Text = RepeatPin.Text = "";
        await operation;
    }

    private void Unhook()
    {
        if (_hooked is null) return;
        _hooked.RescanRequested -= OnViewModelRescan;
        _hooked.CancelRescanRequested -= OnViewModelCancelRescan;
        _hooked = null;
    }

    private void OnViewModelRescan(object? sender, EventArgs e) =>
        RescanRequested?.Invoke(this, EventArgs.Empty);

    private void OnViewModelCancelRescan(object? sender, EventArgs e) =>
        CancelRescanRequested?.Invoke(this, EventArgs.Empty);

    private void OnWebLogin(object? sender, RoutedEventArgs e) =>
        WebLoginRequested?.Invoke(this, EventArgs.Empty);

    private void OnMangaTranslationSettings(object? sender, RoutedEventArgs e) =>
        MangaTranslationSettingsRequested?.Invoke(this, EventArgs.Empty);

    private async void OnReadDatabase(object? sender, RoutedEventArgs e) => await ChooseDatabaseAsync(false);
    private async void OnWriteDatabase(object? sender, RoutedEventArgs e) => await ChooseDatabaseAsync(true);

    private async Task ChooseDatabaseAsync(bool export)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
        try
        {
            var format = new FilePickerFileType("EhViewer 数据库") { Patterns = ["*.db", "*.sqlite"] };
            using var file = export
                ? await provider.SaveFilePickerAsync(new()
                {
                    Title = "导出到新文件", DefaultExtension = "db", FileTypeChoices = [format],
                    SuggestedFileName = $"EhViewer-{DateTime.Now:yyyyMMdd-HHmmss}.db",
                })
                : (await provider.OpenFilePickerAsync(new() { Title = "选择数据库", FileTypeFilter = [format] })).FirstOrDefault();
            if (file?.TryGetLocalPath() is { } path) await vm.TransferDatabaseAsync(path, export);
        }
        catch (Exception) { vm.BackupMessage = "无法选择数据库文件"; }
    }

    private async void OnExportLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } provider) return;
        try
        {
            using var file = await provider.SaveFilePickerAsync(new()
            {
                Title = "导出到新文件",
                SuggestedFileName = $"EhViewer-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExtension = "txt",
            });
            if (file?.TryGetLocalPath() is { } path) await vm.ExportLogAsync(path);
        }
        catch (Exception) { vm.MaintenanceMessage = "无法选择导出位置"; }
    }

    private void OnOpenDataDirectory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel) viewModel.OpenDataDirectory();
    }

    private void OnClearOnlineCache(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel) viewModel.ClearOnlineCache();
    }

    private void OnClearCache(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel viewModel) viewModel.ClearCaches();
    }

    private async void OnChangeDownloadDirectory(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        await viewModel.ChangeDownloadDirectoryAsync(DownloadDirectoryChanged);
    }

    private async void OnPickDownloadRoot(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        string? path = await PickFolderAsync("选择下载根目录");
        if (path is not null) viewModel.SetDownloadRoot(path);
    }

    private async void OnAddSource(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        string? path = await PickFolderAsync("添加 EhViewer 下载目录");
        if (path is not null) viewModel.AddSource(path);
    }

    private void OnOpenSource(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        if (sender is Button { Tag: SourceRowViewModel row }) viewModel.OpenSource(row);
    }

    private void OnRemoveSource(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        if (sender is Button { Tag: SourceRowViewModel row }) viewModel.RemoveSource(row);
    }

    private void OnRemoveFilter(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel) return;
        if (sender is Button { Tag: FilterRuleViewModel row }) viewModel.RemoveFilterCommand.Execute(row);
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top is null) return null;

        IReadOnlyList<IStorageFolder> folders = await top.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
            });

        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }
}
