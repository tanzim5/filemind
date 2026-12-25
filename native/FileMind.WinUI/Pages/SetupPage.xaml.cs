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
    /// <summary>What is going on and how far along it is, for the welcome tour, which covers this page.</summary>
    public event Action<string, double?>? Progress;
    /// <summary>It went wrong, and the choice of what to do now is on this page.</summary>
    public event Action? Failed;

    public SetupPage()
    {
        InitializeComponent();
        // The deep gradient fills the window; the mark sits above the status line and breathes.
        Stage.Children.Insert(0, Hero.Backdrop(true));
        Centre.Children.Insert(0, Hero.Mark(112));
        Centre.Margin = new Thickness(0, 0, 0, 40);
        Unloaded += (_, _) => Bar.IsIndeterminate = false;
        Loaded += (_, _) => { Anim.In(Centre, 400, 10); };
    }

    public async Task RunAsync()
    {
        var rt = AppRuntime.Current;
        while (true)
        {
            try
            {
                var early = _forceCpu ? null : rt.TakeEarlyEngine();
                if (_forceCpu) rt.ChooseEdition(EngineManifest.Cpu);

                var launch = rt.ResolveLaunch() ?? throw new InvalidOperationException(
                    "The engine folder is missing next to FileMind.exe. Unzip the whole download again and start File Mind from there.");

                ShowBusy("Starting the engine", rt.SourceLabel is null ? "Waking the engine…" : $"Waking the engine ({rt.SourceLabel})…");
                var engine = early ?? Task.Run(() => rt.StartEngineAsync(launch, CancellationToken.None));
                Progress?.Invoke("Starting the engine", null);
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
            Headline.Text = "Getting the model ready";
            var runsOn = m.Accel == "cuda" ? "Runs on your NVIDIA graphics card." :
                         m.Accel == "cpu" ? $"Runs on the processor ({m.AccelReason})." : "";
            Detail.Text = $"{runsOn} This download happens once; after it, File Mind works fully offline.".Trim();
            ShowBusy(Headline.Text, what);
            SetBar(m.Done, m.Total);
            if (m.Total > 0) BusyText.Text = $"{what}\n{Mb(m.Done)} of {Mb(m.Total)}";
            if (m.Total > 0) Progress?.Invoke($"Getting the AI ready · {Mb(m.Done)} of {Mb(m.Total)}", (double)m.Done / m.Total);
            else Progress?.Invoke("Getting the AI ready", null);
            await Task.Delay(700);
        }
    }

    private async Task ShowErrorAsync(string message)
    {
        NeedsAttention?.Invoke();
        Failed?.Invoke();
        Headline.Text = "That didn't work";
        Detail.Text = "";
        BusyPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = message;
        var rt = AppRuntime.Current;
        await Task.Run(() => rt.Gpu);
        UseCpuButton.Visibility = rt.SourceLabel is null && rt.Settings.Engine != "cpu"
            && (rt.Edition == EngineManifest.Nvidia || _lastAccel == "cuda") ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        _retry = new TaskCompletionSource<bool>();
        await _retry.Task;
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowBusy(string headline, string text)
    {
        Headline.Text = headline;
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
