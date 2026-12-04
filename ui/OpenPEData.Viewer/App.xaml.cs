using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OpenPEData.Viewer;

public partial class App : Application
{
    /// <summary>Started with an output option (--screen-png, --screen-windows, --dump, --snapshot,
    /// --settings-snapshot): no message boxes; errors go to stderr and end the viewer with exit code 1.</summary>
    public static readonly bool Batch = Environment.GetCommandLineArgs()
        .Any(a => a is "--screen-png" or "--screen-windows" or "--dump" or "--snapshot" or "--settings-snapshot");

    /// <summary>Command line run: writes the error to stderr and ends the viewer with exit code 1.</summary>
    public static void BatchFail(string text)
    {
        Console.Error.WriteLine(text);
        Current?.Shutdown(1);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (Batch)
        {
            // no error dialog of the viewer or of Windows for a command line run
            DispatcherUnhandledException += (_, ex) =>
            {
                ex.Handled = true;
                BatchFail(ex.Exception.ToString());
            };
            AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            {
                Console.Error.WriteLine(ex.ExceptionObject.ToString());
                Environment.Exit(1);
            };
            TaskScheduler.UnobservedTaskException += (_, ex) => ex.SetObserved();
        }
        // Snapshots and sessions without a GPU desktop (Remote Desktop, locked console) need software rendering.
        if (e.Args.Contains("--snapshot") || Environment.GetEnvironmentVariable("OPENPEDATA_SOFTWARE_RENDER") == "1"
            || ViewerSettings.Current.SoftwareRendering)
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);
    }
}
