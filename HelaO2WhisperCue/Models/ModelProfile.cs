namespace HelaO2WhisperCue.Models;

/// <summary>A speech + language model pair. Measured numbers are from the end-to-end test (4-vCPU, CPU only).</summary>
public sealed record ModelProfile(string Key, string Name, string Description, string WhisperModelPath, string LlmModelPath)
{
    public const string FastKey = "fast";

    public static IReadOnlyList<ModelProfile> All { get; } = new[]
    {
        new ModelProfile(FastKey, "Fast (recommended)",
            "Whisper base.en + Qwen2.5 3B. First word ~1-1.5 s after the question. Good answers; hearing slightly less accurate on strong accents.",
            @"Models\ggml-base.en.bin", @"Models\qwen2.5-3b-instruct-q4_k_m.gguf"),
        new ModelProfile("accurate", "Accurate hearing",
            "Whisper small.en + Qwen2.5 3B. Best transcription (100% in tests), first word ~3 s on CPU, faster with a GPU.",
            @"Models\ggml-small.en.bin", @"Models\qwen2.5-3b-instruct-q4_k_m.gguf"),
        new ModelProfile("fastest", "Fastest (less reliable)",
            "Whisper base.en + Qwen2.5 1.5B. First word under 1 s, but the small model sometimes claims skills you don't have. For slow PCs only.",
            @"Models\ggml-base.en.bin", @"Models\qwen2.5-1.5b-instruct-q4_k_m.gguf"),
        new ModelProfile("best", "Best answers (GPU)",
            "Whisper small.en + Qwen2.5 7B. Most relevant DEEP points. Needs a GPU build (or a fast CPU): ~2.5x slower than 3B on CPU.",
            @"Models\ggml-small.en.bin", @"Models\qwen2.5-7b-instruct-q4_k_m.gguf"),
    };

    public static ModelProfile Custom { get; } = new("custom", "Custom (my own files)", "Model paths chosen by hand below.", string.Empty, string.Empty);

    public static ModelProfile Match(string whisperPath, string llmPath) =>
        All.FirstOrDefault(p => Same(p.WhisperModelPath, whisperPath) && Same(p.LlmModelPath, llmPath)) ?? Custom;

    private static bool Same(string a, string b) =>
        string.Equals(a.Trim().Replace('/', '\\'), b.Trim().Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Name;
}
