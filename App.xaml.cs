using System.Windows;
using System.Windows.Threading;
using VideoRenamer.Core;

namespace VideoRenamer;

public partial class App : Application
{
    SingleInstance? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        var paths = e.Args.Where(a => Directory.Exists(a) || Batch.IsVideo(a)).Select(Path.GetFullPath).ToList();
        instance = new SingleInstance();
        if (!instance.IsFirst && SingleInstance.SendToRunning(string.Join("\n", paths)))
        {
            // The open window brings itself forward and adds these files.
            Shutdown();
            return;
        }

        // Every unexpected error is written to the log instead of silently crashing.
        DispatcherUnhandledException += (_, ex) =>
        {
            AppLog.Error("Unhandled error", ex.Exception);
            MessageBox.Show($"Something went wrong:\n\n{ex.Exception.Message}\n\nDetails were saved to the log (⋯ menu > Log folder).",
                "Video Renamer", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => AppLog.Error("Fatal error", ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { AppLog.Error("Background error", ex.Exception); ex.SetObserved(); };

        base.OnStartup(e);
        AppLog.Cleanup();
        AppLog.Info($"Started version {typeof(App).Assembly.GetName().Version}");

        var settings = AppSettings.Load();
        ApplyTheme(settings.Theme);
        var w = new MainWindow(settings);
        MainWindow = w;
        w.Show();
        if (instance.IsFirst)
        {
            instance.MessageReceived += msg => Dispatcher.BeginInvoke(() =>
                w.BringToFrontAndAdd(msg.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            instance.StartListening();
        }
        if (paths.Count > 0) w.Dispatcher.BeginInvoke(() => w.AddSources(paths), DispatcherPriority.ApplicationIdle);
    }

    public static void ApplyTheme(string theme) => DaisyTheme.Apply(theme);

    protected override void OnExit(ExitEventArgs e)
    {
        DaisyTheme.Stop();
        instance?.Dispose();
        AppLog.Info("Closed");
        base.OnExit(e);
    }
}
