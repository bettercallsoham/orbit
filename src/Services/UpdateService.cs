using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
#if ORBIT_STORE
using Windows.Services.Store;
#endif
#if !ORBIT_STORE
using Velopack;
using Velopack.Sources;
#endif

namespace Orbit.Services;

public sealed record ReleaseInfo(string Version, string Notes, string PageUrl, long Size, object? Native);

/// <summary>GitHub installations use Velopack; Store installations use Windows StoreContext.</summary>
public static class UpdateService
{
    public const string RepoUrl = "https://github.com/bettercallsoham/orbit";
    public const string ReleasesUrl = RepoUrl + "/releases";
    private const string LatestApi = "https://api.github.com/repos/bettercallsoham/orbit/releases/latest";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static bool CanInstallInApp => DistributionService.Channel switch
    {
#if ORBIT_STORE
        DistributionChannel.MicrosoftStore => true,
#endif
        DistributionChannel.GitHub => InstallService.IsVelopackInstalled,
        _ => false
    };

    public static async Task<ReleaseInfo?> CheckAsync(IntPtr windowHandle, CancellationToken ct)
    {
#if ORBIT_STORE
        if (DistributionService.Channel == DistributionChannel.MicrosoftStore)
        {
            var context = StoreContext.GetDefault();
            WinRT.Interop.InitializeWithWindow.Initialize(context, windowHandle);
            var updates = await context.GetAppAndOptionalStorePackageUpdatesAsync();
            ct.ThrowIfCancellationRequested();
            if (updates.Count == 0) return null;
            var main = updates.FirstOrDefault(u => u.Package.Id.FamilyName == Windows.ApplicationModel.Package.Current.Id.FamilyName) ?? updates[0];
            var v = main.Package.Id.Version;
            return new ReleaseInfo($"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                "The Microsoft Store manages this update and its release notes.", "", 0, updates);
        }
#endif
        if (DistributionService.Channel == DistributionChannel.OtherPackage)
            throw new InvalidOperationException("This package is not signed by Microsoft Store. Install its update from the package distributor.");

#if !ORBIT_STORE
        var manager = new UpdateManager(new GithubSource(RepoUrl, null, false));
        if (manager.IsInstalled)
        {
            var update = await manager.CheckForUpdatesAsync();
            ct.ThrowIfCancellationRequested();
            if (update == null) return null;
            var asset = update.TargetFullRelease;
            return new ReleaseInfo(asset.Version.ToString(), asset.NotesMarkdown ?? string.Empty,
                ReleasesUrl, asset.Size, update);
        }
#endif
        // Portable and legacy copies can discover releases, then migrate using the installer.
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        request.Headers.UserAgent.ParseAdd($"Orbit/{InstallService.CurrentVersion}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("No GitHub release is published yet.");
        if ((int)response.StatusCode is 403 or 429)
            throw new InvalidOperationException("GitHub is limiting update checks. Try again later.");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        string tag = json.RootElement.GetProperty("tag_name").GetString() ?? throw new InvalidOperationException("Release tag is missing.");
        string versionText = tag.TrimStart('v', 'V');
        if (!IsNewer(versionText, InstallService.CurrentVersion)) return null;
        string page = json.RootElement.TryGetProperty("html_url", out var html) ? html.GetString() ?? ReleasesUrl : ReleasesUrl;
        string notes = json.RootElement.TryGetProperty("body", out var body) ? body.GetString() ?? string.Empty : string.Empty;
        return new ReleaseInfo(versionText, notes, page, 0, null);
    }

    public static bool IsNewer(string latest, string current) =>
        Version.TryParse(latest, out var l) && Version.TryParse(current, out var c) && l > c;

    /// <returns>True if installation completed. Velopack normally exits during apply.</returns>
    public static async Task<bool> InstallAsync(ReleaseInfo release, IntPtr windowHandle, IProgress<double> progress, CancellationToken ct)
    {
#if ORBIT_STORE
        if (DistributionService.Channel == DistributionChannel.MicrosoftStore)
        {
            if (release.Native is not IReadOnlyList<StorePackageUpdate> updates)
                throw new InvalidOperationException("Check for Store updates again before installing.");
            var context = StoreContext.GetDefault();
            WinRT.Interop.InitializeWithWindow.Initialize(context, windowHandle);
            var operation = context.RequestDownloadAndInstallStorePackageUpdatesAsync(updates);
            operation.Progress = (_, status) => progress.Report(status.PackageDownloadProgress);
            var result = await operation;
            return result.OverallState switch
            {
                StorePackageUpdateState.Completed => true,
                StorePackageUpdateState.Canceled => false,
                _ => throw new InvalidOperationException($"Microsoft Store could not install the update: {result.OverallState}.")
            };
        }
#endif
#if !ORBIT_STORE
        if (DistributionService.Channel == DistributionChannel.GitHub && release.Native is UpdateInfo update)
        {
            var manager = new UpdateManager(new GithubSource(RepoUrl, null, false));
            if (!manager.IsInstalled)
                throw new InvalidOperationException("Install Orbit with Orbit-Setup.exe before using in-app updates.");
            await manager.DownloadUpdatesAsync(update, p => progress.Report(p / 100.0), ct);
            ct.ThrowIfCancellationRequested();
            manager.ApplyUpdatesAndRestart(update.TargetFullRelease);
            return true;
        }
#endif
        throw new InvalidOperationException("This copy cannot update in place. Install the latest Orbit-Setup.exe from the release page.");
    }
}
