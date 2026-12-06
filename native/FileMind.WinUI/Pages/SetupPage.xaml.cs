using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMind.Pages;

/// <summary>Everything between launching the app and seeing the library: check the hardware, start the engine and make sure the AI model is downloaded.</summary>
public sealed partial class SetupPage : Page
{
    private TaskCompletionSource<bool>? _retry;
    private bool _forceCpu;
    private string? _lastAccel;

    /// <summary>Raised when the person has to see this page (an error, or a download to wait for) even though the Library is already showing.</summary>
    public event Action? NeedsAttention;

    public SetupPage()
    {
        InitializeComponent();
        // One calm mark that settles in once; the status line sits under it.
        var mark = Hero.Mark(76);
        mark.Margin = new Thickness(0, 0, 0, 6);
        Centre.Children.Insert(0, mark);
    }

    public async Task RunAsync()
    {
        var rt = AppRuntime.Current;
        while (true)
        {
            try
            {
                var hardware = Task.Run(rt.DetectHardware);   // the GPU probe can take a moment; it runs beside the engine start
                var early = _forceCpu ? null : rt.TakeEarlyEngine();
                if (_forceCpu) { await hardware; rt.ChooseEdition(EngineManifest.Cpu); }

                var launch = rt.ResolveLaunch() ?? throw new InvalidOperationException(
                    "The engine folder is missing next to FileMind.exe. Unzip the whole download again and start File Mind from there.");

                ShowBusy("Starting File Mind", rt.SourceLabel is null ? "Starting File Mind…" : $"Starting File Mind ({rt.SourceLabel})…");
                var engine = early ?? Task.Run(() => rt.StartEngineAsync(launch, CancellationToken.None));
                await hardware;
                BootClock.Mark("hardware");
                await engine;
                BootClock.Mark("engine");
                await EnsureModelAsync();
                BootClock.Mark("model");
                return;
            }
            catch (Exception e)
            {
                App.Log("Setup", e, e.Message);
                await ShowErrorAsync(e.Message);
            }
        }
    }

    private async Task EnsureModelAsync()
    {
        var api = AppRuntime.Current.Api!;
        var started = false;
        while (true)
        {
            var m = await api.GetModelAsync();
            if (m.Ready) return;
            if (m.Error is { Length: > 0 }) throw new InvalidOperationException(m.Error);
            if (!m.Running)
            {
                NeedsAttention?.Invoke();
                if (started) throw new InvalidOperationException("The download finished, but the model is not ready. Please try again.");
                await api.StartModelDownloadAsync();
                BootClock.Note("(model downloaded)");
                started = true;
            }

            var what = m.Stage switch
            {
                "verify" => "Checking the AI engine…",
                "unpack" => "Unpacking the AI engine…",
                _ => m.File is { Length: > 0 } ? $"Downloading {m.File}" : "Downloading the AI model…",
            };
            _lastAccel = m.Accel;
            Headline.Text = "Getting the model ready"; Headline.Visibility = Visibility.Visible; Bar.Visibility = Visibility.Visible;
            var runsOn = m.Accel == "cuda" ? "Runs on your NVIDIA graphics card." :
                         m.Accel == "cpu" ? $"Runs on the processor ({m.AccelReason})." : "";
            Detail.Text = $"{runsOn} This download happens once; after it, File Mind works fully offline.".Trim();
            ShowBusy(Headline.Text, what);
            SetBar(m.Done, m.Total);
            if (m.Total > 0) BusyText.Text = $"{what}\n{Mb(m.Done)} of {Mb(m.Total)}";
            await Task.Delay(700);
        }
    }

    private async Task ShowErrorAsync(string message)
    {
        NeedsAttention?.Invoke();
        Headline.Text = "That didn't work"; Headline.Visibility = Visibility.Visible;
        Detail.Text = "";
        Detail.Text = "";
        BusyPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = message;
        var rt = AppRuntime.Current;
        UseCpuButton.Visibility = rt.SourceLabel is null && rt.Settings.Engine != "cpu"
            && (rt.Edition == EngineManifest.Nvidia || _lastAccel == "cuda") ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        _retry = new TaskCompletionSource<bool>();
        await _retry.Task;
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowBusy(string headline, string text)
    {
        Headline.Text = headline;           // shown only while downloading; a normal start shows just the mark and this line
        Detail.Text = "";
        ErrorPanel.Visibility = Visibility.Collapsed;
        BusyPanel.Visibility = Visibility.Visible;
        BusyText.Text = text;
        Bar.IsIndeterminate = true;
    }

    private void SetBar(long done, long total)
    {
        if (total <= 0) { Bar.IsIndeterminate = true; return; }
        Bar.IsIndeterminate = false;
        Bar.Value = Math.Clamp((double)done / total, 0, 1);
    }

    private static string Mb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (1024.0 * 1024):0} MB";

    private void Retry_Click(object sender, RoutedEventArgs e) => _retry?.TrySetResult(true);

    private void UseCpu_Click(object sender, RoutedEventArgs e)
    {
        _forceCpu = true;
        _retry?.TrySetResult(true);
    }
}
