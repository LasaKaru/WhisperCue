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

        // --selftest <report.md>: run the system check without a window (used by the Windows CI build).
        int selfTestArg = Array.IndexOf(e.Args, "--selftest");
        if (selfTestArg >= 0)
        {
            string report = selfTestArg + 1 < e.Args.Length ? e.Args[selfTestArg + 1] : "selftest.md";
            _ = RunSelfTestAsync(report);
            return;
        }

        // --screenshot <folder>: render demo screens (no user data) for the docs and the Windows CI check.
        int shotArg = Array.IndexOf(e.Args, "--screenshot");
        string? screenshotDir = shotArg >= 0 && shotArg + 1 < e.Args.Length ? e.Args[shotArg + 1] : null;

        var settings = screenshotDir is null ? AppSettings.Load() : CreateDemoSettings();
        var viewModel = new MainViewModel(settings);
        var window = new MainWindow(viewModel, settings) { ScreenshotDirectory = screenshotDir };
        MainWindow = window;
        window.Show();
    }

    private static async Task RunSelfTestAsync(string reportPath)
    {
        int exitCode = 1;
        try
        {
            var defaults = CreateDemoSettings();
            var whisper = new Services.WhisperTranscriptionService();
            var llm = new Services.LocalLlmService();
            var options = new Services.SystemCheckOptions(
                AppSettings.ResolvePath(defaults.WhisperModelPath), AppSettings.ResolvePath(defaults.LlmModelPath),
                defaults.CpuThreads, defaults.GpuLayerCount, defaults.ContextSize, defaults.KvCacheType,
                Path.Combine(AppContext.BaseDirectory, "Assets", "selftest-question.wav"),
                Path.Combine(Path.GetTempPath(), "whispercue-selftest-cache"));
            var results = await new Services.SystemCheck(whisper, llm).RunAsync(options, null, CancellationToken.None);
            string version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
            File.WriteAllText(reportPath, Services.SystemCheck.ToMarkdown(results, $"WhisperCue {version} self-test on {Environment.MachineName}"));
            exitCode = results.Any(r => r.Status == Services.CheckStatus.Fail) ? 2 : 0;
            llm.Dispose();
            await whisper.DisposeAsync();
        }
        catch (Exception ex)
        {
            File.WriteAllText(reportPath, $"# Self-test crashed\n\n```\n{ex}\n```\n");
        }
        Environment.Exit(exitCode);
    }

    private static AppSettings CreateDemoSettings()
    {
        var settings = new AppSettings { InvisibleMode = false, Opacity = 1, WindowWidth = 900, WindowHeight = 700, ShowSplash = true };
        settings.Normalize();
        return settings;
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
