using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using EhViewerForPc.ViewModels;
using FluentAvalonia.UI.Controls;

namespace EhViewerForPc.Controls;

public partial class GalleryDetailsView : UserControl
{
    public static readonly StyledProperty<GalleryDetailsViewModel?> DetailsProperty = AvaloniaProperty.Register<GalleryDetailsView, GalleryDetailsViewModel?>(nameof(Details));
    public static readonly StyledProperty<Control?> ActionsProperty = AvaloniaProperty.Register<GalleryDetailsView, Control?>(nameof(Actions));
    public static readonly StyledProperty<Control?> SideContentProperty = AvaloniaProperty.Register<GalleryDetailsView, Control?>(nameof(SideContent));
    public static readonly StyledProperty<Control?> ExtraContentProperty = AvaloniaProperty.Register<GalleryDetailsView, Control?>(nameof(ExtraContent));
    public static readonly StyledProperty<Control?> FooterProperty = AvaloniaProperty.Register<GalleryDetailsView, Control?>(nameof(Footer));
    private bool? _narrow;
    private bool _showingCover;
    public GalleryDetailsView()
    {
        InitializeComponent();
        DetailsGrid.SizeChanged += (_, e) => AdaptDetails(e.NewSize.Width < 740);
    }

    private async void OnViewCover(object? sender, RoutedEventArgs e)
    {
        if (_showingCover || Details is not { CanViewCover: true } model || TopLevel.GetTopLevel(this) is not Window window) return;
        _showingCover = true;
        var preview = new ZoomPanView
        {
            Request = model.CoverRequest,
            Height = Math.Clamp(window.ClientSize.Height - 214, 160, 680),
            Width = Math.Clamp(window.ClientSize.Width - 120, 240, 460),
        };
        try
        {
            var dialog = new FAContentDialog
            {
                Title = "画廊封面",
                Content = preview,
                CloseButtonText = "关闭",
            };
            await dialog.ShowAsync(window);
        }
        catch (InvalidOperationException) { model.StatusText = "暂时无法打开封面"; }
        finally
        {
            preview.Request = null;
            _showingCover = false;
        }
    }

    private async void OnCopyField(object? sender, RoutedEventArgs e)
    {
        if (Details is not { } model) return;
        var row = sender switch
        {
            Button { DataContext: GalleryMetadataRow field } => field,
            MenuItem { DataContext: TagChip tag } => new GalleryMetadataRow("标签", tag.Term),
            _ => null,
        };
        if (row == null) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) throw new InvalidOperationException();
            await clipboard.SetTextAsync(row.Value);
            model.StatusText = $"已复制{row.Label}";
        }
        catch (Exception) { model.StatusText = "无法访问剪贴板"; }
    }

    private void AdaptDetails(bool narrow)
    {
        if (_narrow == narrow) return;
        _narrow = narrow;
        CoverFrame.Height = narrow ? 160 : 374;
        CoverPanel.ColumnDefinitions = new ColumnDefinitions(narrow ? "120,*" : "*");
        CoverPanel.RowDefinitions = new RowDefinitions(narrow ? "Auto" : "Auto,Auto");
        CoverPanel.ColumnSpacing = narrow ? 16 : 0;
        Grid.SetRow(SidePanel, narrow ? 0 : 1);
        Grid.SetColumn(SidePanel, narrow ? 1 : 0);
        DetailsColumn.Children.Remove(TagSection);
        DetailsColumn.Children.Insert(narrow ? 0 : 1, TagSection);
    }
    public GalleryDetailsViewModel? Details { get => GetValue(DetailsProperty); set => SetValue(DetailsProperty, value); }
    public Control? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
    public Control? SideContent { get => GetValue(SideContentProperty); set => SetValue(SideContentProperty, value); }
    public Control? ExtraContent { get => GetValue(ExtraContentProperty); set => SetValue(ExtraContentProperty, value); }
    public Control? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }
}
