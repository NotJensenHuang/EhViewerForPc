using EhViewerForPc.Core.Models;
using EhViewerForPc.Core.Online;
using Microsoft.Data.Sqlite;

namespace EhViewerForPc.Core.Tests;

public sealed class MobileBackupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("eh-mobile-backup-");
    private string FileName => Path.Combine(_root.FullName, "backup.db");
    public void Dispose() => _root.Delete(true);

    [Fact]
    public void AndroidModesAndNamespaceValuesAreDistinctFromQualifiedTags()
    {
        var data = new MobileBackup();
        data.Filters.Add(new FilterRule { Text = "artist:alice" });
        data.Filters.Add(new FilterRule { Text = "artist:" });
        data.Filters.Add(new FilterRule { Text = "local-only", Include = true });
        data.Tags[1] = ["group:test", "female:f1", "female:f2"];
        data.Write(FileName, default);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = FileName, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT TEXT FROM FILTER WHERE MODE=3";
            Assert.Equal("artist", command.ExecuteScalar());
            command.CommandText = "SELECT TEXT FROM FILTER WHERE MODE=2";
            Assert.Equal("artist:alice", command.ExecuteScalar());
            command.CommandText = "SELECT FEMALE FROM Gallery_Tags WHERE GID=1";
            Assert.Equal("f1,f2", command.ExecuteScalar());
        }
        var restored = MobileBackup.Read(FileName, default);
        Assert.Equal(["artist:alice", "artist:"], restored.Filters.Select(f => f.Text));
        Assert.Equal(data.Tags[1].Order(), restored.Tags[1].Order());
    }

    [Fact]
    public void CancellationAndExistingDestinationDoNotLeaveTemporaryFiles()
    {
        var data = new MobileBackup();
        data.Labels.Add("one");
        Assert.Throws<OperationCanceledException>(() => data.Write(FileName, new CancellationToken(true)));
        Assert.Empty(_root.EnumerateFileSystemInfos());
        File.WriteAllText(FileName, "keep");
        Assert.Throws<IOException>(() => data.Write(FileName, default));
        Assert.Equal("keep", File.ReadAllText(FileName));
        Assert.Single(_root.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../outside")]
    [InlineData(@"..\other")]
    [InlineData("C:unsafe")]
    [InlineData("CON.txt")]
    [InlineData("COM1")]
    [InlineData("1-trailing.")]
    public void IncomingPathsAreNeverAbsoluteRelativeOrDeviceNames(string name) =>
        Assert.False(MobileBackup.IsDirectoryName(name));
}
