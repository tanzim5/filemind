using Microsoft.UI.Xaml;

namespace FileMind;

/// <summary>Where the start-up time goes: one line in app.log per launch, so a slow start can be pinned to a step.</summary>
internal static class BootClock
{
    private static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
    private static readonly List<string> Marks = new();
    private static bool _done;
    private static string _extra = "";

    public static long Now => Watch.ElapsedMilliseconds;

    public static void Mark(string name)
    {
        if (_done) return;
        if (Marks.Count == 0)
        {
            try { Marks.Add($"launch→{name} {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms"); return; } catch (Exception) { }
        }
        Marks.Add($"{name} {Watch.ElapsedMilliseconds}");
    }

    public static void Note(string text) { if (!_done) _extra += " " + text; }

    public static void Done(string last)
    {
        if (_done) return;
        Mark(last); _done = true;
        App.Log("boot", null, string.Join(" · ", Marks) + _extra);
    }
}

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }

    public App()
    {
        InitializeComponent();
        BootClock.Mark("app");
        // Anything that escapes is written next to the engine log, so a crash is never a mystery.
        // Logged and swallowed: a failed click or a bad value must never close the app.
        UnhandledException += (_, e) => { Log("UI", e.Exception, e.Message); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Domain", e.ExceptionObject as Exception, null);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("Task", e.Exception, null); e.SetObserved(); };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // One window per user: a second launch just brings the first one forward.
        // (A copy with a home folder of its own is an app of its own: a test copy leaves the real one alone.)
        var own = Environment.GetEnvironmentVariable("FILEMIND_NATIVE_HOME") is { Length: > 0 } home
            ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(home).ToLowerInvariant())))[..12] : "";
        _single = new Mutex(true, @"Local\FileMind.Native.Main" + own, out var first);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\FileMind.Native.Show" + own);
        if (!first) { _showSignal.Set(); FocusRunningInstance(); Environment.Exit(0); return; }
        try
        {
            AppRuntime.Current.StartEngineEarly();
            Window = new MainWindow();
            // Quick search waits until the Library is on screen, unless it is all there is to show.
            if (Environment.GetCommandLineArgs().Contains("--hidden")) StartLauncher();
            else if (Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") is { Length: > 0 })
            {
                // Screenshot helpers open behind everything else and leave the keyboard where it is.
                Window.AppWindow.MoveInZOrderAtBottom();
                Window.AppWindow.Show(false);
            }
            else Window.Activate();
            // A second launch (double-clicking FileMind.exe while it sits in the tray) brings the main window back.
            ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Window.DispatcherQueue.TryEnqueue(ShowMain), null, -1, false);
        }
        catch (Exception ex) { Log("launch", ex, ex.Message); throw; }
    }

    public static QuickSearch.QuickSearchWindow? Launcher { get; private set; }
    private static NativeHost? _native;
    private static EventWaitHandle? _showSignal;
    public static bool Quitting { get; private set; }
    /// <summary>The shortcut actually registered (null when every candidate was taken).</summary>
    public static string? ActiveHotkey { get; private set; }
    public static string? ActiveVoiceHotkey { get; private set; }

    /// <summary>The quick-search launcher, its global shortcut and the tray icon. The launcher window is created now and
    /// only shown/hidden afterwards, so the shortcut opens it instantly.</summary>
    internal static void StartLauncher()
    {
        if (Launcher is not null) return;
        try
        {
            Launcher = new QuickSearch.QuickSearchWindow();
            Launcher.AppWindow.Hide();
            _native = new NativeHost(Launcher.Hwnd);
            _native.HotkeyPressed += () => Launcher.DispatcherQueue.TryEnqueue(Launcher.Toggle);
            _native.VoiceHotkeyPressed += () => Launcher.DispatcherQueue.TryEnqueue(() => _ = Launcher.ListenFromHotkeyAsync());
            _native.OpenRequested += () => Window?.DispatcherQueue.TryEnqueue(ShowMain);
            _native.QuitRequested += () => Window?.DispatcherQueue.TryEnqueue(() => Quit());
            // The chosen shortcut first; if another app owns it, the first free fallback (not saved, so it is retried next time).
            var wanted = AppRuntime.Current.Settings.QuickSearchHotkey;
            ActiveHotkey = new[] { wanted, "Ctrl+Shift+Space", "Ctrl+Alt+Shift+Space", "Alt+Shift+F" }.Distinct()
                .FirstOrDefault(c => _native.RegisterHotkey(c));
            if (ActiveHotkey != wanted) Log("hotkey", null, $"{wanted} is used by another app; using {ActiveHotkey ?? "none"}");
            var voice = AppRuntime.Current.Settings.VoiceHotkey;
            ActiveVoiceHotkey = new[] { voice, "Ctrl+Alt+Shift+V", "Alt+Shift+V" }.Distinct().FirstOrDefault(c => c != ActiveHotkey && _native.RegisterVoiceHotkey(c));
            // Development aid: FILEMIND_DEV_LAUNCHER=<text> opens the launcher with that query once the engine is up.
            if (Environment.GetEnvironmentVariable("FILEMIND_DEV_LAUNCHER") is { Length: > 0 } dev)
            {
                var t = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                t.Tick += (_, _) => { t.Stop(); _ = Launcher.DevSayAsync(dev.Split('|')); };
                t.Start();
            }
            _native.ShowTrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "filemind.ico"),
                ActiveHotkey is null ? "File Mind" : $"File Mind — {ActiveHotkey} to search" + (ActiveVoiceHotkey is null ? "" : $", {ActiveVoiceHotkey} to ask"));
        }
        catch (Exception ex) { Log("launcher", ex, ex.Message); }
    }

    /// <summary>Re-registers the shortcut after it was changed in Settings. False when another app owns it.</summary>
    public static bool SetHotkey(string combo)
    {
        var ok = _native?.RegisterHotkey(combo) ?? false;
        if (ok) ActiveHotkey = combo;
        return ok;
    }

    public static bool SetVoiceHotkey(string combo)
    {
        var ok = combo != ActiveHotkey && (_native?.RegisterVoiceHotkey(combo) ?? false);
        if (ok) ActiveVoiceHotkey = combo;
        return ok;
    }

    public static void ShowMain()
    {
        if (Window is null) return;
        Window.AppWindow.Show();
        Window.Activate();
    }

    /// <summary>Really exit: tray menu "Quit", or closing the window when "keep running" is off.</summary>
    public static void Quit(bool applyUpdate = true)
    {
        Quitting = true;
        if (applyUpdate) Updater.ApplyOnQuit();
        try { _native?.Dispose(); } catch (Exception) { }
        AppRuntime.Current.Shutdown();
        Environment.Exit(0);
    }

    private static Mutex? _single;

    private static void FocusRunningInstance()
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("FileMind"))
                if (p.Id != Environment.ProcessId && p.MainWindowHandle != IntPtr.Zero)
                {
                    ShowWindow(p.MainWindowHandle, 9 /* SW_RESTORE */);
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);

    internal static void Trace(string message) => Log("trace", null, message);

    internal static void Log(string where, Exception? ex, string? message)
    {
        try
        {
            var dir = new FileMind.Core.AppPaths().Logs;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "app.log"), $"--- {DateTime.Now:u} [{where}] {message}\n{ex}\n");
        }
        catch { }
    }
}
