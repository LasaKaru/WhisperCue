using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>Appearance, click-through, About / credits and diagnostics.</summary>
public sealed partial class MainViewModel
{
    public const string CompanyName = "HelaO2";
    public const string WebsiteUrl = "https://helao2.com/";
    public const string SupportEmail = "support@helao2.com";

    public string AppVersion { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0";

    public string BuildFlavor { get; } =
#if GPU_CUDA
        "GPU (CUDA)";
#elif GPU_VULKAN
        "GPU (Vulkan)";
#else
        "CPU";
#endif

    [ObservableProperty] private double _quickFontSize;
    [ObservableProperty] private bool _compactMode;
    [ObservableProperty] private bool _teleprompter;
    [ObservableProperty] private double _teleprompterSpeed;
    [ObservableProperty] private bool _encryptSettings;
    /// <summary>Mouse clicks pass through the overlay (toggle with Ctrl+Shift+K).</summary>
    [ObservableProperty] private bool _isClickThrough;
    /// <summary>The setup drawer tab to show (0 = CV &amp; Job ... last = About).</summary>
    [ObservableProperty] private int _setupTabIndex;

    public double DeepFontSize => Math.Max(11, QuickFontSize - 2.5);

    /// <summary>True while an answer is being prepared or written: animates the HelaO2 pulse mark.</summary>
    public bool IsBusyThinking => Status is AppStatus.Thinking or AppStatus.Streaming or AppStatus.LoadingModels;

    partial void OnStatusChanged(AppStatus value) => OnPropertyChanged(nameof(IsBusyThinking));

    partial void OnQuickFontSizeChanged(double value) => OnPropertyChanged(nameof(DeepFontSize));

    [RelayCommand]
    private void ToggleClickThrough() => IsClickThrough = !IsClickThrough;

    [RelayCommand]
    private void OpenWebsite() => OpenUrl(WebsiteUrl);

    [RelayCommand]
    private void EmailSupport() =>
        OpenUrl($"mailto:{SupportEmail}?subject={Uri.EscapeDataString($"WhisperCue {AppVersion} support")}");

    [RelayCommand]
    private void EmailDevelopment() =>
        OpenUrl($"mailto:{SupportEmail}?subject={Uri.EscapeDataString("Custom development / freelancing enquiry")}");

    [RelayCommand]
    private void ShowAbout()
    {
        IsSetupOpen = true;
        SetupTabIndex = 9;
    }

    /// <summary>Copy version, settings (without the CV) and the latest errors, for a support email.</summary>
    [RelayCommand]
    private void CopyDiagnostics()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"WhisperCue {AppVersion} ({BuildFlavor}) by {CompanyName}");
        sb.AppendLine($"Windows: {Environment.OSVersion.VersionString}, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}");
        sb.AppendLine($"Profile: {SelectedProfile?.Name} | CV {CvText.Length} chars, {_factCards.Count} fact cards | JD {JobDescriptionText.Length} chars | stories {Stories.Count} | prepared {PreparedAnswers.Count}");
        sb.AppendLine($"Models: {WhisperModelPath} | {LlmModelPath} | threads {CpuThreads} | GPU layers {GpuLayerCount} | ctx {ContextSize}");
        sb.AppendLine($"Audio: {SelectedAudioDevice?.Name} | mic: {(DetectMyVoice ? SelectedMicDevice?.Name : "off")} | pause {PauseTriggerMs} ms | wait {ExtraWaitMs} ms");
        sb.AppendLine($"Status: {StatusText} | {StatusDetail}");
        string log = Path.Combine(AppSettings.SettingsDirectory, "error.log");
        if (File.Exists(log))
        {
            var lines = File.ReadAllLines(log);
            sb.AppendLine("--- last errors ---");
            foreach (var line in lines.Skip(Math.Max(0, lines.Length - 30))) sb.AppendLine(line);
        }
        CopyToClipboard(sb.ToString());
        StatusDetail = $"Diagnostics copied (no CV text). Paste them into an email to {SupportEmail}.";
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            StatusDetail = $"Couldn't open {url}: {ex.Message}";
        }
    }
}
