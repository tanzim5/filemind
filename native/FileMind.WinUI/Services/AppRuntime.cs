using FileMind.Core;

namespace FileMind;

/// <summary>The app's long-lived pieces: settings, hardware, the engine process and its API.</summary>
public sealed class AppRuntime
{
    public static AppRuntime Current { get; } = new();

    public AppPaths Paths { get; } = new();
    public AppSettings Settings { get; }
    public HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan };
    public EngineHost Host { get; } = new();
    public ApiClient? Api { get; private set; }

    private GpuInfo? _gpu;
    /// <summary>The graphics card. Looked at the first time it is asked for (Settings, or a start that went wrong): it loads NVIDIA's
    /// driver into this app, which a normal start has no use for.</summary>
    public GpuInfo Gpu => _gpu ??= GpuProbe.Detect(new CudaRequirement());
    /// <summary>"cpu" or "nvidia": the edition this PC should run.</summary>
    public string Edition => GpuProbe.ChooseEdition(Settings.Engine, Gpu);
    /// <summary>Set when running against a source checkout (development) instead of an installed engine.</summary>
    public string? SourceLabel { get; private set; }

    private AppRuntime()
    {
        Settings = AppSettings.Load(Paths);
        if (DriveCatalogue.Drive != null)
        {
            Settings.KeepRunning = false;
            Settings.CheckUpdates = false;
        }
        FileQuery.DefaultMediaOnly = Settings.OnlyPicturesVideos;
        FileQuery.Stacks = Settings.StackTakes;
        // Asked before the engine starts, because the engine makes an empty library of its own.
        if (Settings.Welcome.Length == 0)
        {
            var data = Environment.GetEnvironmentVariable("FILEMIND_DATA") is { Length: > 0 } moved ? moved
                : EngineLocator.FindSourceCheckout(AppContext.BaseDirectory) is { } src ? Path.Combine(src.WorkingDir, "data") : Paths.Data;
            Settings.WelcomeDue(File.Exists(Path.Combine(data, "index.db")) || File.Exists(Path.Combine(Paths.Data, "index.db")));
            try { Settings.Save(Paths); } catch (Exception) { }
        }
        try { Directory.CreateDirectory(Paths.Logs); Diag.LogFile = Path.Combine(Paths.Logs, "app.log"); } catch (Exception) { }
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("FileMind-Native");
    }

    /// <summary>Remember the user's preference ("auto", "cpu" or "nvidia") and work out which edition that means here.</summary>
    public void ChooseEdition(string preference)
    {
        Settings.Engine = preference;
        Settings.Save(Paths);
    }

    /// <summary>What to run right now, or null when the engine folder is missing from the app.</summary>
    /// <summary>Where the engine keeps its data, models, runtime and logs right now (the working copy while developing).</summary>
    public (string Data, string Models, string Runtime, string Logs) StorageFolders()
    {
        if (SourceLabel is not null && EngineLocator.FindSourceCheckout(AppContext.BaseDirectory) is { } src)
            return (Environment.GetEnvironmentVariable("FILEMIND_DATA") is { Length: > 0 } moved ? moved : Path.Combine(src.WorkingDir, "data"), Path.Combine(src.WorkingDir, "models"), Path.Combine(src.WorkingDir, ".venv"), Paths.Logs);
        return (Paths.Data, Paths.Models, Paths.Runtime, Paths.Logs);
    }

    public EngineLaunch? ResolveLaunch()
    {
        var wantInstalled = Environment.GetEnvironmentVariable("FILEMIND_ENGINE") == "installed";
        if (!wantInstalled && EngineLocator.FindSourceCheckout(AppContext.BaseDirectory) is { } source)
        {
            SourceLabel = source.Label;
            return source;
        }
        SourceLabel = null;
        var accel = Settings.Engine switch { "cpu" => "cpu", "nvidia" => "cuda", _ => null };
        return EngineLocator.FindBundled(AppContext.BaseDirectory, Paths, accel);
    }

    private Task? _early;

    /// <summary>Starts the engine at once, before the window exists, so it boots while the first screen is drawn.
    /// The opening page picks this up instead of starting a second one.</summary>
    public void StartEngineEarly()
    {
        try { if (ResolveLaunch() is { } launch) _early = Task.Run(() => StartEngineAsync(launch, CancellationToken.None)); }
        catch (Exception) { _early = null; }
    }

    /// <summary>Something was done to files that can be taken back.</summary>
    public event Action? Undoable;

    public Task? TakeEarlyEngine() { var t = _early; _early = null; return t; }

    public async Task StartEngineAsync(EngineLaunch launch, CancellationToken ct)
    {
        var env = new Dictionary<string, string>(launch.Env)
        {
            ["FILEMIND_ASR"] = Path.Combine(AppContext.BaseDirectory, "TinyASR")
        };
        env["FILEMIND_AUTO_BACKUP"] = "1";
        env["FILEMIND_ASR_LANGUAGE"] = Settings.TinyLanguage;
        if (DriveCatalogue.Drive != null)
        {
            env["FILEMIND_DATA"] = Paths.Data;
            env["FILEMIND_MODELS"] = Environment.GetEnvironmentVariable("FILEMIND_MODELS")!;
            env["FILEMIND_RUNTIME"] = Environment.GetEnvironmentVariable("FILEMIND_RUNTIME")!;
            var tmp = Path.Combine(Paths.Data, "tmp");
            Directory.CreateDirectory(tmp);
            env["TEMP"] = env["TMP"] = tmp;
        }
        await Host.StartAsync(launch with { Env = env }, Paths, TimeSpan.FromMinutes(3), ct);
        Api?.Dispose();
        Api = new ApiClient(Host.BaseUri, Host.Token);
        if (DriveCatalogue.Drive is { } drive && Environment.GetEnvironmentVariable("FILEMIND_INDEX_VOLUME") == "1")
        {
            var roots = await Api.GetRootsAsync(ct);
            if (!roots.Any(r => string.Equals(r.Path.TrimEnd('\\'), drive, StringComparison.OrdinalIgnoreCase)))
                await Api.AddRootAsync(drive + @"\", ct);
            Environment.SetEnvironmentVariable("FILEMIND_INDEX_VOLUME", null);
        }
        Api.Undoable += () => Undoable?.Invoke();
        if (App.Window is { } window) window.DispatcherQueue.TryEnqueue(window.AdjustPower);
        else _ = Api.SetIndexSpeedAsync(Settings.IndexSpeed);
        _ = Api.SetMinSideAsync(Settings.MinSide, Settings.MinSideMode);
    }

    public void Shutdown()
    {
        Api?.Dispose();
        Host.Dispose();
    }
}
