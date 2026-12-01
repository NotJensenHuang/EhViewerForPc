using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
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
    public void TabStripKeepsEveryCategoryReachableAndSynchronizesSelection(int width, bool light)
    {
        using var fixture = new ReaderRetryIntegrationTests.Fixture();
        using var editor = new SettingsViewModel(fixture.Services);
        editor.SelectedCategoryIndex = 4;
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
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var categories = page.FindControl<TabStrip>("SettingsCategories")!;
            Assert.IsType<WrapPanel>(categories.ItemsPanelRoot);
            Assert.Equal(editor.Categories.Length, categories.Items.Count);
            Assert.Equal(4, categories.SelectedIndex);

            for (int index = 0; index < editor.Categories.Length; index++)
            {
                var item = Assert.IsType<TabStripItem>(categories.ContainerFromIndex(index));
                Assert.Equal(editor.Categories[index], item.Content);
                Assert.Equal(13, item.FontSize);
                Assert.True(item.IsEffectivelyVisible);
                Point position = item.TranslatePoint(default, categories)!.Value;
                Assert.InRange(position.X, 0, categories.Bounds.Width - item.Bounds.Width + 0.5);
                Assert.InRange(position.Y, 0, categories.Bounds.Height - item.Bounds.Height + 0.5);

                Point center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(index, editor.SelectedCategoryIndex);
                Assert.True(item.IsSelected);
                var indicator = item.GetVisualDescendants().OfType<Rectangle>()
                    .Single(visual => visual.Name == "PART_SelectedPipe");
                Assert.True(indicator.IsVisible);
                Assert.True(indicator.Bounds.Width > indicator.Bounds.Height);
                Point indicatorPosition = indicator.TranslatePoint(default, item)!.Value;
                Assert.InRange(item.Bounds.Height - indicatorPosition.Y - indicator.Bounds.Height, 0, 4);
            }

            editor.SelectedCategoryIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, categories.SelectedIndex);
        }
        finally { window.Close(); }
    }
}
