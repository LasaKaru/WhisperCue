using System.Diagnostics;
using System.IO;
using System.Text;
using NAudio.Wave;

namespace HelaO2WhisperCue.Services;

public enum CheckStatus
{
    Pass,
    Warn,
    Fail,
    Skip,
}

public sealed record CheckResult(string Name, CheckStatus Status, string Detail, double Seconds = 0)
{
    public string Icon => Status switch { CheckStatus.Pass => "✔", CheckStatus.Warn => "⚠", CheckStatus.Fail => "✖", _ => "–" };
}

public sealed record SystemCheckOptions(
    string WhisperModelPath, string LlmModelPath, int Threads, int GpuLayers, int ContextSize, string KvCacheType,
    string SampleWavPath, string CacheDirectory);

/// <summary>
/// Pre-interview system check: is this PC ready? Runs the real pipeline on a short recorded question:
/// Whisper transcribes it, the language model answers it, the warm cache is saved and restored, settings
/// encryption works. Used by the "Run system check" button and by the Windows CI build (--selftest).
/// </summary>
public sealed class SystemCheck
{
    private const string SampleCv = """
        Alex Silva - Software Engineer
        EXPERIENCE
        Contoso Retail - Software Engineer (2021 - present)
        - Built REST APIs in ASP.NET Core and SQL Server for the order system.
        - Fixed a deadlock in the nightly stock sync job, cutting failures to zero.
        SKILLS
        C#, .NET, SQL Server, Azure
        """;

    private readonly WhisperTranscriptionService _whisper;
    private readonly LocalLlmService _llm;

    public SystemCheck(WhisperTranscriptionService whisper, LocalLlmService llm)
    {
        _whisper = whisper;
        _llm = llm;
    }

    public async Task<IReadOnlyList<CheckResult>> RunAsync(SystemCheckOptions o, Action<CheckResult>? progress, CancellationToken ct)
    {
        var results = new List<CheckResult>();
        void Add(CheckResult r)
        {
            results.Add(r);
            progress?.Invoke(r);
        }

        // 1. Windows: screen-share exclusion needs Windows 10 version 2004 (build 19041) or later.
        var os = Environment.OSVersion.Version;
        Add(!OperatingSystem.IsWindows()
            ? new CheckResult("Windows", CheckStatus.Skip, $"Not Windows ({Environment.OSVersion})")
            : os.Build >= 19041
                ? new CheckResult("Windows", CheckStatus.Pass, $"Windows build {os.Build}: hiding from screen share is supported")
                : new CheckResult("Windows", CheckStatus.Warn, $"Windows build {os.Build}: older than 2004, the overlay shows as a black box in screen shares"));

        // 2. CPU and memory.
        bool avx2 = System.Runtime.Intrinsics.X86.Avx2.IsSupported;
        Add(new CheckResult("Processor", avx2 ? CheckStatus.Pass : CheckStatus.Warn,
            $"{Environment.ProcessorCount} logical cores, AVX2 {(avx2 ? "yes" : "NO: answers will be slow; try the Fastest profile")}"));
        double ramGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0;
        Add(new CheckResult("Memory", ramGb >= 7.5 ? CheckStatus.Pass : ramGb >= 5.5 ? CheckStatus.Warn : CheckStatus.Fail,
            $"{ramGb:0.0} GB RAM{(ramGb < 7.5 ? ": close other apps, or use the Fastest profile and Q4_0 cache" : string.Empty)}"));

        // 3. Models.
        bool whisperOk = CheckFile("Speech model", o.WhisperModelPath, Add);
        bool llmOk = CheckFile("Answer model", o.LlmModelPath, Add);

        // 4. Audio devices.
        try
        {
            int outputs = AudioCaptureService.GetRenderDevices().Count(d => d.Id.Length > 0 && d.Id != AudioCaptureHub.AllDevicesId);
            int mics = MicActivityMonitor.GetCaptureDevices().Count(d => d.Id.Length > 0);
            Add(new CheckResult("Speakers / headset", outputs > 0 ? CheckStatus.Pass : CheckStatus.Warn,
                outputs > 0 ? $"{outputs} output device(s): the interviewer can be heard" : "No active output device: plug in speakers or a headset"));
            Add(new CheckResult("Microphone", mics > 0 ? CheckStatus.Pass : CheckStatus.Warn,
                mics > 0 ? $"{mics} microphone(s): \"me vs them\" works" : "No microphone: voice detection and practice mode are off"));
        }
        catch (Exception ex)
        {
            Add(new CheckResult("Audio devices", CheckStatus.Warn, ex.Message));
        }

        // 5. Speech to text on a recorded question.
        string transcript = "Can you tell me about a time you solved a difficult technical problem?";
        if (whisperOk && File.Exists(o.SampleWavPath))
        {
            try
            {
                var sw = Stopwatch.StartNew();
                await _whisper.LoadAsync(o.WhisperModelPath, o.Threads, string.Empty, ct);
                double load = sw.Elapsed.TotalSeconds;
                sw.Restart();
                string heard = await _whisper.TranscribeAsync(ReadWav16kMono(o.SampleWavPath), ct);
                double stt = sw.Elapsed.TotalSeconds;
                bool ok = heard.Contains("difficult", StringComparison.OrdinalIgnoreCase) && heard.Contains("problem", StringComparison.OrdinalIgnoreCase);
                if (ok) transcript = heard;
                Add(new CheckResult("Speech to text", ok ? (stt < 2.5 ? CheckStatus.Pass : CheckStatus.Warn) : CheckStatus.Fail,
                    $"Heard \"{heard}\" in {stt:0.0} s (model load {load:0.0} s){(stt >= 2.5 ? ": slow; try the Fast profile or a GPU build" : string.Empty)}", stt));
            }
            catch (Exception ex)
            {
                Add(new CheckResult("Speech to text", CheckStatus.Fail, Short(ex)));
            }
        }
        else
        {
            Add(new CheckResult("Speech to text", CheckStatus.Skip, whisperOk ? "Sample audio missing" : "Speech model missing"));
        }

        // 6. Answer generation (sample CV in a temporary cache, so the user's own cache is untouched).
        if (llmOk)
        {
            string? userCacheDir = _llm.DiskCacheDirectory;
            try
            {
                _llm.DiskCacheDirectory = o.CacheDirectory;
                var sw = Stopwatch.StartNew();
                await _llm.LoadAsync(new LlmLoadOptions(o.LlmModelPath, o.ContextSize, o.Threads, o.GpuLayers, o.KvCacheType), ct);
                double load = sw.Elapsed.TotalSeconds;
                string system = PromptBuilder.BuildSystemPrompt(SampleCv, "Software Engineer: C#, .NET, SQL Server.", string.Empty);
                sw.Restart();
                await _llm.WarmupAsync(system, ct);
                double warm = sw.Elapsed.TotalSeconds;

                var parser = new DualResponseParser();
                var stats = await _llm.GenerateAsync(system, transcript, 160, 0.2f, piece => parser.Append(piece), ct);
                var (quick, _) = parser.Complete();
                double tps = stats.GeneratedTokens / Math.Max(0.01, (stats.Total - stats.TimeToFirstToken).TotalSeconds);
                double first = stats.TimeToFirstToken.TotalSeconds;
                Add(new CheckResult("Answer", quick.Length == 0 ? CheckStatus.Fail : first < 3 ? CheckStatus.Pass : CheckStatus.Warn,
                    quick.Length == 0
                        ? "The model produced no answer"
                        : $"First word in {first:0.0} s, {tps:0} tokens/s (load {load:0.0} s, warm-up {warm:0.0} s){(first >= 3 ? ": slow; try the Fast profile or a GPU build" : string.Empty)}. \"{Short(quick, 110)}\"",
                    first));

                // 7. Warm cache: forget it, then it must come back from disk.
                await _llm.InvalidatePrefixAsync();
                sw.Restart();
                await _llm.WarmupAsync(system, ct);
                double restore = sw.Elapsed.TotalSeconds;
                Add(new CheckResult("Saved warm cache", _llm.LastWarmupSource == "disk" ? CheckStatus.Pass : CheckStatus.Warn,
                    _llm.LastWarmupSource == "disk"
                        ? $"Restored in {restore:0.00} s instead of {warm:0.0} s ({_llm.KvCacheMegabytes:0} MB {o.KvCacheType} cache)"
                        : $"Couldn't restore from disk (recomputed in {restore:0.0} s)", restore));
                await _llm.InvalidatePrefixAsync(); // next real answer re-warms the user's own CV (from its saved cache)
            }
            catch (Exception ex)
            {
                Add(new CheckResult("Answer", CheckStatus.Fail, Short(ex)));
            }
            finally
            {
                _llm.DiskCacheDirectory = userCacheDir;
                LocalLlmService.ClearDiskCache(o.CacheDirectory);
            }
        }
        else
        {
            Add(new CheckResult("Answer", CheckStatus.Skip, "Answer model missing"));
        }

        // 8. Settings encryption.
        if (SecureStore.IsAvailable)
        {
            try
            {
                bool ok = SecureStore.Unprotect(SecureStore.Protect("check")) == "check";
                Add(new CheckResult("Settings encryption", ok ? CheckStatus.Pass : CheckStatus.Fail, ok ? "Your CV is stored encrypted for this Windows user" : "Round trip failed"));
            }
            catch (Exception ex)
            {
                Add(new CheckResult("Settings encryption", CheckStatus.Warn, Short(ex)));
            }
        }
        else
        {
            Add(new CheckResult("Settings encryption", CheckStatus.Skip, "Only available on Windows"));
        }
        return results;
    }

    public static string ToMarkdown(IReadOnlyList<CheckResult> results, string title)
    {
        var sb = new StringBuilder($"# {title}\n\n| | Check | Result |\n|---|---|---|\n");
        foreach (var r in results) sb.AppendLine($"| {r.Icon} | {r.Name} | {r.Detail.Replace("|", "/")} |");
        int fails = results.Count(r => r.Status == CheckStatus.Fail), warns = results.Count(r => r.Status == CheckStatus.Warn);
        sb.AppendLine().AppendLine(fails > 0 ? $"**{fails} problem(s) to fix.**" : warns > 0 ? $"Ready, with {warns} warning(s)." : "**All good: ready for the interview.**");
        return sb.ToString();
    }

    private static bool CheckFile(string name, string path, Action<CheckResult> add)
    {
        if (File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024)
        {
            add(new CheckResult(name, CheckStatus.Pass, $"{Path.GetFileName(path)} ({new FileInfo(path).Length / 1048576} MB)"));
            return true;
        }
        add(new CheckResult(name, CheckStatus.Fail, $"Not found: {path}. Run download-models.ps1 (or the Start-menu \"Download or change AI models\")."));
        return false;
    }

    private static float[] ReadWav16kMono(string path)
    {
        using var reader = new WaveFileReader(path);
        if (reader.WaveFormat.SampleRate != 16000 || reader.WaveFormat.Channels != 1 || reader.WaveFormat.BitsPerSample != 16)
            throw new InvalidDataException("Sample must be 16 kHz mono 16-bit");
        var bytes = new byte[reader.Length];
        int read = reader.Read(bytes, 0, bytes.Length);
        var samples = new float[read / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return samples;
    }

    private static string Short(Exception ex) => Short($"{ex.GetType().Name}: {ex.Message}", 200);

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
