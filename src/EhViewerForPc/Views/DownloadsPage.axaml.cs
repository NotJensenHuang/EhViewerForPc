using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Views;

public partial class DownloadsPage : UserControl
{
    private QueueRow? _dragged;

    private void OnQueueKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not DownloadsViewModel vm) return;
        vm.ApplyQueueQueryCommand.Execute(null);
        e.Handled = true;
    }

    private void OnDragStart(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: QueueRow row } handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        _dragged = row;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnDragEnd(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragged is not { } row) return;
        e.Pointer.Capture(null);
        if (DataContext is DownloadsViewModel vm && this.InputHitTest(e.GetPosition(this)) is Avalonia.Visual hit &&
            hit.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.DataContext is QueueRow)?.DataContext is QueueRow target)
            vm.MoveTo(row, target);
    }

    private void OnDragLost(object? sender, PointerCaptureLostEventArgs e) => _dragged = null;
    public DownloadsPage()
    {
        InitializeComponent();
    }
    private void OnBrowse(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.Shell?.Navigate("online");
    private void OnSettings(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as MainWindow)?.Shell?.Navigate("settings");
    private void OnArchive(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DownloadsViewModel vm && sender is Button { Tag: ArchiveViewModel session }) vm.ShowArchiveCommand.Execute(session);
    }
}
