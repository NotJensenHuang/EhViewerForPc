using System.Net;
using Avalonia.Headless.XUnit;
using EhViewerForPc.Core.Online;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.ImageSearch.Ui.Tests;

public sealed partial class OnlineParityIntegrationTests
{
    private sealed class QuotaTransport : HttpMessageHandler
    {
        internal int Cost = 1200;
        internal List<string> Posts { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("/home.php", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Post) Posts.Add(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"""
                    <h2>Image Limits</h2><p>201 / 5,000</p><p>Reset Cost: <strong>{Cost}</strong> GP</p>
                    <input name='reset_imagelimit' type='submit' value='Reset Limit'>
                    """)
            };
        }
    }

    [AvaloniaFact]
    public async Task ResetChecksConfirmationMemberAndPriceAndDoesNotRepeat()
    {
        var network = new QuotaTransport();
        using var fixture = new Fixture(settings =>
        {
            settings.Account.Cookies["ipb_member_id"] = "42";
            settings.Account.Cookies["ipb_pass_hash"] = "fixture";
            return new EhClient(settings, new HttpClient(network, false), new HttpClient(network, false));
        });
        using var settings = new SettingsViewModel(fixture.Services);
        Assert.Equal("", settings.ConsumeConfirmedCookie());
        settings.ToggleCookieNoticeCommand.Execute(null);
        Assert.Contains("ipb_member_id=42", settings.ConsumeConfirmedCookie());
        Assert.Equal("", settings.ConsumeConfirmedCookie());
        var command = settings.AccountActionCommand;
        await command.ExecuteAsync("Quota");
        Assert.True(settings.CanResetQuota, settings.AccountMessage);
        await command.ExecuteAsync("Reset");
        Assert.Empty(network.Posts);
        settings.PrepareResetCommand.Execute(null);
        network.Cost++;
        await command.ExecuteAsync("Reset");
        Assert.Empty(network.Posts);
        await command.ExecuteAsync("Quota");
        settings.PrepareResetCommand.Execute(null);
        await command.ExecuteAsync("Reset");
        await command.ExecuteAsync("Reset");
        Assert.Equal("reset_imagelimit=Reset+Limit", Assert.Single(network.Posts));
    }

    [AvaloniaFact]
    public async Task StartupGuardRequiresMatchingCodesAndThePreviousCodeToDisable()
    {
        using var fixture = new Fixture();
        using var vm = new SettingsViewModel(fixture.Services);
        await vm.ChangePinAsync("", "012345", "654321", false);
        Assert.False(vm.PinEnabled);
        await vm.ChangePinAsync("", "012345", "012345", false);
        var stored = fixture.Services.Settings.StartupPinHash;
        Assert.NotEqual("012345", stored);
        Assert.True(SettingsViewModel.MatchesPin("012345", stored));
        await vm.ChangePinAsync("wrong", "", "", true);
        Assert.True(vm.PinEnabled);
        await vm.ChangePinAsync("012345", "", "", true);
        Assert.False(vm.PinEnabled);
    }
}
