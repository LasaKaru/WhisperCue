using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

public sealed record KvCacheOption(string Key, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>Where the model and the warmed CV + job cache live: precision, RAM lock, disk persistence.</summary>
public sealed partial class MainViewModel
{
    public IReadOnlyList<KvCacheOption> KvCacheOptions { get; } = new[]
    {
        new KvCacheOption("Q8_0", "Q8_0: half the memory (recommended)", "8-bit cache: about half the memory of F16 with practically identical answers."),
        new KvCacheOption("F16", "F16: full precision", "16-bit cache: the most memory. Use if Q8_0 ever gives odd answers."),
        new KvCacheOption("Q4_0", "Q4_0: smallest", "4-bit cache: a quarter of the memory, only for low-RAM PCs. Measured slower on CPU (first word 6.3 s vs 4.1 s) and less reliable answers."),
    };

    [ObservableProperty] private string _kvCacheType;
    [ObservableProperty] private bool _keepWarmCacheOnDisk;
    [ObservableProperty] private bool _lockModelInRam;
    [ObservableProperty] private string _memoryInfo = string.Empty;

    public KvCacheOption SelectedKvCacheOption
    {
        get => KvCacheOptions.FirstOrDefault(o => o.Key == KvCacheType) ?? KvCacheOptions[0];
        set
        {
            if (value is null || value.Key == KvCacheType) return;
            KvCacheType = value.Key;
            OnPropertyChanged();
        }
    }

    private string WarmupSourceText => _llm.LastWarmupSource switch
    {
        "disk" => " (restored from the saved cache)",
        "memory" => " (already in memory)",
        _ => string.Empty,
    };

    partial void OnKvCacheTypeChanged(string value) => UpdateMemoryInfo();

    partial void OnKeepWarmCacheOnDiskChanged(bool value)
    {
        _llm.DiskCacheDirectory = value ? AppSettings.WarmCacheDirectory : null;
        UpdateMemoryInfo();
    }

    private void UpdateMemoryInfo()
    {
        string kv = _llm.IsLoaded && _llm.KvCacheMegabytes > 0
            ? $"Cache for {ContextSize} tokens: about {_llm.KvCacheMegabytes:0} MB ({(GpuLayerCount > 0 ? "graphics-card memory" : "RAM")}). "
            : string.Empty;
        string disk = KeepWarmCacheOnDisk
            ? "The warmed cache is saved on this PC, so the next start skips warm-up (one file per CV + job, last 4 kept). "
            : "The warmed cache is rebuilt at every start. ";
        MemoryInfo = kv + disk + "Changes apply at the next Save & Warmup.";
    }

    /// <summary>Delete saved warm caches (they are derived from your CV).</summary>
    [RelayCommand]
    private void ClearWarmCache()
    {
        int n = LocalLlmService.ClearDiskCache(AppSettings.WarmCacheDirectory);
        StatusDetail = n == 0 ? "No saved warm cache to delete." : $"Deleted {n} saved warm cache file(s). The next warm-up rebuilds it.";
    }
}
