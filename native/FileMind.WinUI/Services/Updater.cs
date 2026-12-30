using System.Diagnostics;
using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMind;

/// <summary>Finds out whether a newer File Mind exists and updates in the way that suits how this copy was installed.</summary>
public static class Updater
{
    public static string CurrentVersion => typeof(Updater).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static InstallMode Mode => UpdateService.DetectMode(AppContext.BaseDirectory);
    /// <summary>A working copy used for development is never replaced.</summary>
    public static bool Available => DriveCatalogue.Drive == null && AppRuntime.Current.SourceLabel is null;
    public static UpdateInfo? Pending { get; private set; }
    /// <summary>The verified installer, downloaded quietly and waiting for the app to close (or for "Restart to update").</summary>
    public static string? ReadyMsi { get; private set; }
    public static event Action? Changed;
    private static string? _readyVersion;
    private static DispatcherTimer? _timer;
    private static string? _shown;
    public static bool ManualDownload => CurrentVersion.StartsWith("0.99.", StringComparison.Ordinal) && Mode is InstallMode.Msi or InstallMode.Zip;


    /// <summary>Asks GitHub for the latest release. Automatic checks happen at most every six hours and only when the setting is on.</summary>
    public static async Task<UpdateInfo?> CheckAsync(bool manual)
    {
        var rt = AppRuntime.Current;
        if (!Available || Mode == InstallMode.Store) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!manual && !rt.Settings.CheckUpdates) return null;
        if (!manual && Pending != null && now - rt.Settings.LastUpdateCheck < 21600) return Pending;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Pending = await UpdateService.CheckAsync(rt.Http, CurrentVersion, timeout.Token, reportFailure: manual);
        rt.Settings.LastUpdateCheck = now;
        rt.Settings.Save(rt.Paths);
        return Pending;
    }

    /// <summary>Checks 10 seconds after start and every six hours. A newer MSI is downloaded and verified quietly, then installs when the app is
    /// closed; there is one small toast per version and no dialog.</summary>
    public static void PreferenceChanged()
    {
        _shown = null;
        if (!AppRuntime.Current.Settings.CheckUpdates) App.Window?.DismissUpdate();
        else if (Available && Mode != InstallMode.Store) _ = RunOnceAsync(TimeSpan.Zero);
    }

    public static void StartBackground()
    {
        if (!Available || Mode == InstallMode.Store || _timer != null) return;
        _ = RunOnceAsync(TimeSpan.FromSeconds(10));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _timer.Tick += (_, _) => _ = RunOnceAsync(TimeSpan.Zero);
        _timer.Start();
    }

    private static async Task RunOnceAsync(TimeSpan delay)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay);
            var rt = AppRuntime.Current;
            var info = await CheckAsync(false);
            if (!rt.Settings.CheckUpdates || info is null || info.Version == rt.Settings.SkipVersion || ReadyMsi is not null) return;
            if (!UpdateService.HasInstaller(Mode, info)) return;
            if (ManualDownload || Mode != InstallMode.Msi)
            {
                Changed?.Invoke();
                if (_shown != info.Version && App.Window is { } window)
                {
                    _shown = info.Version;
                    window.DispatcherQueue.TryEnqueue(() => window.OfferUpdate(info.Version));
                }
                return;
            }
            var downloaded = await UpdateService.DownloadMsiAsync(rt.Http, info, Path.Combine(Path.GetTempPath(), "filemind-update"), null, CancellationToken.None);
            if (!rt.Settings.CheckUpdates || rt.Settings.SkipVersion == info.Version || Pending != info)
            {
                File.Delete(downloaded);
                return;
            }
            _readyVersion = info.Version;
            ReadyMsi = downloaded;
            Changed?.Invoke();
            if (rt.Settings.NotifiedVersion != info.Version)
            {
                rt.Settings.NotifiedVersion = info.Version; rt.Settings.Save(rt.Paths);
                Pages.LibraryPage.Current?.Notice($"File Mind {info.Version} is ready. It installs when you close the app, or restart now from Settings.");
            }
        }
        catch (Exception ex) { App.Log("update-background", ex, ex.Message); }
    }

    /// <summary>Called as the app quits: a downloaded update is installed after it has exited (no relaunch).</summary>
    public static void ApplyOnQuit()
    {
        try { if (AppRuntime.Current.Settings.CheckUpdates && _readyVersion != AppRuntime.Current.Settings.SkipVersion && ReadyMsi is { } msi && File.Exists(msi)) UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId, relaunch: false); }
        catch (Exception ex) { App.Log("update-quit", ex, ex.Message); }
    }

    /// <summary>Installs the downloaded update now and starts File Mind again.</summary>
    public static void RestartToUpdate()
    {
        if (ReadyMsi is not { } msi) return;
        UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId, relaunch: true);
        ReadyMsi = null;
        App.Quit(false);
    }

    /// <summary>winget: opens a terminal running "winget upgrade". Zip: download, verify, swap the folder and restart. Store: nothing to do.</summary>
    public static async Task InstallAsync(UpdateInfo info, IProgress<double>? progress)
    {
        var rt = AppRuntime.Current;
        if (ManualDownload)
        {
            Process.Start(new ProcessStartInfo("https://github.com/tanzim5/filemind/releases/latest") { UseShellExecute = true });
            return;
        }
        switch (Mode)
        {
            case InstallMode.Store: return;
            case InstallMode.Winget:
                Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoExit", "-Command", $"winget upgrade --id {UpdateService.WingetId} --exact --source winget" }, UseShellExecute = true });
                return;
        }
        if (!UpdateService.HasInstaller(Mode, info)) throw new InvalidOperationException("No matching installer available.");
        if (Mode == InstallMode.Msi)
        {
            try
            {
                var msi = await UpdateService.DownloadMsiAsync(rt.Http, info, Path.Combine(Path.GetTempPath(), "filemind-update"), progress, CancellationToken.None);
                UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId);
                ReadyMsi = null;
                App.Quit(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or HttpRequestException or IOException)
            {
                App.Log("update-msi", ex, ex.Message);
                Process.Start(new ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
            }
            return;
        }
        try
        {
            var zip = await UpdateService.DownloadAsync(rt.Http, info, Path.Combine(Path.GetTempPath(), "filemind-update"), progress, CancellationToken.None);
            UpdateService.StageAndRestart(zip, AppContext.BaseDirectory, Environment.ProcessId);
            App.Quit(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or InvalidDataException or HttpRequestException)
        {
            App.Log("update-install", ex, ex.Message);
            // Could not update by itself (folder not writable, no checksum, no network): the release page has the zip.
            Process.Start(new ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
        }
    }
}
