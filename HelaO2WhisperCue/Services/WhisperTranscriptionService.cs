using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Whisper.net;

namespace HelaO2WhisperCue.Services;

/// <summary>
/// Offline speech-to-text with whisper.cpp (Whisper.net). The model is loaded once; a single
/// processor is reused and access is serialised because whisper contexts are not thread-safe.
/// </summary>
public sealed partial class WhisperTranscriptionService : IAsyncDisposable
{
    private static readonly HashSet<string> HallucinationPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "you", "thank you", "thank you.", "thanks.", "thanks for watching!", "thanks for watching.",
        "thank you for watching.", "thank you for watching!", "bye.", "bye!", "okay.", "ok.", ".", "..", "...",
        "subtitles by the amara.org community", "please subscribe.",
    };

    /// <summary>
    /// Whisper always encodes a 30 s window (1500 frames), even for a 4 s question. A 768-frame window covers
    /// 15.3 s of audio and halves transcription time with no measurable accuracy loss on interview questions
    /// (512 started to drop words). Longer utterances use the full window.
    /// </summary>
    private const int FastAudioContext = 768;
    private const int FastWindowSamples = AudioCaptureService.TargetSampleRate * 15;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _partialGate = new(1, 1);
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private WhisperProcessor? _fastProcessor;
    // Live previews run on their own whisper state so they never make the final transcript wait, and can be
    // cancelled freely (a cancelled run makes that state's next run slower, which would hurt a shared one).
    private WhisperProcessor? _partialProcessor;
    private string _loadedPath = string.Empty;
    private int _threads;
    private string _prompt = string.Empty;
    private bool _disposed;

    public bool IsLoaded => _processor is not null && _fastProcessor is not null && _partialProcessor is not null;

    /// <summary>Load (or reload) the model. No-op when the same model/threads/prompt are already active.</summary>
    public async Task LoadAsync(string modelPath, int threads, string vocabularyPrompt, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(modelPath))
            throw new FileNotFoundException($"Whisper model not found: {modelPath}. Run scripts\\download-models.ps1 or pick the file in Setup.", modelPath);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        await _partialGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool sameModel = _factory is not null && string.Equals(_loadedPath, modelPath, StringComparison.OrdinalIgnoreCase);
            if (sameModel && _threads == threads && _prompt == vocabularyPrompt && IsLoaded) return;

            await Task.Run(async () =>
            {
                await DisposeProcessorsAsync().ConfigureAwait(false);

                if (!sameModel)
                {
                    _factory?.Dispose();
                    _factory = WhisperFactory.FromPath(modelPath);
                    _loadedPath = modelPath;
                }

                _processor = CreateBuilder(_factory!, threads, vocabularyPrompt).Build();
                _fastProcessor = CreateBuilder(_factory!, threads, vocabularyPrompt).WithAudioContextSize(FastAudioContext).Build();
                _partialProcessor = CreateBuilder(_factory!, threads, vocabularyPrompt).WithAudioContextSize(FastAudioContext).Build();
                _threads = threads;
                _prompt = vocabularyPrompt;
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _partialGate.Release();
            _gate.Release();
        }
    }

    private static WhisperProcessorBuilder CreateBuilder(WhisperFactory factory, int threads, string vocabularyPrompt)
    {
        var builder = factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(Math.Max(1, threads))
            .WithNoContext()
            .WithSingleSegment()
            .WithGreedySamplingStrategy(_ => { });

        if (!string.IsNullOrWhiteSpace(vocabularyPrompt))
            builder = builder.WithPrompt(vocabularyPrompt);
        return builder;
    }

    private async Task DisposeProcessorsAsync()
    {
        if (_processor is not null) await _processor.DisposeAsync().ConfigureAwait(false);
        if (_fastProcessor is not null) await _fastProcessor.DisposeAsync().ConfigureAwait(false);
        if (_partialProcessor is not null) await _partialProcessor.DisposeAsync().ConfigureAwait(false);
        _processor = null;
        _fastProcessor = null;
        _partialProcessor = null;
    }

    /// <summary>Transcribe a finished utterance. Waits for any partial transcription in progress.</summary>
    public async Task<string> TranscribeAsync(float[] samples, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RunAsync(samples, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Best-effort live transcript of speech still in progress (last 15 s). Returns null if a preview is already
    /// running. Cancel <paramref name="ct"/> to free the CPU for the final transcript.
    /// </summary>
    public async Task<string?> TryTranscribePartialAsync(float[] samples, CancellationToken ct)
    {
        if (!await _partialGate.WaitAsync(0, ct).ConfigureAwait(false)) return null;
        try
        {
            var processor = _partialProcessor ?? throw new InvalidOperationException("Whisper model is not loaded.");
            if (samples.Length > FastWindowSamples) samples = samples[^FastWindowSamples..];
            return await RunAsync(processor, samples, ct).ConfigureAwait(false);
        }
        finally
        {
            _partialGate.Release();
        }
    }

    private Task<string> RunAsync(float[] samples, CancellationToken ct)
    {
        if (_processor is null || _fastProcessor is null) throw new InvalidOperationException("Whisper model is not loaded.");
        // Leave a margin below the 15.3 s the fast window covers so the end of a question is never cut.
        return RunAsync(samples.Length <= FastWindowSamples ? _fastProcessor : _processor, samples, ct);
    }

    private static async Task<string> RunAsync(WhisperProcessor processor, float[] samples, CancellationToken ct)
    {
        // whisper.cpp rejects very short input; pad to just over one second.
        const int minSamples = AudioCaptureService.TargetSampleRate + AudioCaptureService.TargetSampleRate / 10;
        if (samples.Length < minSamples)
        {
            var padded = new float[minSamples];
            samples.CopyTo(padded, 0);
            samples = padded;
        }

        var sb = new StringBuilder();
        await Task.Run(async () =>
        {
            await foreach (var segment in processor.ProcessAsync(samples, ct).ConfigureAwait(false))
            {
                sb.Append(segment.Text);
            }
        }, ct).ConfigureAwait(false);

        return Clean(sb.ToString());
    }

    /// <summary>Remove whisper artefacts such as [BLANK_AUDIO], (music) and silence hallucinations.</summary>
    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string cleaned = BracketedRegex().Replace(text, " ");
        cleaned = WhitespaceRegex().Replace(cleaned, " ").Trim();
        cleaned = cleaned.Trim('-', ' ', '>');
        if (cleaned.Length == 0 || HallucinationPhrases.Contains(cleaned)) return string.Empty;
        return cleaned;
    }

    /// <summary>
    /// Build a short initial prompt of technical terms from the CV + JD so Whisper spells
    /// product names, frameworks and acronyms correctly (e.g. "Kubernetes", "C#", ".NET", "PySpark").
    /// </summary>
    public static string BuildVocabularyPrompt(string cv, string jd)
    {
        string source = $"{cv}\n{jd}";
        if (string.IsNullOrWhiteSpace(source)) return string.Empty;

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match m in TermRegex().Matches(source))
        {
            string term = m.Value.TrimEnd('.', ',', ';', ':', '-', '/');
            if (term.Length < 2 || term.Length > 32) continue;
            if (!LooksTechnical(term, source, m.Index)) continue;
            counts[term] = counts.TryGetValue(term, out int c) ? c + 1 : 1;
        }

        var sb = new StringBuilder("Job interview discussing ");
        int added = 0;
        foreach (var kv in counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.Length))
        {
            if (sb.Length + kv.Key.Length + 2 > 600) break;
            if (added > 0) sb.Append(", ");
            sb.Append(kv.Key);
            added++;
        }
        return added == 0 ? string.Empty : sb.Append('.').ToString();
    }

    private static bool LooksTechnical(string term, string source, int index)
    {
        if (StopWords.Contains(term)) return false;
        bool hasDigit = term.Any(char.IsDigit);
        bool hasSymbol = term.IndexOfAny(new[] { '#', '+', '.', '/' }) >= 0;
        int upper = term.Count(char.IsUpper);
        if (hasDigit && term.Any(char.IsLetter)) return true;
        if (hasSymbol && term.Any(char.IsLetter)) return true;
        if (upper >= 2) return true; // AWS, GraphQL, PostgreSQL, DevOps
        if (upper == 1 && char.IsUpper(term[0]))
        {
            // Capitalised word not at a sentence start (proper noun, product, framework).
            int i = index - 1;
            while (i >= 0 && source[i] == ' ') i--;
            return i >= 0 && !".!?\n\r:•*-(\t".Contains(source[i]);
        }
        return false;
    }

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "I", "The", "And", "For", "With", "This", "That", "From", "Our", "We", "You", "Your", "My", "In", "On",
        "At", "To", "Of", "A", "An", "As", "By", "Is", "Are", "Be", "Will", "Can", "Experience", "Responsible",
        "Team", "Teams", "Company", "Role", "Skills", "Requirements", "Responsibilities", "Years", "Year",
        "Strong", "Good", "Excellent", "Knowledge", "Ability", "Work", "Working", "Using", "Developed",
        "Led", "Managed", "Built", "Designed", "Senior", "Junior", "Lead", "Present", "Current", "Jan", "Feb",
        "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec",
        "Engineer", "Engineers", "Engineering", "Software", "Science", "University", "Platform", "Developer",
        "Manager", "Nice", "Education", "Summary", "Profile", "Projects", "Project",
    };

    [GeneratedRegex(@"\[[^\]]*\]|\([^\)]*\)|\*[^\*]*\*|♪+")]
    private static partial Regex BracketedRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(?<![\w#+])[.]?[A-Za-z][A-Za-z0-9#+./-]*")]
    private static partial Regex TermRegex();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        await _partialGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeProcessorsAsync().ConfigureAwait(false);
            _factory?.Dispose();
            _factory = null;
        }
        finally
        {
            _partialGate.Release();
            _gate.Release();
            _gate.Dispose();
            _partialGate.Dispose();
        }
    }
}
