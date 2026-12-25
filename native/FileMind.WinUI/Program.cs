using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace FileMind;

/// <summary>The same program in two roles: the app, or (started by the app itself) the quiet helper that reads the words in pictures.</summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [PictureReader.Role]) { PictureReader.Serve(); return; }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(start =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }
}
