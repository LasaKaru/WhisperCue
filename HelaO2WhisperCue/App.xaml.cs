using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.ViewModels;

namespace HelaO2WhisperCue;

public partial class App : Application
{
    private static readonly string CrashLogPath = Path.Combine(AppSettings.SettingsDirectory, "error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogException(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogException(ex);
        };

        var settings = AppSettings.Load();
        var viewModel = new MainViewModel(settings);
        var window = new MainWindow(viewModel, settings);
        MainWindow = window;
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogException(e.Exception);
        // Keep the overlay alive during a call: report instead of crashing.
        if (MainWindow?.DataContext is MainViewModel vm)
        {
            vm.StatusDetail = $"Unexpected error (logged): {e.Exception.Message}";
        }
        e.Handled = true;
    }

    private static void LogException(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);
            File.AppendAllText(CrashLogPath, $"[{DateTime.Now:O}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        Debug.WriteLine(ex);
    }
}
