using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed class SettingsCategoryTests
{
    [AvaloniaTheory]
    [InlineData(1200, false)]
    [InlineData(920, false)]
    [InlineData(740, false)]
    [InlineData(640, false)]
    [InlineData(540, false)]
    [InlineData(1200, true)]
    [InlineData(920, true)]
    [InlineData(740, true)]
    [InlineData(640, true)]
    [InlineData(540, true)]
    public void SelectedCategoryIndicatorFollowsTheItemAtItsBottom(int width, bool light)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        var page = new SettingsPage { DataContext = editor };
        var window = new Window
        {
            Width = width,
            Height = width == 540 ? 420 : 600,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
            Content = page,
        };
        try
        {
            window.Show();
            var categories = page.FindControl<ListBox>("SettingsCategories")!;
            foreach (int index in new[] { 2, 6 })
            {
                categories.SelectedIndex = index;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(index, editor.SelectedCategoryIndex);
                var item = Assert.IsType<ListBoxItem>(categories.ContainerFromIndex(index));
                var indicator = item.GetVisualDescendants().OfType<Rectangle>()
                    .Single(visual => visual.Name == "SelectionIndicator");
                Assert.True(indicator.IsVisible);
                Assert.True(indicator.Bounds.Width > indicator.Bounds.Height);
                Point position = indicator.TranslatePoint(default, item)!.Value;
                double center = position.X + indicator.Bounds.Width / 2;
                Assert.InRange(center - item.Bounds.Width / 2, -1, 1);
                var label = item.GetVisualDescendants().OfType<TextBlock>()
                    .Single(visual => visual.Text == editor.Categories[index]);
                Point labelPosition = label.TranslatePoint(default, item)!.Value;
                Assert.InRange(center - labelPosition.X - label.Bounds.Width / 2, -1, 1);
                Assert.InRange(item.Bounds.Height - position.Y - indicator.Bounds.Height, 0, 4);
            }
        }
        finally { window.Close(); }
    }
}
