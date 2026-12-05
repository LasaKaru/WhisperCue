using System.Diagnostics;
using System.IO;
using System.Text;
using HelaO2WhisperCue.Models;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace HelaO2WhisperCue.Services;

public sealed record LlmLoadOptions(string ModelPath, int ContextSize, int Threads, int GpuLayerCount);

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
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LLama log configuration skipped: {ex.Message}");
        }
    }

    public bool IsLoaded => _context is not null;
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

            var parameters = new ModelParams(options.ModelPath)
            {
                ContextSize = (uint)options.ContextSize,
                GpuLayerCount = options.GpuLayerCount,
                Threads = options.Threads,
                BatchThreads = options.Threads,
                BatchSize = DecodeChunk,
                UBatchSize = DecodeChunk,
                UseMemorymap = true,
            };

            _weights = await LLamaWeights.LoadFromFileAsync(parameters, ct).ConfigureAwait(false);
            _context = await Task.Run(() => _weights.CreateContext(parameters), ct).ConfigureAwait(false);
            _loaded = options;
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
            await Task.Run(() => EnsurePrefix(systemPrompt, ct), ct).ConfigureAwait(false);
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
        string question,
        IReadOnlyList<ConversationTurn> history,
        int maxTokens,
        float temperature,
        Action<string> onText,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onText);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => GenerateCore(systemPrompt, question, history, maxTokens, temperature, onText, ct), ct)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private GenerationStats GenerateCore(
        string systemPrompt,
        string question,
        IReadOnlyList<ConversationTurn> history,
        int maxTokens,
        float temperature,
        Action<string> onText,
        CancellationToken ct)
    {
        var context = _context ?? throw new InvalidOperationException("The LLM is not loaded. Click 'Save & Warmup Cache' or 'Start Listening'.");
        var weights = _weights!;
        var stopwatch = Stopwatch.StartNew();

        EnsurePrefix(systemPrompt, ct);

        // Build the suffix (history + question + assistant header) and fit it into the context window.
        int contextSize = (int)context.ContextSize;
        string suffixText = string.Empty;
        LLamaToken[] suffixTokens = Array.Empty<LLamaToken>();
        for (int turns = history.Count; turns >= 0; turns--)
        {
            var recent = history.Skip(history.Count - turns).ToList();
            string full = ApplyTemplate(weights, systemPrompt, recent, question);
            if (!full.StartsWith(_cachedPrefixText, StringComparison.Ordinal))
                throw new InvalidOperationException("The model's chat template does not support prefix caching.");

            suffixText = full[_cachedPrefixText.Length..] + PromptBuilder.QuickTag + "\n";
            suffixTokens = context.Tokenize(suffixText, addBos: false, special: true);
            if (_prefixTokenCount + suffixTokens.Length + 32 < contextSize - SafetyMargin) break;
        }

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
        };
        var decoder = new StreamingTokenDecoder(context);
        var output = new StringBuilder();
        TimeSpan firstToken = TimeSpan.Zero;
        int generated = 0;

        for (; generated < tokenLimit; generated++)
        {
            ct.ThrowIfCancellationRequested();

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

                // Three DEEP bullets is the requested format; a fourth means the model is rambling.
                if (DualResponseParser.CountDeepBullets(current) > 3)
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

        string prefixText = ApplyTemplate(_weights!, systemPrompt, Array.Empty<ConversationTurn>(), question: null);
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

        DecodeTokens(context, new LLamaBatch(), tokens, 0, ct);
        _cachedPrefixText = prefixText;
        _prefixTokenCount = tokens.Length;
        _cachedSystemPrompt = systemPrompt;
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

    private static string ApplyTemplate(LLamaWeights weights, string systemPrompt, IReadOnlyList<ConversationTurn> history, string? question)
    {
        var template = new LLamaTemplate(weights) { AddAssistant = question is not null };
        template.Add("system", systemPrompt);
        foreach (var turn in history)
        {
            template.Add("user", turn.Question);
            string answer = $"{PromptBuilder.QuickTag}\n{turn.QuickAnswer}\n{PromptBuilder.DeepTag}\n{turn.DeepAnswer}";
            template.Add("assistant", answer);
        }
        if (question is not null) template.Add("user", question);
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
        }
    }
}
