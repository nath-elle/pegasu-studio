using System;
using System.IO;
using System.Windows;

namespace PegasuStudio;

public partial class App : System.Windows.Application
{
    private static bool _reporting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AssetLibrary.Start();
        Exit += (_, _) => AssetLibrary.ForgetImports();
        if (e.Args.Length == 2 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SelfTest.Run(this, e.Args[1]);
            return;
        }
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
            if (_reporting) return;
            _reporting = true;
            MessageBox.Show(L.T("Algo deu errado. O erro foi anotado em pegasu-crash.log, ao lado do programa.\n\n",
                "Something went wrong. The error was written to pegasu-crash.log, next to the program.\n\n") + args.Exception.Message, "PEGASU Studio");
            _reporting = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log(args.ExceptionObject as Exception);
        new MainWindow().Show();
    }

    /// <summary>Gives the large buffers that were dropped back to Windows.</summary>
    public static void ReleaseMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
    }

    public static void Log(Exception? error)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "pegasu-crash.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} v{typeof(App).Assembly.GetName().Version}\n{error}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
