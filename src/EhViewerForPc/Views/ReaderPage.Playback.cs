using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Views;

public partial class ReaderPage
{
    private readonly DispatcherTimer _turnTimer = new();
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private Window? _playbackWindow;
    private bool _keepingAwake;
    private CancellationTokenSource? _prefetch;

    private void StartPlayback()
    {
        if (_disposed || _playbackWindow != null) return;
        _playbackWindow = TopLevel.GetTopLevel(this) as Window;
        if (_playbackWindow == null) return;
        _playbackWindow.Activated += OnPlaybackActivation;
        _playbackWindow.Deactivated += OnPlaybackActivation;
        _turnTimer.Tick += OnTurnTick;
        _statusTimer.Tick += OnStatusTick;
        _viewModel.PropertyChanged += OnPlaybackChanged;
        SingleView.ConfigurePosition(_viewModel.ReaderAnchor, _viewModel.FixedZoomPercent);
        UpdatePlayback();
    }

    private void StopPlayback()
    {
        if (_playbackWindow == null) return;
        _playbackWindow.Activated -= OnPlaybackActivation;
        _playbackWindow.Deactivated -= OnPlaybackActivation;
        _playbackWindow = null;
        _viewModel.PropertyChanged -= OnPlaybackChanged;
        _turnTimer.Stop();
        _statusTimer.Stop();
        _turnTimer.Tick -= OnTurnTick;
        _statusTimer.Tick -= OnStatusTick;
        _viewModel.AutoTurning = false;
        _prefetch?.Cancel();
        SetAwake(false);
    }

    private void OnPlaybackActivation(object? sender, EventArgs e) => UpdatePlayback();

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ReaderViewModel.ReaderAnchor):
            case nameof(ReaderViewModel.FixedZoomPercent):
                SingleView.ConfigurePosition(_viewModel.ReaderAnchor, _viewModel.FixedZoomPercent);
                return;
            case nameof(ReaderViewModel.Mode):
            case nameof(ReaderViewModel.CurrentPageNumber):
            case nameof(ReaderViewModel.PrefetchPages):
                RestartPrefetch();
                RestartTurn();
                return;
            case nameof(ReaderViewModel.AutoTurning):
            case nameof(ReaderViewModel.AutoTurnSeconds):
                RestartTurn();
                return;
            case nameof(ReaderViewModel.KeepReaderAwake):
            case nameof(ReaderViewModel.ShowReaderBattery):
            case nameof(ReaderViewModel.ShowReaderClock):
                UpdateStatus();
                return;
        }
    }

    private void UpdatePlayback()
    {
        RestartTurn();
        RestartPrefetch();
        UpdateStatus();
    }

    private bool Reading => _loaded && !_disposed && _playbackWindow?.IsActive == true;

    private void RestartTurn()
    {
        _turnTimer.Stop();
        if (!Reading || !_viewModel.AutoTurning) return;
        _turnTimer.Interval = TimeSpan.FromSeconds(_viewModel.AutoTurnSeconds);
        _turnTimer.Start();
    }

    private void OnTurnTick(object? sender, EventArgs e)
    {
        if (!Reading || _imageActionRunning || _viewModel.IsSingleMode && (!SingleView.HasImage || SingleView.IsLoading)) return;
        _viewModel.TurnIfReady();
    }

    private void RestartPrefetch()
    {
        _prefetch?.Cancel();
        if (!Reading || !_viewModel.IsSingleMode || _viewModel.PrefetchPages < 2) return;
        _prefetch = new();
        _ = PrefetchAsync(_prefetch);
    }

    private async Task PrefetchAsync(CancellationTokenSource stop)
    {
        try
        {
            await Task.Delay(650, stop.Token);
            if (Reading && !stop.IsCancellationRequested) await _viewModel.PrefetchFurtherAsync(stop.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!_disposed && !stop.IsCancellationRequested) _viewModel.Services.Log.Warn("预读失败", e);
        }
        finally
        {
            if (_prefetch == stop) _prefetch = null;
            stop.Dispose();
        }
    }

    private void OnStatusTick(object? sender, EventArgs e) => RefreshStatusText();

    private void UpdateStatus()
    {
        SetAwake(Reading && _viewModel.KeepReaderAwake);
        _statusTimer.Stop();
        RefreshStatusText();
        if (Reading && (_viewModel.ShowReaderBattery || _viewModel.ShowReaderClock)) _statusTimer.Start();
    }

    private void RefreshStatusText()
    {
        string text = _viewModel.ShowReaderClock ? DateTime.Now.ToString("HH:mm") : "";
        if (_viewModel.ShowReaderBattery && OperatingSystem.IsWindows() && GetSystemPowerStatus(out var power) != 0)
        {
            string battery = power.Percent <= 100 && (power.Flags & 128) == 0 ? $"电量 {power.Percent}%" :
                power.AcLine == 1 ? "外接电源" : "电量未知";
            text = text.Length == 0 ? battery : text + " · " + battery;
        }
        ReadingStatus.Text = text;
        StatusPanel.IsVisible = text.Length > 0;
    }

    private void SetAwake(bool enabled)
    {
        if (!OperatingSystem.IsWindows() || enabled == _keepingAwake) return;
        // 必须在提出请求的 UI 线程撤销持续显示请求。
        const uint continuous = 0x80000000, display = 2;
        if (SetThreadExecutionState(enabled ? continuous | display : continuous) != 0) _keepingAwake = enabled;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, Flags, Percent, EnergySaver;
        public uint Life, FullLife;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetSystemPowerStatus(out PowerStatus status);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
