using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace HelaO2WhisperCue.Services;

/// <summary>
/// Listens to one output device, or to every active output device at the same time.
///
/// Why "all devices" matters: Microsoft Teams plays calls through Windows' *communications* device (often a
/// headset) while a browser running Google Meet plays through the *default* device (often the speakers). With
/// one capture only one of them would be heard. Each device gets its own <see cref="AudioCaptureService"/>
/// (own resampler and voice detector), and their events are merged here, so a question on any of them is
/// transcribed and answered.
/// </summary>
public sealed class AudioCaptureHub : IDisposable
{
    public const string AllDevicesId = "*all*";

    private readonly object _sync = new();
    private readonly List<AudioCaptureService> _sources = new();
    private readonly Dictionary<AudioCaptureService, float> _levels = new();
    private MMDeviceEnumerator? _enumerator;
    private HubNotifier? _notifier;
    private bool _disposed;

    public event Action<float>? LevelChanged;
    public event Action<SpeechSegment>? UtteranceReady;
    public event Action<SpeechSegment>? SpeechPaused;
    public event Action<float[]>? PartialAudioReady;
    public event Action? SpeechStarted;
    public event Action<string>? CaptureFailed;
    /// <summary>A device was added, removed or switched: restart capture (raised on a COM thread).</summary>
    public event Action? DeviceChanged;

    public float SilenceThreshold { get; set; } = 0.015f;
    public int PauseTriggerMs { get; set; } = 700;
    public int MinSpeechMs { get; set; } = 900;
    public bool EmitPartials { get; set; } = true;

    public bool IsCapturing
    {
        get { lock (_sync) return _sources.Any(s => s.IsCapturing); }
    }

    /// <summary>Names of the devices being listened to, for the status line.</summary>
    public string DeviceName
    {
        get { lock (_sync) return string.Join(" + ", _sources.Select(s => s.DeviceName)); }
    }

    /// <summary>
    /// Start listening. <paramref name="deviceId"/>: <see cref="AllDevicesId"/> for every active output device,
    /// empty for the system default output, or a specific endpoint id.
    /// </summary>
    public void Start(string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Stop();

        if (deviceId != AllDevicesId)
        {
            var single = CreateSource();
            single.Start(deviceId);
            Attach(single);
            return;
        }

        var failures = new List<string>();
        foreach (var device in AudioCaptureService.GetRenderDevices().Where(d => d.Id != AllDevicesId && d.Id.Length > 0))
        {
            var source = CreateSource();
            try
            {
                source.Start(device.Id);
                Attach(source);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
            {
                source.Dispose();
                failures.Add($"{device.Name}: {ex.Message}");
            }
        }

        lock (_sync)
        {
            if (_sources.Count == 0)
                throw new InvalidOperationException(failures.Count > 0
                    ? "Could not listen to any output device. " + string.Join("; ", failures)
                    : "No active output devices found. Connect speakers or headphones.");
        }

        // A headset connected mid-call must be picked up too, not only removals.
        try
        {
            _enumerator = new MMDeviceEnumerator();
            _notifier = new HubNotifier(this);
            _enumerator.RegisterEndpointNotificationCallback(_notifier);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _notifier = null;
        }
    }

    /// <summary>Wire up an already started source. Also used by tests to feed recorded audio.</summary>
    public void Attach(AudioCaptureService source)
    {
        source.LevelChanged += level => OnLevel(source, level);
        source.UtteranceReady += s => UtteranceReady?.Invoke(s);
        source.SpeechPaused += s => SpeechPaused?.Invoke(s);
        source.PartialAudioReady += s => PartialAudioReady?.Invoke(s);
        source.SpeechStarted += () => SpeechStarted?.Invoke();
        source.CaptureFailed += message => CaptureFailed?.Invoke($"{source.DeviceName}: {message}");
        source.DeviceChanged += () => DeviceChanged?.Invoke();
        lock (_sync)
        {
            _sources.Add(source);
            _levels[source] = 0f;
        }
    }

    public void Stop()
    {
        if (_notifier is not null && _enumerator is not null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(_notifier); } catch (System.Runtime.InteropServices.COMException) { }
        }
        _notifier = null;
        _enumerator?.Dispose();
        _enumerator = null;

        List<AudioCaptureService> sources;
        lock (_sync)
        {
            sources = _sources.ToList();
            _sources.Clear();
            _levels.Clear();
        }
        foreach (var source in sources) source.Dispose();
    }

    /// <summary>"Trigger now": the speech currently being heard on any device.</summary>
    public SpeechSegment? ForceFlush()
    {
        List<AudioCaptureService> sources;
        lock (_sync) sources = _sources.ToList();
        foreach (var source in sources)
        {
            var segment = source.ForceFlush();
            if (segment is not null) return segment;
        }
        return null;
    }

    /// <summary>Push new tuning values to every running device.</summary>
    public void ApplySettings()
    {
        lock (_sync)
        {
            foreach (var s in _sources) Configure(s);
        }
    }

    private AudioCaptureService CreateSource()
    {
        var source = new AudioCaptureService();
        Configure(source);
        return source;
    }

    private void Configure(AudioCaptureService s)
    {
        s.SilenceThreshold = SilenceThreshold;
        s.PauseTriggerMs = PauseTriggerMs;
        s.MinSpeechMs = MinSpeechMs;
        s.EmitPartials = EmitPartials;
    }

    private void OnLevel(AudioCaptureService source, float level)
    {
        float max;
        lock (_sync)
        {
            if (!_levels.ContainsKey(source)) return;
            _levels[source] = level;
            max = _levels.Values.Max();
        }
        LevelChanged?.Invoke(max);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    private sealed class HubNotifier(AudioCaptureHub owner) : IMMNotificationClient
    {
        public void OnDeviceAdded(string pwstrDeviceId) => owner.DeviceChanged?.Invoke();

        public void OnDeviceRemoved(string deviceId) => owner.DeviceChanged?.Invoke();

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => owner.DeviceChanged?.Invoke();

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }
    }
}
