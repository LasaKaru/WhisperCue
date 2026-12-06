using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HelaO2WhisperCue.Models;

/// <summary>User settings persisted to %LocalAppData%\HelaO2WhisperCue\settings.json.</summary>
public sealed class AppSettings
{
    public const string DefaultWhisperModel = @"Models\ggml-base.en.bin";
    public const string DefaultLlmModel = @"Models\qwen2.5-3b-instruct-q4_k_m.gguf";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    // ----- Content -----
    public string CvText { get; set; } = string.Empty;
    public string JobDescriptionText { get; set; } = string.Empty;
    /// <summary>Optional extra guidance: my name, preferred tone, salary expectations, notice period...</summary>
    public string ExtraNotes { get; set; } = string.Empty;

    // ----- Audio -----
    /// <summary>WASAPI render endpoint id. "*all*" = every output device (default), empty = system default only.</summary>
    public string AudioDeviceId { get; set; } = Services.AudioCaptureHub.AllDevicesId;
    public double SilenceThreshold { get; set; } = 0.015;
    public int PauseTriggerMs { get; set; } = 700;
    public int MinSpeechMs { get; set; } = 900;
    public bool LivePartials { get; set; } = true;

    // ----- Turn taking ("me vs them", unfinished questions)
    /// <summary>Watch the microphone to know when I am speaking (voice activity only, nothing is recorded).</summary>
    public bool DetectMyVoice { get; set; } = true;
    /// <summary>Capture endpoint id. Empty = the default communications microphone.</summary>
    public string MicDeviceId { get; set; } = string.Empty;
    public double MicThreshold { get; set; } = 0.02;
    /// <summary>Wait a little longer when a question sounds unfinished ("Tell me about a time when you...").</summary>
    public bool WaitForCompleteQuestions { get; set; } = true;
    public int ExtraWaitMs { get; set; } = 1500;

    // ----- Models -----
    public string WhisperModelPath { get; set; } = DefaultWhisperModel;
    public string LlmModelPath { get; set; } = DefaultLlmModel;
    public int CpuThreads { get; set; } = Math.Max(2, Environment.ProcessorCount / 2);
    public int MaxTokens { get; set; } = 280;
    public int ContextSize { get; set; } = 4096;
#if GPU_BUILD
    public int GpuLayerCount { get; set; } = 99; // GPU build: offload the whole model
#else
    public int GpuLayerCount { get; set; } = 0;
#endif
    public double Temperature { get; set; } = 0.2;
    public int HistoryTurns { get; set; } = 1;

    // ----- Behaviour -----
    public bool AutoAnswer { get; set; } = true;
    public bool SmartFilter { get; set; } = true;

    // ----- Window -----
    public bool InvisibleMode { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public bool HideFromTaskbar { get; set; } = false;
    public double Opacity { get; set; } = 0.95;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 780;
    public double WindowHeight { get; set; } = 640;

    [JsonIgnore]
    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HelaO2WhisperCue");

    [JsonIgnore]
    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Normalize();
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Corrupt or unreadable settings: keep a backup and start fresh.
            try { File.Copy(SettingsPath, SettingsPath + ".bak", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        var fresh = new AppSettings();
        fresh.Normalize();
        return fresh;
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(SettingsDirectory);
        string tmp = SettingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    /// <summary>Clamp every value into a sane range.</summary>
    public void Normalize()
    {
        CvText ??= string.Empty;
        JobDescriptionText ??= string.Empty;
        ExtraNotes ??= string.Empty;
        AudioDeviceId ??= string.Empty;
        MicDeviceId ??= string.Empty;
        MicThreshold = Math.Clamp(double.IsFinite(MicThreshold) ? MicThreshold : 0.02, 0.002, 0.2);
        ExtraWaitMs = Math.Clamp(ExtraWaitMs, 300, 4000);
        if (string.IsNullOrWhiteSpace(WhisperModelPath)) WhisperModelPath = DefaultWhisperModel;
        if (string.IsNullOrWhiteSpace(LlmModelPath)) LlmModelPath = DefaultLlmModel;

        SilenceThreshold = Math.Clamp(double.IsFinite(SilenceThreshold) ? SilenceThreshold : 0.015, 0.001, 0.2);
        PauseTriggerMs = Math.Clamp(PauseTriggerMs, 500, 4000);
        MinSpeechMs = Math.Clamp(MinSpeechMs, 200, 5000);
        CpuThreads = Math.Clamp(CpuThreads, 1, Math.Max(1, Environment.ProcessorCount));
        MaxTokens = Math.Clamp(MaxTokens, 64, 1024);
        ContextSize = Math.Clamp(ContextSize, 2048, 32768);
        GpuLayerCount = Math.Clamp(GpuLayerCount, 0, 999);
        Temperature = Math.Clamp(double.IsFinite(Temperature) ? Temperature : 0.2, 0.0, 1.5);
        HistoryTurns = Math.Clamp(HistoryTurns, 0, 6);
        Opacity = Math.Clamp(double.IsFinite(Opacity) ? Opacity : 0.95, 0.4, 1.0);
        WindowWidth = Math.Clamp(double.IsFinite(WindowWidth) ? WindowWidth : 780, 420, 4000);
        WindowHeight = Math.Clamp(double.IsFinite(WindowHeight) ? WindowHeight : 640, 360, 4000);
    }

    /// <summary>Resolve a model path that may be relative to the application folder.</summary>
    public static string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return Path.IsPathRooted(expanded) ? expanded : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, expanded));
    }
}
