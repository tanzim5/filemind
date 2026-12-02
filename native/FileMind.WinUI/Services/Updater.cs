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
    public static bool Available => AppRuntime.Current.SourceLabel is null;
    public static UpdateInfo? Pending { get; private set; }
    /// <summary>The verified installer, downloaded quietly and waiting for the app to close (or for "Restart to update").</summary>
    public static string? ReadyMsi { get; private set; }
    public static event Action? Changed;
    private static DispatcherTimer? _timer;

    /// <summary>Asks GitHub for the latest release. Automatic checks happen at most once a day and only when the setting is on.</summary>
    public static async Task<UpdateInfo?> CheckAsync(bool manual)
    {
        var rt = AppRuntime.Current;
        if (!Available) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!manual && (!rt.Settings.CheckUpdates || now - rt.Settings.LastUpdateCheck < 43200)) return Pending;
        Pending = await UpdateService.CheckAsync(rt.Http, CurrentVersion);
        rt.Settings.LastUpdateCheck = now;
        rt.Settings.Save(rt.Paths);
        return Pending;
    }

    /// <summary>Checks 20 seconds after start and every 12 hours. A newer MSI is downloaded and verified quietly, then installs when the app is
    /// closed; there is one small toast per version and no dialog.</summary>
    public static void StartBackground()
    {
        _ = RunOnceAsync(TimeSpan.FromSeconds(20));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromHours(12) };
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
            if (info is null || info.Version == rt.Settings.SkipVersion || ReadyMsi is not null) return;
            if (Mode != InstallMode.Msi || info.MsiUrl is null || !rt.Settings.CheckUpdates) { Changed?.Invoke(); return; }
            ReadyMsi = await UpdateService.DownloadMsiAsync(rt.Http, info, Path.Combine(Path.GetTempPath(), "filemind-update"), null, CancellationToken.None);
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
        try { if (ReadyMsi is { } msi && File.Exists(msi)) UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId, relaunch: false); }
        catch (Exception ex) { App.Log("update-quit", ex, ex.Message); }
    }

    /// <summary>Installs the downloaded update now and starts File Mind again.</summary>
    public static void RestartToUpdate()
    {
        if (ReadyMsi is not { } msi) return;
        UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId, relaunch: true);
        ReadyMsi = null;
        AppRuntime.Current.Host.Stop();
        Application.Current.Exit();
    }

    /// <summary>winget: opens a terminal running "winget upgrade". Zip: download, verify, swap the folder and restart. Store: nothing to do.</summary>
    public static async Task InstallAsync(UpdateInfo info, IProgress<double>? progress)
    {
        var rt = AppRuntime.Current;
        switch (Mode)
        {
            case InstallMode.Store: return;
            case InstallMode.Winget:
                Process.Start(new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoExit", "-Command", $"winget upgrade --id {UpdateService.WingetId}" }, UseShellExecute = true });
                return;
        }
        if (Mode == InstallMode.Msi && info.MsiUrl is not null)
        {
            try
            {
                var msi = await UpdateService.DownloadMsiAsync(rt.Http, info, Path.Combine(Path.GetTempPath(), "filemind-update"), progress, CancellationToken.None);
                UpdateService.RunInstallerAndRestart(msi, Environment.ProcessId);
                rt.Host.Stop();
                Application.Current.Exit();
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
            rt.Host.Stop();
            Application.Current.Exit();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or InvalidDataException or HttpRequestException)
        {
            App.Log("update-install", ex, ex.Message);
            // Could not update by itself (folder not writable, no checksum, no network): the release page has the zip.
            Process.Start(new ProcessStartInfo(info.PageUrl) { UseShellExecute = true });
        }
    }
}
