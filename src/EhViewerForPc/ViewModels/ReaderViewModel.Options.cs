using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Services;

namespace EhViewerForPc.ViewModels;

public sealed partial class ReaderViewModel
{
    private AppSettings Preferences => _services.Settings;
    public string[] AnchorChoices { get; } = ["居中", "左上", "右上", "左下", "右下"];
    public int ReaderAnchor
    {
        get => Math.Clamp(Preferences.ReaderAnchor, 0, 4);
        set
        {
            if (value is < 0 or > 4 || ReaderAnchor == value) return;
            Preferences.ReaderAnchor = value;
            SaveReaderOption();
        }
    }
    public int FixedZoomPercent => Preferences.FixedZoomPercent;
    public int AutoTurnSeconds => Math.Clamp(Preferences.AutoTurnSeconds, 2, 120);
    public int PrefetchPages => Math.Clamp(Preferences.PrefetchPages, 0, 8);

    private static readonly int[] FixedZoomValues = [25, 50, 75, 100, 125, 150, 200];
    public string[] FixedZoomChoices { get; } = FixedZoomValues.Select(n => n + "%").ToArray();
    public int FixedZoomIndex
    {
        get => Math.Max(0, Array.IndexOf(FixedZoomValues, FixedZoomPercent));
        set
        {
            if (value < 0 || value >= FixedZoomValues.Length || value == FixedZoomIndex) return;
            Preferences.FixedZoomPercent = FixedZoomValues[value];
            OnPropertyChanged(nameof(FixedZoomPercent));
            SaveReaderOption();
        }
    }

    private static readonly int[] TurnDelayValues = [2, 3, 5, 10, 15, 20, 30, 60, 90, 120];
    public string[] TurnDelayChoices { get; } = TurnDelayValues.Select(n => n + " 秒").ToArray();
    public int TurnDelayIndex
    {
        get => Math.Max(0, Array.IndexOf(TurnDelayValues, AutoTurnSeconds));
        set
        {
            if (value < 0 || value >= TurnDelayValues.Length || value == TurnDelayIndex) return;
            Preferences.AutoTurnSeconds = TurnDelayValues[value];
            OnPropertyChanged(nameof(AutoTurnSeconds));
            SaveReaderOption();
        }
    }

    private static readonly int[] PreloadValues = [0, 1, 2, 3, 5, 8];
    public string[] PreloadChoices { get; } = PreloadValues.Select(n => n + " 页").ToArray();
    public int PreloadIndex
    {
        get => Math.Max(0, Array.IndexOf(PreloadValues, PrefetchPages));
        set
        {
            if (value < 0 || value >= PreloadValues.Length || value == PreloadIndex) return;
            Preferences.PrefetchPages = PreloadValues[value];
            if (IsSingleMode) UpdateCurrentRequests();
            OnPropertyChanged(nameof(PrefetchPages));
            SaveReaderOption();
        }
    }

    public bool ReverseSingleClick
    {
        get => Preferences.ReverseSingleClick;
        set
        {
            if (value == ReverseSingleClick) return;
            Preferences.ReverseSingleClick = value;
            SaveReaderOption();
        }
    }

    public bool KeepReaderAwake
    {
        get => Preferences.KeepReaderAwake;
        set
        {
            if (value == KeepReaderAwake) return;
            Preferences.KeepReaderAwake = value;
            SaveReaderOption();
        }
    }

    public bool ShowReaderClock
    {
        get => Preferences.ShowReaderClock;
        set
        {
            if (value == ShowReaderClock) return;
            Preferences.ShowReaderClock = value;
            SaveReaderOption();
        }
    }

    public bool ShowReaderBattery
    {
        get => Preferences.ShowReaderBattery;
        set
        {
            if (value == ShowReaderBattery) return;
            Preferences.ShowReaderBattery = value;
            SaveReaderOption();
        }
    }

    public bool ShowReaderProgress
    {
        get => Preferences.ShowReaderProgress;
        set
        {
            if (value == ShowReaderProgress) return;
            Preferences.ShowReaderProgress = value;
            SaveReaderOption();
        }
    }

    public bool ReaderGap
    {
        get => Preferences.ReaderGap;
        set
        {
            if (value == ReaderGap) return;
            Preferences.ReaderGap = value;
            foreach (var item in _continuousItems) item.Gap = value ? 12 : 0;
            foreach (var item in _horizontalItems) item.Gap = value ? 12 : 0;
            RecomputeTops();
            RecomputeLefts();
            if (!IsSingleMode && !IsLoadingDimensions) SetIndex(_index, true, _pageOffset, save: false);
            SaveReaderOption();
        }
    }

    private void SaveReaderOption([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        OnPropertyChanged(name);
        _services.TrySaveSettings(out _);
    }

    [ObservableProperty] private bool _autoTurning;
    public string AutoTurnLabel => AutoTurning ? "暂停翻页" : "自动翻页";
    partial void OnAutoTurningChanged(bool value) => OnPropertyChanged(nameof(AutoTurnLabel));

    [RelayCommand]
    private void ToggleAutoTurn()
    {
        if (!_disposed) AutoTurning = !AutoTurning && CanNext;
    }

    internal void TurnIfReady()
    {
        if (!AutoTurning || _disposed || IsLoadingDimensions || IsTranslationOpen) return;
        if (CanNext) Step(1);
        if (!CanNext) AutoTurning = false;
    }

    internal Task PrefetchFurtherAsync(CancellationToken token) =>
        _source is OnlineReaderSource online && IsSingleMode && PrefetchPages > 1
            ? online.PrefetchAsync(_index + 2, PrefetchPages - 1, token)
            : Task.CompletedTask;
}
