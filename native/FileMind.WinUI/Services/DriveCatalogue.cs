using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;

namespace FileMind;

internal static class DriveCatalogue
{
    public static string? Drive => Environment.GetEnvironmentVariable("FILEMIND_PORTABLE_DRIVE");
    public static string Home(string drive) => Path.Combine(drive + @"\", ".filemind-catalogue");
    private const string Marker = "catalogue-v1.txt";

    public static void Launch(string drive, bool index = false)
    {
        if (drive.Length != 2 || !char.IsAsciiLetter(drive[0]) || drive[1] != ':') throw new ArgumentException("Choose a mounted drive.");
        var volume = new DriveInfo(drive);
        if (!volume.IsReady || volume.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            string.Equals(drive, Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a writable non-system data drive.");
        var home = Home(drive);
        var marker = Path.Combine(home, Marker);
        if (!Directory.Exists(home))
        {
            Directory.CreateDirectory(home);
            using var created = File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created.Write(Guid.NewGuid().ToByteArray());
        }
        if (File.GetAttributes(home).HasFlag(FileAttributes.ReparsePoint) || !File.Exists(marker) || new FileInfo(marker).Length != 16)
            throw new IOException("The catalogue folder is not a File Mind drive catalogue.");
        var identity = File.ReadAllBytes(marker);
        if (identity.Length != 16) throw new IOException("Invalid catalogue marker.");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        start.Environment["FILEMIND_DRIVE_ID"] = Convert.ToHexString(identity);
        start.Environment["FILEMIND_NATIVE_HOME"] = home;
        start.Environment["FILEMIND_DATA"] = Path.Combine(home, "data");
        start.Environment["FILEMIND_INDEX_VOLUME"] = index ? "1" : "0";
        start.Environment["FILEMIND_PORTABLE_DRIVE"] = drive;
        start.Environment["FILEMIND_MODELS"] = AppRuntime.Current.Paths.Models;
        start.Environment["FILEMIND_RUNTIME"] = AppRuntime.Current.Paths.Runtime;
        Process.Start(start)?.Dispose();
    }

    public static void Changed(string drive, bool connected)
    {
        if (Drive is { } active)
        {
            if (!connected && string.Equals(active, drive, StringComparison.OrdinalIgnoreCase)) App.Quit(false);
            return;
        }
        App.Window?.DriveNotice(drive, connected);
    }
}

public sealed partial class MainWindow
{
    private readonly Dictionary<string,Button> devices = new();

    internal async void DriveNotice(string drive, bool connected)
    {
        if (devices.Remove(drive, out var old)) DriveList.Children.Remove(old);
        var name = new TextBlock { Text = drive + (connected ? " connected" : " disconnected"), TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis, MaxWidth = 178 };
        var button = new Button { HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
            Content = new StackPanel { Orientation = Microsoft.UI.Xaml.Controls.Orientation.Horizontal, Spacing = 9,
            Children = { new FontIcon { Glyph = "\uEDA2", FontSize = 16 }, name } } };
        devices[drive] = button;
        DriveList.Children.Add(button);
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(button);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1);
            fade.Duration = TimeSpan.FromMilliseconds(230);
            visual.StartAnimation("Opacity", fade);
        }
        if (!connected)
        {
            await Task.Delay(4000);
            if (devices.GetValueOrDefault(drive) == button) { devices.Remove(drive); DriveList.Children.Remove(button); }
            return;
        }
        var note = new TextBlock { Width = 255, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
            Text = "Index this trusted drive? A separate window stores the index, previews and logs on this drive. Existing local records stay local. Quit that window before ejecting." };
        var open = new Button { Content = "Open drive catalogue" };
        var index = new Button { Content = "Index entire drive" };
        var flyout = new Flyout { Content = new StackPanel { Spacing = 10, Children = { note, index, open } } };
        button.Flyout = flyout;
        void Launch(bool all)
        {
            if (devices.GetValueOrDefault(drive) != button) return;
            try { DriveCatalogue.Launch(drive, all); flyout.Hide(); }
            catch (Exception) { note.Text = "Could not open this catalogue. Check drive access and free space."; }
        }
        index.Click += (_, _) => Launch(true);
        open.Click += (_, _) => Launch(false);
        try
        {
            var label = await Task.Run(() => new DriveInfo(drive).VolumeLabel);
            if (devices.GetValueOrDefault(drive) == button) name.Text = $"{drive}  {(string.IsNullOrWhiteSpace(label) ? "External drive" : label)}";
        }
        catch (Exception) { }
    }
}
