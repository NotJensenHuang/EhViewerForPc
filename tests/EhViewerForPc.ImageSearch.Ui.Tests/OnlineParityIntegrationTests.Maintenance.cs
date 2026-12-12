using System.Net;
using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    private sealed class ReleaseTransport : HttpMessageHandler
    {
        internal string Tag = "v9.8.7";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"tag_name\":\"{Tag}\"}}"),
            });
        }
    }

    [AvaloniaFact]
    public async Task MaintenanceHonorsPreferencesAndExportsOnlySummary()
    {
        var network = new ReleaseTransport();
        using var fixture = new Fixture(settings => new EhClient(settings, new HttpClient(network, false)));
        using var vm = new SettingsViewModel(fixture.Services);
        Assert.False(vm.CheckUpdatesAtStartup);
        vm.CheckUpdatesAtStartup = true;
        var notices = new List<string>();
        await vm.CheckStartupVersionAsync(notices.Add);
        Assert.Contains("9.8.7", Assert.Single(notices));
        network.Tag = "v1.1.0";
        await vm.CheckStartupVersionAsync(notices.Add);
        Assert.Single(notices);
        Assert.Contains("最新", vm.UpdateMessage);
        network.Tag = "unknown";
        await vm.CheckVersionCommand.ExecuteAsync(null);
        Assert.Contains("未能", vm.UpdateMessage);
        vm.ClearMemoryCommand.Execute(null);
        int refresh = 0;
        vm.RefreshDownloadPathsRequested += () => refresh++;
        vm.RefreshDownloadPathsCommand.Execute(null);
        Assert.Equal(1, refresh);
        var target = Path.Combine(fixture.Services.Paths.BaseDirectory, "summary.txt");
        fixture.Services.Log.Warn("cookie private-example");
        fixture.Services.Log.RecordCrash(new Exception("private-example"));
        await vm.ExportLogAsync(target);
        var report = await File.ReadAllTextAsync(target);
        Assert.DoesNotContain("private-example", report);
        Assert.Contains("WARN", report);
        Assert.Contains("crash", report);
        await vm.ExportLogAsync(target);
        Assert.Equal(report, await File.ReadAllTextAsync(target));
        Assert.Contains("失败", vm.MaintenanceMessage);
    }
}
