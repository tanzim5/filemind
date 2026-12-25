using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileMind.Core;

namespace FileMind;

/// <summary>One File Mind per user. A second start brings the first one forward. If the first is on its way out the second waits
/// for it, and if it got stuck the second ends it, so that a click on the icon always opens File Mind.</summary>
internal static class OneCopy
{
    private const string Closing = "closing";
    private static Mutex? _single;
    private static string _note = "";

    /// <summary>True when this copy is the one to run. False: the running one was asked to show itself.</summary>
    public static bool Claim(string name, EventWaitHandle show, bool quiet)
    {
        _note = Path.Combine(new AppPaths().Root, "running.txt");
        _single = new Mutex(true, name, out var first);
        if (first) { Note(""); return true; }
        show.Set();

        var since = Stopwatch.StartNew();
        while (since.Elapsed.TotalSeconds < 10)
        {
            if (Mine(150)) return true;                          // the other one was just closing
            var (pid, closing) = Running();
            if (closing && since.Elapsed.TotalSeconds > 4) break;
            if (closing) continue;
            if (pid == 0 && Leftover() is not 0 and var old)     // from a version that left no note
            {
                App.Log("start", null, "an older copy got stuck while closing; ended it");
                End(old);
                return Mine(5000);
            }
            var windows = pid > 0 ? Windows(pid) : [];
            if (pid == 0 || windows.Any(Answers)) { if (windows.Count > 0) Front(windows); return false; }
        }

        var (stuck, wasClosing) = Running();
        if (stuck == 0 || !wasClosing && (quiet || Windows(stuck).Count == 0 || !Ask())) return false;
        App.Log("start", null, wasClosing ? "the last copy got stuck while closing; ended it" : "the running copy did not answer; ended it");
        End(stuck);
        return Mine(5000);
    }

    /// <summary>From here on this copy is closing: a new start may take its place.</summary>
    public static void Leaving() => Note(Closing);

    /// <summary>Ends this copy at once, after everything has been saved. Windows' usual way first lets every component tidy up, and
    /// that can go wrong for good: once a PDF was shown, the graphics driver waits for a thread that is already gone.</summary>
    public static void Leave()
    {
        try { FileMind.Core.AppSettings.Flush(); } catch (Exception) { }          // the end is sudden: nothing below this waits for the disk
        try { File.Delete(_note); } catch (Exception) { }
        TerminateProcess(GetCurrentProcess(), 0);
    }

    /// <summary>The other copy is gone and its place is ours.</summary>
    private static bool Mine(int wait)
    {
        try { if (!_single!.WaitOne(wait)) return false; }
        catch (AbandonedMutexException) { /* it ended without giving the place back: ours now */ }
        Note("");
        return true;
    }

    // Who runs, and when that process began: a number alone may belong to another program by now.
    private static void Note(string state)
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            File.WriteAllText(_note, $"{me.Id}|{me.StartTime.ToFileTimeUtc()}|{state}");
        }
        catch (Exception ex) { App.Log("start", ex, ex.Message); }
    }

    private static (int Pid, bool Closing) Running()
    {
        try
        {
            var parts = File.ReadAllText(_note).Split('|');
            var pid = int.Parse(parts[0]);
            return Began(pid) == long.Parse(parts[1]) ? (pid, parts[2] == Closing) : (0, false);
        }
        catch (Exception) { return (0, false); }
    }

    private static long Began(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return 0;
        try { return GetProcessTimes(h, out var began, out _, out _, out _) ? began : 0; }
        finally { CloseHandle(h); }
    }

    /// <summary>A File Mind that has already ended for Windows, and yet is still there.</summary>
    private static int Leftover()
    {
        foreach (var p in Process.GetProcessesByName("FileMind"))
        {
            using (p)
            {
                var h = OpenProcess(0x1000, false, p.Id);
                if (h == 0) continue;
                var ended = GetExitCodeProcess(h, out var code) && code != 259;
                CloseHandle(h);
                if (ended) return p.Id;
            }
        }
        return 0;
    }

    private static void End(int pid)
    {
        var h = OpenProcess(0x100001, false, pid);
        if (h == 0) return;
        TerminateProcess(h, 1);
        WaitForSingleObject(h, 5000);
        CloseHandle(h);
    }

    private static List<nint> Windows(int pid)
    {
        var found = new List<nint>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var owner);
            var name = new StringBuilder(64);
            if (owner == pid && GetClassName(h, name, 64) > 0 && name.ToString() == "WinUIDesktopWin32WindowClass") found.Add(h);
            return true;
        }, 0);
        return found;
    }

    private static bool Answers(nint window) => SendMessageTimeout(window, 0, 0, 0, 0x2 /* not if it hangs */, 300, out _) != 0;

    private static void Front(List<nint> windows)
    {
        if (windows.FirstOrDefault(IsWindowVisible) is not (not 0 and var h)) return;      // in the tray: it shows itself
        ShowWindow(h, IsIconic(h) ? 9 /* restore */ : 5 /* show */);
        SetForegroundWindow(h);
    }

    private static bool Ask() =>
        MessageBox(0, "File Mind is open but does not answer. End it and open it again?", "File Mind", 0x4 | 0x30 | 0x10000) == 6;

    private delegate bool Each(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int how);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SendMessageTimeout(nint window, uint message, nint w, nint l, uint how, uint wait, out nint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(nint owner, string text, string title, uint how);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(nint process, out long began, out long ended, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint process, out uint code);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint process, uint code);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint wait);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
}
