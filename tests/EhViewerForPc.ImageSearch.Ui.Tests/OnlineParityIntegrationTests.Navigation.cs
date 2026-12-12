using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;
using EhViewerForPc.Views;
using FluentAvalonia.UI.Controls;
using SkiaSharp;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    [AvaloniaTheory]
    [InlineData(1240, 760, false)]
    [InlineData(920, 700, true)]
    [InlineData(740, 600, false)]
    [InlineData(640, 600, true)]
    [InlineData(540, 420, true)]
    public async Task ClickingNavigationItemsReachesTheRequestedPage(int width, int height, bool background)
    {
        using var transport = new GalleryLinkTransport();
        transport.Release.TrySetResult();
        using var fixture = new Fixture(settings => new EhClient(settings, new HttpClient(transport, false)));
        if (background)
        {
            string file = Path.Combine(fixture.Root, "sidebar.png");
            using var bitmap = new SKBitmap(12, 16);
            bitmap.Erase(SKColors.Coral);
            using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(file, image.ToArray());
            fixture.Services.Settings.SidebarBackground = file;
        }
        using var shell = new ShellViewModel(fixture.Services);
        var window = new MainWindow(shell) { Width = width, Height = height };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            void Click(Point position)
            {
                window.MouseMove(position);
                window.MouseDown(position, MouseButton.Left);
                window.MouseUp(position, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            foreach (string key in new[] { "settings", "history", "downloads", "library", "favorites", "online" })
            {
                if (width < 640 && !window.IsPaneOpenForAudit)
                {
                    var toggle = Assert.Single(window.GetVisualDescendants().OfType<Button>(),
                        b => b.IsEffectivelyVisible && b.Name == "TogglePaneButton");
                    Click(toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value);
                    Assert.True(window.IsPaneOpenForAudit);
                }
                if (width < 640) await Task.Delay(400);
                window.UpdateLayout();
                var item = Assert.Single(window.GetVisualDescendants().OfType<FANavigationViewItem>(),
                    x => x.DataContext is NavItem entry && entry.Key == key && x.IsEffectivelyVisible);
                var position = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
                var hit = window.InputHitTest(position) as Visual;
                Click(position);
                Assert.True(shell.SelectedNav?.Key == key,
                    $"Expected {key}, selected {shell.SelectedNav?.Key}, clicked {position}, hit {hit?.GetType().Name} {(hit as Control)?.Name}, account {window.AccountLineControl.Bounds}");
                Assert.Same(shell.CurrentPage, Assert.IsAssignableFrom<Control>(window.NavigationFrame.Content).DataContext);
                if (width < 640) await Task.Delay(400);
            }
        }
        finally { window.Close(); }
    }
}
