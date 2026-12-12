using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Online;
using EhViewerForPc.Core.Format;
using EhViewerForPc.ImageSearch;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    [AvaloniaFact]
    public async Task LocalImportOpensIndependentReadingSourceAndPreservesPageOrder()
    {
        using var fixture = new Fixture();
        using var shell = new ShellViewModel(fixture.Services);
        string pictures = Path.Combine(fixture.Root, "pictures");
        Directory.CreateDirectory(pictures);
        var first = SyntheticImages.Create(1, 100, 120).EncodePng();
        File.WriteAllBytes(Path.Combine(pictures, "page10.png"), SyntheticImages.Create(2, 100, 120).EncodePng());
        File.WriteAllBytes(Path.Combine(pictures, "page2.png"), first);
        var queue = shell.Downloads;
        DownloadReadRequest? opened = null;
        queue.ReadRequested += (_, request) => opened = request;
        await queue.ImportComicAsync(pictures);
        Assert.NotNull(opened);
        Assert.Equal(2, opened.Info.PageCount);
        Assert.Equal("dir@" + StableIdFactory.PathHash(opened.Info.FolderPath), opened.Info.WorkId);
        Assert.Equal(first, File.ReadAllBytes(Path.Combine(opened.Info.FolderPath, "00000001.png")));
        queue.ToggleManagementCommand.Execute(null);
        queue.QueueState = 7;
        Assert.Same(opened.Task, Assert.Single(queue.VisibleQueue).Task);
    }

    [AvaloniaFact]
    public async Task TorrentDoesNotRequestOrOverwriteExistingFile()
    {
        using var fixture = CreateManagementFixture(new());
        var torrent = new TorrentViewModel(fixture.Services, new EhGalleryDetails { Gid = 42, Title = "Test" });
        string file = Path.Combine(fixture.Root, "old.torrent");
        File.WriteAllText(file, "original");
        await torrent.SaveTorrentAsync(new TorrentItemViewModel(new EhTorrent()), file);
        Assert.Equal("original", File.ReadAllText(file));
        Assert.Equal(file, torrent.LastSaved);
        Assert.False(torrent.CanRetry);
    }
}
