using Avalonia;
using System;

namespace Swash.App;

/// <summary>
/// Process entry. A second launch forwards its PDF paths to the window already
/// open and returns before Avalonia starts.
/// </summary>
sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (!SingleInstance.ClaimOrForward(args))
            return;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            SingleInstance.Release();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
