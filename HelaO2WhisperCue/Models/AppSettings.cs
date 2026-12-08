using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.Models;

/// <summary>
/// User settings, saved to %LocalAppData%\HelaO2WhisperCue. On Windows the file is encrypted for the current
/// Windows user (DPAPI, settings.dat) because it contains the CV; settings.json is the plain fallback.
/// </summary>
public sealed class AppSettings
{
    public const string DefaultWhisperModel = @"Models\ggml-base.en.bin";
    public const string DefaultLlmModel = @"Models\qwen2.5-3b-instruct-q4_k_m.gguf";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        // WindowLeft/Top are NaN until the window has been moved once; plain JSON can't hold NaN.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    // ----- Content: one profile per job application -----
    public List<JobProfile> Profiles { get; set; } = new();
    public int ActiveProfileIndex { get; set; }

    // Older versions stored a single CV/JD here; migrated into Profiles on load.
    public string CvText { get; set; } = string.Empty;
    public string JobDescriptionText { get; set; } = string.Empty;
    public string ExtraNotes { get; set; } = string.Empty;

    [JsonIgnore]
    public JobProfile ActiveProfile => Profiles[Math.Clamp(ActiveProfileIndex, 0, Profiles.Count - 1)];

    // ----- Answers -----
    /// <summary>Short / Normal / Detailed.</summary>
    public string AnswerLength { get; set; } = "Normal";
    /// <summary>Professional / Friendly / Simple (for non-technical interviewers).</summary>
    public string AnswerTone { get; set; } = "Professional";
    /// <summary>
    /// Repeat the most relevant CV card next to each question. Measured with a real CV: without it the 3B model
    /// claimed experience at the hiring employer and invented tools at three companies; with it answers stayed grounded.
    /// Costs ~1-2 s more before the first word on a 4-core CPU, much less on a GPU.
    /// </summary>
    public bool UseFactCards { get; set; } = true;
    /// <summary>
    /// Answer textbook technical questions ("What is a deadlock?", "Reverse a linked list") instantly from the
    /// built-in expert answers, and give the model that reference for any other question on those topics.
    /// </summary>
    public bool UseTechAnswers { get; set; } = true;

    // ----- Appearance -----
    public double QuickFontSize { get; set; } = 16;
    public bool CompactMode { get; set; } = false;
    public bool Teleprompter { get; set; } = false;
    public double TeleprompterSpeed { get; set; } = 1.0;
    public bool ShowSplash { get; set; } = true;

    // ----- Privacy -----
    public bool EncryptSettings { get; set; } = true;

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
    /// <summary>
    /// You are done answering after this much silence. Until then (thinking pauses included) only a clear new
    /// question from the interviewer replaces the answer on screen.
    /// </summary>
    public int AnsweringQuietMs { get; set; } = 4000;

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

    // ----- Memory & cache -----
    /// <summary>Precision of the KV cache (the warmed CV + job): F16, Q8_0 (half the memory) or Q4_0 (a quarter).</summary>
    public string KvCacheType { get; set; } = "Q8_0";
    /// <summary>Save the warmed cache to disk so the next start skips warm-up.</summary>
    public bool KeepWarmCacheOnDisk { get; set; } = true;
    /// <summary>Lock the model weights in RAM so Windows can't page them out during a call.</summary>
    public bool LockModelInRam { get; set; } = false;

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

    [JsonIgnore]
    public static string WarmCacheDirectory => Path.Combine(SettingsDirectory, "cache");

    [JsonIgnore]
    public static string EncryptedSettingsPath => Path.Combine(SettingsDirectory, "settings.dat");

    public static AppSettings Load()
    {
        foreach (string path in new[] { EncryptedSettingsPath, SettingsPath })
        {
            try
            {
                if (!File.Exists(path)) continue;
                string json = path == EncryptedSettingsPath
                    ? SecureStore.Unprotect(File.ReadAllBytes(path))
                    : File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is null) continue;
                loaded.Normalize();
                return loaded;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException
                                           or System.Security.Cryptography.CryptographicException or PlatformNotSupportedException)
            {
                // Corrupt or unreadable: keep a backup and try the next source.
                try { File.Copy(path, path + ".bak", overwrite: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        var fresh = new AppSettings();
        fresh.Normalize();
        return fresh;
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(SettingsDirectory);
        string json = JsonSerializer.Serialize(this, JsonOptions);

        if (EncryptSettings && SecureStore.IsAvailable)
        {
            string tmp = EncryptedSettingsPath + ".tmp";
            File.WriteAllBytes(tmp, SecureStore.Protect(json));
            File.Move(tmp, EncryptedSettingsPath, overwrite: true);
            // Don't leave the CV in plain text next to the encrypted copy.
            if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
        }
        else
        {
            string tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, SettingsPath, overwrite: true);
            if (File.Exists(EncryptedSettingsPath)) File.Delete(EncryptedSettingsPath);
        }
    }

    /// <summary>Clamp every value into a sane range.</summary>
    public void Normalize()
    {
        CvText ??= string.Empty;
        JobDescriptionText ??= string.Empty;
        ExtraNotes ??= string.Empty;
        Profiles ??= new List<JobProfile>();
        if (Profiles.Count == 0)
        {
            // First run, or migrating from the single-CV version.
            Profiles.Add(new JobProfile { Name = "My interview", CvText = CvText, JobDescriptionText = JobDescriptionText, ExtraNotes = ExtraNotes });
        }
        CvText = JobDescriptionText = ExtraNotes = string.Empty;
        foreach (var p in Profiles)
        {
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? "My interview" : p.Name.Trim();
            p.CvText ??= string.Empty;
            p.JobDescriptionText ??= string.Empty;
            p.ExtraNotes ??= string.Empty;
            p.Stories ??= new List<Story>();
            p.PreparedAnswers ??= new List<PreparedAnswer>();
        }
        ActiveProfileIndex = Math.Clamp(ActiveProfileIndex, 0, Profiles.Count - 1);
        if (AnswerLength is not ("Short" or "Normal" or "Detailed")) AnswerLength = "Normal";
        if (KvCacheType is not ("F16" or "Q8_0" or "Q4_0")) KvCacheType = "Q8_0";
        if (AnswerTone is not ("Professional" or "Friendly" or "Simple")) AnswerTone = "Professional";
        QuickFontSize = Math.Clamp(double.IsFinite(QuickFontSize) ? QuickFontSize : 16, 11, 32);
        TeleprompterSpeed = Math.Clamp(double.IsFinite(TeleprompterSpeed) ? TeleprompterSpeed : 1, 0.25, 4);
        AudioDeviceId ??= string.Empty;
        MicDeviceId ??= string.Empty;
        MicThreshold = Math.Clamp(double.IsFinite(MicThreshold) ? MicThreshold : 0.02, 0.002, 0.2);
        ExtraWaitMs = Math.Clamp(ExtraWaitMs, 300, 4000);
        AnsweringQuietMs = Math.Clamp(AnsweringQuietMs, 1500, 10000);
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
