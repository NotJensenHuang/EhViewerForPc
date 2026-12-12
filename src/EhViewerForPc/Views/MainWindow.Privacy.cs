using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Interactivity;
using EhViewerForPc.ViewModels;

namespace EhViewerForPc.Views;

public partial class MainWindow
{
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int SetWindowDisplayAffinity(nint window, uint affinity);

    private void OnPrivacyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.PreventCapture)) ApplyWindowProtection();
    }

    private void ApplyWindowProtection()
    {
        if (!OperatingSystem.IsWindows() || _shell == null || TryGetPlatformHandle() is not { Handle: var window } || window == 0) return;
        if (SetWindowDisplayAffinity(window, _shell.Settings.PreventCapture ? 0x11u : 0u) == 0 && _shell.Settings.PreventCapture)
            _shell.Settings.PrivacyMessage = "系统未接受屏幕捕获限制";
    }

    private void OnCodeKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OnUnlock(sender, e);
    }

    private async void OnUnlock(object? sender, RoutedEventArgs e)
    {
        if (!StartupGuard.IsVisible || !StartupGuard.IsEnabled || _shell == null) return;
        StartupGuard.IsEnabled = false;
        var code = StartupCode.Text ?? "";
        StartupCode.Text = "";
        var saved = Services.AppServices.Current.Settings.StartupPinHash;
        try
        {
            if (await Task.Run(() => SettingsViewModel.MatchesPin(code, saved)))
            {
                if (_closing) return;
                StartupGuard.IsVisible = false;
                UnlockedContent.IsVisible = true;
                UpdateAdaptiveLayout();
            }
            else
            {
                UnlockMessage.Text = "启动码不正确";
                await Task.Delay(1000);
            }
        }
        catch (Exception) { UnlockMessage.Text = "无法检查启动码"; }
        finally
        {
            StartupGuard.IsEnabled = true;
            if (StartupGuard.IsVisible && !_closing) StartupCode.Focus();
        }
    }
}
