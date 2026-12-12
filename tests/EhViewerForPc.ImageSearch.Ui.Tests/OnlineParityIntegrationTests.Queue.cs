using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    [AvaloniaFact]
    public async Task QueueSelectionTracksFilterAndConfirmsOnlyMatchingTasks()
    {
        using var fixture = new Fixture();
        var services = fixture.Services;
        services.Settings.Download.DefaultLabel = "旧";
        using var shell = new ShellViewModel(services);
        var queue = shell.Downloads;
        var first = services.Downloads.Enqueue(new EhGalleryDetails { Gid = 12, Title = "abc", Token = "abcdef0123" }, "旧", false);
        var other = services.Downloads.Enqueue(new EhGalleryDetails { Gid = 13, Title = "def", Token = "fbcdef0123" }, "其他", false);
        string path = first.FolderPath;
        queue.ToggleManagementCommand.Execute(null);
        queue.QueueSort = 1;
        Assert.Same(first, queue.VisibleQueue[0].Task);
        queue.QueueState = 1;
        queue.QueueQuery = "abc";
        queue.ApplyQueueQueryCommand.Execute(null);
        Assert.Same(first, Assert.Single(queue.VisibleQueue).Task);
        queue.FilterLabel = "旧";
        queue.NewLabel = "新";
        await queue.EditQueueCommand.ExecuteAsync("Rename");
        Assert.Equal("新", shell.Settings.DefaultDownloadLabel);
        Assert.Equal("新", first.Label);
        Assert.Equal(path, first.FolderPath);
        queue.SelectQueueCommand.Execute(null);
        await queue.EditQueueCommand.ExecuteAsync("Remove");
        Assert.True(queue.ConfirmingQueue);
        queue.CancelQueueCommand.Execute(null);
        Assert.Equal(2, services.Downloads.Tasks.Count);
        await queue.EditQueueCommand.ExecuteAsync("Remove");
        await queue.ConfirmQueueCommand.ExecuteAsync(null);
        Assert.Same(other, Assert.Single(services.Downloads.Tasks));
        Assert.Empty(queue.VisibleQueue);
    }
}
