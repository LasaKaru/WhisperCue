using System.Diagnostics;
using System.IO;
using System.Text;
using HelaO2WhisperCue.Models;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace HelaO2WhisperCue.Services;

/// <summary>
/// How the model and its KV cache use memory.
/// <paramref name="KvCacheType"/>: "F16" (full precision), "Q8_0" (half the memory, near-identical answers) or
/// "Q4_0" (a quarter, small quality loss). Quantized caches need flash attention, which is then switched on.
/// <paramref name="LockInRam"/>: keep the model weights in RAM so Windows never pages them out mid-interview.
/// </summary>
public sealed record LlmLoadOptions(string ModelPath, int ContextSize, int Threads, int GpuLayerCount,
    string KvCacheType = "F16", bool LockInRam = false);

public sealed record GenerationStats(int PromptTokens, int GeneratedTokens, TimeSpan TimeToFirstToken, TimeSpan Total);

/// <summary>
/// Local GGUF inference with LLamaSharp.
///
/// Speed trick: the long, static system prompt (instructions + CV + JD) is decoded into the KV cache
/// once during warm-up. For every question only the KV entries *after* that prefix are removed and only
/// the short question is decoded, so time-to-first-token stays low no matter how long the CV is.
/// </summary>
public sealed class LocalLlmService : IDisposable
{
    private const int DecodeChunk = 512;
    private const int SafetyMargin = 64;

    private static readonly string[] StopStrings = { "<|im_end|>", "<|im_start|>", "<|eot_id|>", "<|end|>", "</s>", "<end_of_turn>", "\n[QUICK]" };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private const int MaxDiskCacheFiles = 4;
    private readonly ManualResetEventSlim _resume = new(initialState: true);
    private int _yieldCount;
    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private LlmLoadOptions? _loaded;
    private string? _cachedSystemPrompt;
    private string _cachedPrefixText = string.Empty;
    private int _prefixTokenCount;
    private bool _disposed;

    static LocalLlmService()
    {
        try
        {
            // Silence llama.cpp's very chatty native logging (must happen before the native library loads).
            NativeLibraryConfig.All.WithLogCallback((level, message) =>
            {
                if (level == LLamaLogLevel.Error) Debug.WriteLine($"[llama] {message}");
            });
#if GPU_CUDA
            NativeLibraryConfig.All.WithCuda(true).WithAutoFallback(true);
#elif GPU_VULKAN
            NativeLibraryConfig.All.WithVulkan(true).WithAutoFallback(true);
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LLama log configuration skipped: {ex.Message}");
        }
    }

    public bool IsLoaded => _context is not null;

    /// <summary>
    /// Folder for the warmed CV + job cache (KV state) between runs, or null to keep it in memory only.
    /// Restoring it takes about a second instead of re-processing the whole CV.
    /// </summary>
    public string? DiskCacheDirectory { get; set; }

    /// <summary>How the last warm-up was satisfied: "memory", "disk" or "computed".</summary>
    public string LastWarmupSource { get; private set; } = string.Empty;

    /// <summary>Size of the KV cache for the whole context window, in MB (what the cache needs in RAM / VRAM).</summary>
    public double KvCacheMegabytes { get; private set; }

    /// <summary>
    /// Pause token generation (between tokens) until the returned handle is disposed. Used while Whisper
    /// transcribes a new question, so a previous answer that is still streaming does not slow it down.
    /// </summary>
    public IDisposable YieldCpu()
    {
        if (Interlocked.Increment(ref _yieldCount) == 1) _resume.Reset();
        return new YieldHandle(this);
    }

    private sealed class YieldHandle(LocalLlmService owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0 && Interlocked.Decrement(ref owner._yieldCount) == 0)
                owner._resume.Set();
        }
    }
    public bool IsWarm => _cachedSystemPrompt is not null;
    public int CachedPrefixTokens => _prefixTokenCount;

    public async Task LoadAsync(LlmLoadOptions options, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!File.Exists(options.ModelPath))
            throw new FileNotFoundException($"LLM model not found: {options.ModelPath}. Run scripts\\download-models.ps1 or pick the .gguf file in Setup.", options.ModelPath);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_context is not null && _loaded == options) return;

            UnloadCore();

            GGMLType kvType = options.KvCacheType switch
            {
                "Q8_0" => GGMLType.GGML_TYPE_Q8_0,
                "Q4_0" => GGMLType.GGML_TYPE_Q4_0,
                _ => GGMLType.GGML_TYPE_F16,
            };
            bool quantizedKv = kvType != GGMLType.GGML_TYPE_F16;
            var parameters = new ModelParams(options.ModelPath)
            {
                ContextSize = (uint)options.ContextSize,
                GpuLayerCount = options.GpuLayerCount,
                Threads = options.Threads,
                BatchThreads = options.Threads,
                BatchSize = DecodeChunk,
                UBatchSize = DecodeChunk,
                // Weights are memory-mapped: shared with the OS file cache, so reloads are fast.
                UseMemorymap = true,
                UseMemoryLock = options.LockInRam,
                TypeK = kvType,
                TypeV = kvType,
                // A quantized V cache only works with flash attention.
                FlashAttention = quantizedKv ? true : null,
            };

            _weights = await LLamaWeights.LoadFromFileAsync(parameters, ct).ConfigureAwait(false);
            _context = await Task.Run(() => _weights.CreateContext(parameters), ct).ConfigureAwait(false);
            _loaded = options;
            KvCacheMegabytes = EstimateKvMegabytes(_weights, options.ContextSize, kvType);
        }
        catch
        {
            UnloadCore();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Decode the system prompt (instructions + CV + JD) into the KV cache. No-op when that exact prompt is
    /// already cached. Returns the number of cached prefix tokens.
    /// </summary>
    public async Task<int> WarmupAsync(string systemPrompt, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedSystemPrompt == systemPrompt) LastWarmupSource = "memory";
            else await Task.Run(() => EnsurePrefix(systemPrompt, ct), ct).ConfigureAwait(false);
            return _prefixTokenCount;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stream an answer. <paramref name="onText"/> is called on a worker thread with each decoded text piece.
    /// Cancelling the token stops generation within one token.
    /// </summary>
    public async Task<GenerationStats> GenerateAsync(
        string systemPrompt,
        string userMessage,
        int maxTokens,
        float temperature,
        Action<string> onText,
        CancellationToken ct,
        int maxBullets = 3,
        string prefill = PromptBuilder.QuickTag + "\n",
        IReadOnlyCollection<string>? bannedWords = null)
    {
        ArgumentNullException.ThrowIfNull(onText);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => GenerateCore(systemPrompt, userMessage, prefill, maxBullets, maxTokens, temperature, onText, ct, bannedWords), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Free-form generation that still benefits from the cached CV + JD prefix (prep questions, practice scoring,
    /// thank-you emails): no [QUICK]/[DEEP] format and no bullet limit.
    /// </summary>
    public async Task<string> CompleteAsync(string systemPrompt, string instruction, int maxTokens, float temperature, CancellationToken ct, Action<string>? onText = null)
    {
        var sb = new StringBuilder();
        await GenerateAsync(systemPrompt, instruction + "\n\n(Ignore the [QUICK]/[DEEP] output format for this request.)", maxTokens, temperature,
            piece => { sb.Append(piece); onText?.Invoke(piece); }, ct, maxBullets: 0, prefill: string.Empty).ConfigureAwait(false);
        return sb.ToString().Trim();
    }

    /// <summary>
    /// Makes the model unable to start any of <paramref name="words"/> (in any common casing, with or without a
    /// leading space). Used after a forced honest opening ("I haven't used Kafka directly, but"): the model then
    /// can't go on to claim Kafka. Only a word's first token is blocked, and only when that token is a real part
    /// of the word (3+ letters), so short shared pieces like " K" are never banned.
    /// </summary>
    private static Dictionary<LLamaToken, float> BanWords(LLamaContext context, IReadOnlyCollection<string>? words)
    {
        var bias = new Dictionary<LLamaToken, float>();
        if (words is null || words.Count == 0) return bias;
        foreach (string word in words.Where(w => w.Length >= 2))
        {
            string cap = char.ToUpperInvariant(word[0]) + word[1..];
            foreach (string variant in new[] { word, " " + word, cap, " " + cap, word.ToUpperInvariant(), " " + word.ToUpperInvariant() }.Distinct())
            {
                var tokens = context.Tokenize(variant, addBos: false, special: false);
                if (tokens.Length == 0) continue;
                var decoder = new StreamingTokenDecoder(context);
                decoder.Add(tokens[0]);
                string first = decoder.Read().Trim();
                if (first.Length >= 3 || (tokens.Length == 1 && first.Length >= 2)) bias[tokens[0]] = -100f;
            }
        }
        return bias;
    }

    private GenerationStats GenerateCore(
        string systemPrompt,
        string userMessage,
        string prefill,
        int maxBullets,
        int maxTokens,
        float temperature,
        Action<string> onText,
        CancellationToken ct,
        IReadOnlyCollection<string>? bannedWords = null)
    {
        var context = _context ?? throw new InvalidOperationException("The LLM is not loaded. Click 'Save & Warmup Cache' or 'Start Listening'.");
        var weights = _weights!;
        var stopwatch = Stopwatch.StartNew();

        EnsurePrefix(systemPrompt, ct);

        int contextSize = (int)context.ContextSize;
        string full = ApplyTemplate(weights, systemPrompt, userMessage);
        if (!full.StartsWith(_cachedPrefixText, StringComparison.Ordinal))
            throw new InvalidOperationException("The model's chat template does not support prefix caching.");
        string suffixText = full[_cachedPrefixText.Length..] + prefill;
        LLamaToken[] suffixTokens = context.Tokenize(suffixText, addBos: false, special: true);

        int budget = contextSize - SafetyMargin - _prefixTokenCount - suffixTokens.Length;
        if (budget < 32)
            throw new InvalidOperationException("CV + Job Description are too long for the context window. Increase 'Context size' or shorten them.");
        int tokenLimit = Math.Min(maxTokens, budget);

        // Drop everything after the cached prefix (previous question + answer), then decode the new suffix.
        context.NativeHandle.MemorySequenceRemove(LLamaSeqId.Zero, _prefixTokenCount, -1);
        var batch = new LLamaBatch();
        int logitIndex = DecodeTokens(context, batch, suffixTokens, _prefixTokenCount, ct);
        int position = _prefixTokenCount + suffixTokens.Length;

        using var sampler = new DefaultSamplingPipeline
        {
            Temperature = temperature,
            TopK = 40,
            TopP = 0.9f,
            MinP = 0.05f,
            RepeatPenalty = 1.08f,
            PenaltyCount = 128,
            LogitBias = BanWords(context, bannedWords),
        };
        var decoder = new StreamingTokenDecoder(context);
        var output = new StringBuilder();
        TimeSpan firstToken = TimeSpan.Zero;
        int generated = 0;

        for (; generated < tokenLimit; generated++)
        {
            ct.ThrowIfCancellationRequested();
            _resume.Wait(ct); // paused while Whisper has priority

            LLamaToken token = sampler.Sample(context.NativeHandle, logitIndex);
            if (token.IsEndOfGeneration(weights.Vocab)) break;

            decoder.Add(token);
            string piece = decoder.Read();
            if (piece.Length > 0)
            {
                output.Append(piece);
                if (firstToken == TimeSpan.Zero) firstToken = stopwatch.Elapsed;

                string current = output.ToString();
                int stopAt = FindStop(current);
                if (stopAt >= 0)
                {
                    int emittedBefore = current.Length - piece.Length;
                    if (stopAt > emittedBefore) onText(current[emittedBefore..stopAt]);
                    generated++;
                    break;
                }

                // Stop as soon as the requested number of DEEP bullets is finished (or one more starts)
                // instead of letting a small model ramble on.
                int bullets = maxBullets > 0 ? DualResponseParser.CountDeepBullets(current) : 0;
                if (maxBullets > 0 && (bullets > maxBullets || (bullets == maxBullets && current.EndsWith('\n'))))
                {
                    generated++;
                    break;
                }

                onText(piece);
            }

            batch.Clear();
            batch.Add(token, position++, LLamaSeqId.Zero, true);
            Decode(context, batch);
            logitIndex = 0;
        }

        return new GenerationStats(suffixTokens.Length, generated, firstToken, stopwatch.Elapsed);
    }

    private void EnsurePrefix(string systemPrompt, CancellationToken ct)
    {
        var context = _context ?? throw new InvalidOperationException("The LLM is not loaded.");
        if (_cachedSystemPrompt == systemPrompt) return;

        _cachedSystemPrompt = null;
        _prefixTokenCount = 0;
        context.NativeHandle.MemoryClear(true);
        LastWarmupSource = "computed";

        string prefixText = ApplyTemplate(_weights!, systemPrompt, userMessage: null);
        bool templateHasBos = prefixText.StartsWith("<|begin_of_text|>", StringComparison.Ordinal)
                              || prefixText.StartsWith("<s>", StringComparison.Ordinal)
                              || prefixText.StartsWith("<bos>", StringComparison.Ordinal);
        LLamaToken[] tokens = context.Tokenize(prefixText, addBos: !templateHasBos, special: true);

        int contextSize = (int)context.ContextSize;
        if (tokens.Length > contextSize - 400)
        {
            throw new InvalidOperationException(
                $"CV + Job Description use {tokens.Length} tokens but the context window is {contextSize}. " +
                "Shorten them or raise 'Context size' in Setup (8192 needs ~300 MB more RAM).");
        }

        string? cacheFile = DiskCacheFile(prefixText);
        if (!TryRestorePrefix(context, cacheFile, tokens.Length))
        {
            DecodeTokens(context, new LLamaBatch(), tokens, 0, ct);
            SavePrefix(context, cacheFile);
        }
        _cachedPrefixText = prefixText;
        _prefixTokenCount = tokens.Length;
        _cachedSystemPrompt = systemPrompt;
    }

    // ------------------------------------------------------------------ disk cache of the warmed prefix

    /// <summary>
    /// One file per (model file, context settings, prompt text). The name is a hash, so any change to the CV, the
    /// job description, the settings or the model simply misses the cache instead of loading a wrong one.
    /// </summary>
    private string? DiskCacheFile(string prefixText)
    {
        if (string.IsNullOrEmpty(DiskCacheDirectory) || _loaded is null) return null;
        var model = new FileInfo(_loaded.ModelPath);
        string key = string.Join('|', model.FullName, model.Length, model.LastWriteTimeUtc.Ticks, _loaded.ContextSize,
            _loaded.KvCacheType, _loaded.GpuLayerCount, prefixText);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];
        return Path.Combine(DiskCacheDirectory, $"warm-{hash}.kv");
    }

    private bool TryRestorePrefix(LLamaContext context, string? file, int expectedTokens)
    {
        if (file is null || !File.Exists(file)) return false;
        try
        {
            context.LoadState(file, LLamaSeqId.Zero);
            // Sanity check: the restored sequence must cover exactly the prefix.
            int last = (int)context.NativeHandle.MemorySequenceMaxPosition(LLamaSeqId.Zero);
            if (last == expectedTokens - 1)
            {
                LastWarmupSource = "disk";
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // most recently used
                return true;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Warm cache restore failed, recomputing: {ex.Message}");
        }
        context.NativeHandle.MemoryClear(true);
        TryDelete(file);
        return false;
    }

    private void SavePrefix(LLamaContext context, string? file)
    {
        if (file is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            context.SaveState(tmp, LLamaSeqId.Zero);
            File.Move(tmp, file, overwrite: true);
            // Keep only the most recent few (each is tens of MB).
            foreach (var old in new DirectoryInfo(Path.GetDirectoryName(file)!).GetFiles("warm-*.kv")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(MaxDiskCacheFiles))
                TryDelete(old.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Debug.WriteLine($"Couldn't save warm cache: {ex.Message}");
        }
    }

    /// <summary>Forget the warmed prompt in memory (the next warm-up restores from disk or recomputes).</summary>
    public async Task InvalidatePrefixAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _cachedSystemPrompt = null;
            _prefixTokenCount = 0;
            _context?.NativeHandle.MemoryClear(true);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Delete every saved warm cache (e.g. after removing a CV).</summary>
    public static int ClearDiskCache(string directory)
    {
        if (!Directory.Exists(directory)) return 0;
        int n = 0;
        foreach (var f in Directory.GetFiles(directory, "warm-*.kv*"))
            if (TryDelete(f)) n++;
        return n;
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>K + V for every layer and context position, from the model's own dimensions.</summary>
    private static double EstimateKvMegabytes(LLamaWeights weights, int contextSize, GGMLType type)
    {
        static long Meta(LLamaWeights w, string suffix)
        {
            foreach (var kv in w.Metadata)
                if (kv.Key.EndsWith(suffix, StringComparison.Ordinal) && long.TryParse(kv.Value, out long v)) return v;
            return 0;
        }
        long layers = Meta(weights, ".block_count");
        long embd = Meta(weights, ".embedding_length");
        long heads = Meta(weights, ".attention.head_count");
        long kvHeads = Meta(weights, ".attention.head_count_kv");
        if (layers == 0 || embd == 0 || heads == 0) return 0;
        if (kvHeads == 0) kvHeads = heads;
        double kvDim = (double)embd / heads * kvHeads;
        double bytesPerValue = type switch
        {
            GGMLType.GGML_TYPE_Q8_0 => 34.0 / 32,
            GGMLType.GGML_TYPE_Q4_0 => 18.0 / 32,
            _ => 2.0,
        };
        return 2 * layers * kvDim * contextSize * bytesPerValue / (1024 * 1024);
    }

    /// <summary>Decode tokens in chunks starting at <paramref name="startPos"/>. Returns the batch index holding the last logits.</summary>
    private static int DecodeTokens(LLamaContext context, LLamaBatch batch, IReadOnlyList<LLamaToken> tokens, int startPos, CancellationToken ct)
    {
        if (tokens.Count == 0) throw new InvalidOperationException("Nothing to decode.");
        int lastIndex = 0;
        for (int offset = 0; offset < tokens.Count; offset += DecodeChunk)
        {
            ct.ThrowIfCancellationRequested();
            batch.Clear();
            int end = Math.Min(tokens.Count, offset + DecodeChunk);
            for (int i = offset; i < end; i++)
            {
                lastIndex = batch.Add(tokens[i], startPos + i, LLamaSeqId.Zero, i == tokens.Count - 1);
            }
            Decode(context, batch);
        }
        return lastIndex;
    }

    private static void Decode(LLamaContext context, LLamaBatch batch)
    {
        var result = context.Decode(batch);
        if (result != DecodeResult.Ok)
            throw new InvalidOperationException($"llama_decode failed: {result}. Try a smaller 'Max tokens' or a larger 'Context size'.");
    }

    private static string ApplyTemplate(LLamaWeights weights, string systemPrompt, string? userMessage)
    {
        var template = new LLamaTemplate(weights) { AddAssistant = userMessage is not null };
        template.Add("system", systemPrompt);
        if (userMessage is not null) template.Add("user", userMessage);
        return Encoding.UTF8.GetString(template.Apply());
    }

    private static int FindStop(string text)
    {
        int best = -1;
        foreach (string stop in StopStrings)
        {
            int idx = text.IndexOf(stop, StringComparison.Ordinal);
            if (idx >= 0 && (best < 0 || idx < best)) best = idx;
        }
        return best;
    }

    private void UnloadCore()
    {
        _context?.Dispose();
        _context = null;
        _weights?.Dispose();
        _weights = null;
        _loaded = null;
        _cachedSystemPrompt = null;
        _cachedPrefixText = string.Empty;
        _prefixTokenCount = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Wait();
        try
        {
            UnloadCore();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
            _resume.Dispose();
        }
    }
}
