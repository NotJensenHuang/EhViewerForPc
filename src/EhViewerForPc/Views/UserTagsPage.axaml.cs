using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Views;

public partial class UserTagsPage : DocumentPage
{
    public UserTagsPage() => InitializeComponent();

    public UserTagsPage(UserTagsViewModel viewModel, bool initializeOnLoad = true) : this()
    {
        DataContext = viewModel;
        if (initializeOnLoad) Loaded += OnFirstLoad;
    }

    private async void OnFirstLoad(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        Loaded -= OnFirstLoad;
        if (DataContext is UserTagsViewModel vm) await vm.RefreshCommand.ExecuteAsync(null);
    }

    public override void Dispose()
    {
        if (DataContext is UserTagsViewModel vm) vm.Dispose();
    }
}
