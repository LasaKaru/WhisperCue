using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>"Run system check" before an interview.</summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<CheckResult> SystemCheckResults { get; } = new();

    [ObservableProperty] private bool _isCheckingSystem;
    [ObservableProperty] private string _systemCheckSummary = "Run this before an interview: it tests your speakers, microphone, models and speed on a recorded question.";

    public SystemCheckOptions BuildSystemCheckOptions() => new(
        AppSettings.ResolvePath(WhisperModelPath), AppSettings.ResolvePath(LlmModelPath),
        Math.Clamp(CpuThreads, 1, Environment.ProcessorCount), GpuLayerCount, ContextSize, KvCacheType,
        Path.Combine(AppContext.BaseDirectory, "Assets", "selftest-question.wav"),
        Path.Combine(AppSettings.SettingsDirectory, "cache", "system-check"));

    [RelayCommand]
    private async Task RunSystemCheckAsync()
    {
        if (IsCheckingSystem) return;
        if (IsListening)
        {
            SystemCheckSummary = "Stop listening first: the check uses the same models.";
            return;
        }
        IsCheckingSystem = true;
        SystemCheckResults.Clear();
        SystemCheckSummary = "Checking… (first run loads the models: up to a minute)";
        try
        {
            var check = new SystemCheck(_whisper, _llm);
            var results = await check.RunAsync(BuildSystemCheckOptions(), r => Ui(() => SystemCheckResults.Add(r)), _lifetime.Token);
            int fails = results.Count(r => r.Status == CheckStatus.Fail), warns = results.Count(r => r.Status == CheckStatus.Warn);
            SystemCheckSummary = fails > 0 ? $"✖ {fails} problem(s) to fix (see below)."
                : warns > 0 ? $"⚠ Ready, with {warns} warning(s)."
                : "✔ All good: ready for the interview.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SystemCheckSummary = $"Check stopped: {ex.Message}";
        }
        finally
        {
            IsCheckingSystem = false;
        }
    }

    [RelayCommand]
    private void CopySystemCheck()
    {
        if (SystemCheckResults.Count == 0) return;
        CopyToClipboard(SystemCheck.ToMarkdown(SystemCheckResults.ToList(), $"WhisperCue {AppVersion} ({BuildFlavor}) system check"));
    }
}
