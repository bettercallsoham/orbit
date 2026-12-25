using System;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Orbit.Services;

namespace Orbit;

public partial class MainWindow
{
    private ReleaseInfo? _availableUpdate;
    private CancellationTokenSource? _updateCts;
    private IntPtr UpdateWindowHandle => new WindowInteropHelper(this).Handle;

    private void SetupUpdates()
    {
        AboutVersionText.Text = $"Version {InstallService.CurrentVersion}  ·  Offline file conversion for Windows";
        UpdateStatusText.Text = DistributionService.Channel switch
        {
            DistributionChannel.MicrosoftStore => "Microsoft Store manages updates automatically. You can also check now.",
            DistributionChannel.OtherPackage => "Updates are managed by this package's distributor.",
            _ => "Orbit checks for GitHub releases after launch. You can also check now."
        };
        UpdateButton.IsEnabled = DistributionService.Channel != DistributionChannel.OtherPackage;
        UpdateButton.Content = "Check for updates";
        UpdateReleasePageButton.Visibility = Visibility.Collapsed;
        Loaded += async (_, _) =>
        {
            if (!UpdateService.CanInstallInApp) return;
            await Task.Delay(TimeSpan.FromSeconds(8));
            if (_exitRequested || _updateCts != null || _availableUpdate != null) return;
            await CheckForUpdateAsync(CancellationToken.None, automatic: true);
        };
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_updateCts != null) { _updateCts.Cancel(); return; }
        _updateCts = new CancellationTokenSource();
        try
        {
            if (_availableUpdate == null) await CheckForUpdateAsync(_updateCts.Token, automatic: false);
            else if (!UpdateService.CanInstallInApp) OpenUrl(_availableUpdate.PageUrl);
            else if (OrbitPrompt.Show(this, "Install this Orbit update now?", "Update Orbit",
                         MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                await InstallUpdateAsync(_availableUpdate, _updateCts.Token);
        }
        finally
        {
            _updateCts.Dispose();
            _updateCts = null;
            UpdateButton.IsEnabled = true;
        }
    }

    private async Task CheckForUpdateAsync(CancellationToken ct, bool automatic)
    {
        UpdateButton.IsEnabled = false;
        if (!automatic) UpdateStatusText.Text = "Checking for updates…";
        try
        {
            var latest = await UpdateService.CheckAsync(UpdateWindowHandle, ct);
            if (latest == null)
            {
                if (!automatic)
                {
                    UpdateTitleText.Text = "You're up to date";
                    UpdateStatusText.Text = $"Version {InstallService.CurrentVersion} is current.";
                    UpdateButton.Content = "Check again";
                }
                return;
            }
            _availableUpdate = latest;
            UpdateTitleText.Text = $"Version {latest.Version} is available";
            UpdateNotesTitle.Text = $"WHAT'S NEW IN {latest.Version}";
            UpdateNotesText.Text = string.IsNullOrWhiteSpace(latest.Notes) ? "See the release page for details." : latest.Notes;
            UpdateNotesPanel.Visibility = Visibility.Visible;
            UpdateReleasePageButton.Visibility = DistributionService.Channel == DistributionChannel.GitHub
                ? Visibility.Visible : Visibility.Collapsed;
            UpdateStatusText.Text = UpdateService.CanInstallInApp
                ? DistributionService.Channel == DistributionChannel.MicrosoftStore
                    ? "Microsoft Store will request permission to download and install this update."
                    : "Download and install the verified update, then restart Orbit."
                : "This copy needs the latest Orbit-Setup.exe from the release page.";
            UpdateButton.Content = UpdateService.CanInstallInApp ? $"Update to {latest.Version}" : "View release";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!automatic) UpdateStatusText.Text = "Update check canceled.";
        }
        catch (OperationCanceledException)
        {
            if (!automatic) UpdateStatusText.Text = "The update server didn't answer in time. Try again.";
        }
        catch (Exception ex)
        {
            if (!automatic) UpdateStatusText.Text = $"Couldn't check for updates: {ex.Message}";
        }
        finally { UpdateButton.IsEnabled = true; }
    }

    private async Task InstallUpdateAsync(ReleaseInfo release, CancellationToken ct)
    {
        if (!UpdateService.CanInstallInApp)
        {
            OpenUrl(release.PageUrl);
            return;
        }
        if (JobQueue.ActiveCount > 0)
        {
            UpdateStatusText.Text = "Finish or cancel active jobs before installing an update.";
            return;
        }
        bool store = DistributionService.Channel == DistributionChannel.MicrosoftStore;
        UpdateButton.Content = store ? "Installing…" : "Cancel";
        UpdateButton.IsEnabled = !store;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateStatusText.Text = $"Downloading version {release.Version}…";
        try
        {
            var progress = new Progress<double>(p =>
            {
                UpdateProgress.Value = Math.Clamp(p, 0, 1);
                UpdateStatusText.Text = $"Installing version {release.Version}… {p:P0}";
            });
            _settingsService.Flush();
            bool installed = await UpdateService.InstallAsync(release, UpdateWindowHandle, progress, ct);
            UpdateStatusText.Text = installed
                ? "Update installed. Restart Orbit to use the new version."
                : "The update was canceled in Microsoft Store.";
            if (installed) _availableUpdate = null;
        }
        catch (OperationCanceledException) { UpdateStatusText.Text = "Download canceled."; }
        catch (Exception ex) { UpdateStatusText.Text = $"Couldn't install the update: {ex.Message}"; }
        finally
        {
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateButton.Content = _availableUpdate == null ? "Check again" : $"Update to {release.Version}";
            UpdateButton.IsEnabled = true;
        }
    }

    private void OnUpdateReleasePageClick(object sender, RoutedEventArgs e) =>
        OpenUrl(_availableUpdate?.PageUrl ?? UpdateService.ReleasesUrl);

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
