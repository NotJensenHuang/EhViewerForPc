using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Download;
using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;
using Microsoft.Data.Sqlite;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    [AvaloniaFact]
    public async Task DatabasePreviewMergesOnceAndPreservesExistingProgress()
    {
        using var fixture = new Fixture();
        var services = fixture.Services;
        using var vm = new SettingsViewModel(services);
        var source = Path.Combine(fixture.Root, "import.db");
        var target = Path.Combine(fixture.Root, "output.db");
        var data = new MobileBackup();
        data.Searches.Add(SavedSearchEntry.Create("书签", new EhSearchRequest { Query = "demo" }));
        data.Labels.Add("label");
        data.Tags[10] = ["artist:a", "artist:b", "language:chinese"];
        data.BlockedUsers.Add("example");
        data.Filters.Add(new FilterRule { Text = "tag", Target = FilterTarget.Tag, Enabled = false });
        var item = new MobileGallery(new EhGallerySummary
        {
            Gid = 10, Token = "abcd123456", Title = "test", Category = "Manga", ThumbUrl = "https://invalid.test/a",
        }, 100000, 4, "label", "10-test", true);
        var other = new MobileGallery(new EhGallerySummary { Gid = 11, Token = "other", Title = "other" }, 10, 2);
        data.Downloads.Add(item);
        data.Favorites.Add(item);
        data.History.AddRange([item, other]);
        data.Bookmarks.AddRange([item, other]);
        data.Write(source, default);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT CATEGORY FROM DOWNLOADS";
            Assert.Equal(4L, command.ExecuteScalar());
            command.CommandText = "UPDATE DOWNLOAD_DIRNAME SET DIRNAME='../unsafe'";
            command.ExecuteNonQuery();
        }
        var initial = File.ReadAllBytes(source);
        services.Progress.RecordRead("11", 20, 19, 0, 22, false);
        await vm.TransferDatabaseAsync(source, false);
        Assert.True(vm.PreviewReady, vm.BackupMessage);
        Assert.Empty(services.Downloads.Tasks);
        vm.DiscardBackupCommand.Execute(null);
        Assert.Empty(services.Settings.SavedSearches);
        for (int i = 0; i < 2; i++)
        {
            await vm.TransferDatabaseAsync(source, false);
            await vm.MergeBackupCommand.ExecuteAsync(null);
            Assert.False(vm.PreviewReady, vm.BackupMessage);
            Assert.Equal(5, services.Progress.Get("10")?.PageNumber);
            Assert.Equal(20, services.Progress.Get("11")?.PageNumber);
            Assert.True(services.Progress.Favorite("10"));
            Assert.Equal("", services.Works.Get("10")!.ThumbnailUrl);
            Assert.Single(services.Settings.SavedSearches);
            Assert.False(Assert.Single(services.Settings.Online.Filters).Enabled);
            Assert.Contains("example", services.Settings.Online.BlockedCommentUsers);
            var task = Assert.Single(services.Downloads.Tasks);
            Assert.Equal(DownloadState.Paused, task.State);
            Assert.Equal("label", task.Label);
            Assert.Equal(services.Downloads.RootPath, Path.GetDirectoryName(task.FolderPath));
            Assert.False(Directory.Exists(task.FolderPath));
        }
        Assert.Equal(initial, File.ReadAllBytes(source));
        await vm.TransferDatabaseAsync(source, true);
        Assert.Equal(initial, File.ReadAllBytes(source));
        await vm.TransferDatabaseAsync(target, true);
        var actual = MobileBackup.Read(target, default);
        Assert.Single(actual.Favorites);
        Assert.Equal("Manga", Assert.Single(actual.Downloads).Gallery.Category);
        Assert.Equal(2, actual.Bookmarks.Count);
        Assert.Equal(2, actual.History.Count);
        Assert.Single(actual.Searches);
        Assert.Single(actual.Filters);
        Assert.Contains("label", actual.Labels);
        Assert.Single(actual.BlockedUsers);
        Assert.Equal(data.Tags[10], actual.Tags[10]);
    }
}
