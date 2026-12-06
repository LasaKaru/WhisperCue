using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Dsp;
using NAudio.Wave;

namespace HelaO2WhisperCue.Services;

public sealed record AudioDeviceInfo(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// One utterance (16 kHz mono float). <paramref name="GapBeforeMs"/> is the silence between the end of the previous
/// utterance and the start of this one (int.MaxValue for the first), used to tell "the speaker kept talking" apart
/// from "a new question". <paramref name="UtteranceId"/> + <paramref name="Revision"/> identify exactly which speech a
/// segment contains, so an early (speculative) transcription can be reused for the final one.
/// </summary>
public sealed record SpeechSegment(float[] Samples, int GapBeforeMs, long UtteranceId = 0, int Revision = 0)
{
    /// <summary>Name of the output device the speech came from (e.g. "Headset (Teams)").</summary>
    public string Source { get; init; } = string.Empty;
    /// <summary>Environment.TickCount64 when the speech started and when the last voiced frame was heard.</summary>
    public long StartTick { get; init; }
    public long EndTick { get; init; }
}

/// <summary>
/// Captures what the selected speakers/headphones play (WASAPI loopback = the other people on the call),
/// converts it to 16 kHz mono float, and runs an energy-based voice activity detector that emits a
/// complete utterance whenever the speaker pauses.
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    public const int TargetSampleRate = 16000;
    private const int FrameSamples = 480;                  // 30 ms at 16 kHz
    private const int FrameMs = 30;
    private const int PreRollSamples = TargetSampleRate / 4; // 250 ms
    private const int TrailingSilenceKeepMs = 300;
    private const int MaxUtteranceMs = 28_000;             // Whisper works on <= 30 s windows

    private readonly object _sync = new();
    private readonly float[] _frame = new float[FrameSamples];
    private int _frameFill;

    private readonly float[] _preRoll = new float[PreRollSamples];
    private int _preRollPos;
    private int _preRollCount;

    private readonly List<float> _speech = new(TargetSampleRate * 30);
    private bool _inSpeech;
    private int _voicedMs;
    private long _lastVoiceTick;
    private long _lastPartialTick;
    private long _previousSpeechEndTick = long.MinValue;
    private static long s_utteranceCounter; // unique across all devices captured at the same time
    private long _utteranceId;
    private int _revision;
    private bool _earlyPauseSent;
    private long _speechStartTick;

    // Adaptive noise floor: steady background sound (music, fan, an echoey room) above the fixed threshold would
    // otherwise keep an utterance "open" forever. The floor is a low percentile of the last ~3 s of frame levels.
    private const int FloorWindowFrames = 100;
    private const float NoiseFloorFactor = 2.5f;
    private const float MaxAdaptiveThreshold = 0.12f;
    private readonly float[] _levelHistory = new float[FloorWindowFrames];
    private int _levelHistoryPos;
    private int _levelHistoryCount;
    private float _noiseFloor;
    private int _currentGapMs = int.MaxValue;
    private int _samplesAtLastVoice;

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private WasapiLoopbackCapture? _capture;
    private WaveFormat? _sourceFormat;
    private WdlResampler? _resampler;
    private float[] _monoBuffer = Array.Empty<float>();
    private float[] _resampled = Array.Empty<float>();
    private Timer? _silenceTimer;
    private DeviceNotifier? _notifier;
    private bool _usingDefaultDevice;
    private string _deviceId = string.Empty;
    private bool _disposed;

    /// <summary>RMS level of the latest 30 ms frame (0..1).</summary>
    public event Action<float>? LevelChanged;
    /// <summary>A complete utterance ready for transcription.</summary>
    public event Action<SpeechSegment>? UtteranceReady;
    /// <summary>
    /// The speaker went quiet for <see cref="EarlyPauseMs"/>: probably the end of the question, but not certain yet.
    /// Used to start transcribing early; if the final <see cref="UtteranceReady"/> carries the same id and revision,
    /// it contains exactly the same speech.
    /// </summary>
    public event Action<SpeechSegment>? SpeechPaused;
    /// <summary>Snapshot of the utterance still in progress, for live partial transcripts.</summary>
    public event Action<float[]>? PartialAudioReady;
    public event Action? SpeechStarted;
    public event Action<string>? CaptureFailed;
    /// <summary>
    /// The device being captured disappeared, or (when following the system default) the default output changed,
    /// e.g. headphones plugged in mid-call. Raised on a COM thread: restart capture from another thread.
    /// </summary>
    public event Action? DeviceChanged;

    public float SilenceThreshold { get; set; } = 0.015f;
    public int PauseTriggerMs { get; set; } = 700;
    public int EarlyPauseMs { get; set; } = 300;
    public int MinSpeechMs { get; set; } = 900;
    public bool EmitPartials { get; set; } = true;
    public int PartialIntervalMs { get; set; } = 1800;

    public bool IsCapturing { get; private set; }
    public string DeviceName { get; private set; } = string.Empty;

    /// <summary>Active playback devices, after the "all devices" and "system default" entries.</summary>
    public static IReadOnlyList<AudioDeviceInfo> GetRenderDevices()
    {
        var list = new List<AudioDeviceInfo>
        {
            new(AudioCaptureHub.AllDevicesId, "All output devices (recommended: Teams + browser together)"),
            new(string.Empty, "System default output only"),
        };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    list.Add(new AudioDeviceInfo(device.ID, device.FriendlyName));
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // No audio subsystem available; keep only the default entry.
        }
        return list;
    }

    public void Start(string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsCapturing) return;

        ResetDetector();
        _enumerator = new MMDeviceEnumerator();
        _device = ResolveDevice(_enumerator, deviceId);
        DeviceName = _device.FriendlyName;
        _deviceId = _device.ID;
        _usingDefaultDevice = string.IsNullOrEmpty(deviceId) || !string.Equals(deviceId, _device.ID, StringComparison.Ordinal);
        _notifier = new DeviceNotifier(this);
        _enumerator.RegisterEndpointNotificationCallback(_notifier);

        _capture = new WasapiLoopbackCapture(_device);
        _sourceFormat = _capture.WaveFormat;
        if (_sourceFormat.Channels < 1 || _sourceFormat.SampleRate < 8000)
            throw new NotSupportedException($"Unsupported loopback format: {_sourceFormat}.");

        if (_sourceFormat.SampleRate != TargetSampleRate)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 2, false);
            _resampler.SetFilterParms();
            _resampler.SetFeedMode(true); // we push input, it produces whatever output it can
            _resampler.SetRates(_sourceFormat.SampleRate, TargetSampleRate);
        }
        else
        {
            _resampler = null;
        }

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;

        // Loopback delivers no packets while nothing is playing, so pause detection runs on a timer.
        _silenceTimer = new Timer(_ => OnSilenceTick(), null, 50, 50);

        _capture.StartRecording();
        IsCapturing = true;
    }

    public void Stop()
    {
        if (!IsCapturing && _capture is null) return;
        IsCapturing = false;

        _silenceTimer?.Dispose();
        _silenceTimer = null;

        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            _capture.RecordingStopped -= OnRecordingStopped;
            try { _capture.StopRecording(); } catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            _capture.Dispose();
            _capture = null;
        }

        if (_notifier is not null && _enumerator is not null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(_notifier); } catch (System.Runtime.InteropServices.COMException) { }
        }
        _notifier = null;
        _device?.Dispose();
        _device = null;
        _enumerator?.Dispose();
        _enumerator = null;
        _resampler = null;
        ResetDetector();
    }

    /// <summary>
    /// "Trigger now": return whatever speech is buffered (even mid-sentence) and reset the detector.
    /// Returns null when nothing useful is buffered.
    /// </summary>
    public SpeechSegment? ForceFlush()
    {
        lock (_sync)
        {
            if (!_inSpeech || _speech.Count < TargetSampleRate / 3) return null;
            var segment = MakeSegment(_speech.ToArray());
            EndSpeech();
            return segment;
        }
    }

    private static MMDevice ResolveDevice(MMDeviceEnumerator enumerator, string? deviceId)
    {
        if (!string.IsNullOrEmpty(deviceId))
        {
            try
            {
                var device = enumerator.GetDevice(deviceId);
                if (device.State == DeviceState.Active) return device;
                device.Dispose();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // Device was unplugged or the id is stale; fall back to the default output.
            }
        }
        return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null && IsCapturing)
        {
            IsCapturing = false;
            CaptureFailed?.Invoke($"Audio capture stopped: {e.Exception.Message}");
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0 || _sourceFormat is null) return;
        try
        {
            int monoCount = ConvertToMono(e.Buffer, e.BytesRecorded, _sourceFormat);
            if (monoCount == 0) return;

            if (_resampler is null)
            {
                ProcessSamples(_monoBuffer.AsSpan(0, monoCount));
                return;
            }

            int inNeeded = _resampler.ResamplePrepare(monoCount, 1, out float[] inBuffer, out int inOffset);
            Array.Copy(_monoBuffer, 0, inBuffer, inOffset, Math.Min(monoCount, inNeeded));

            int maxOut = (int)((long)monoCount * TargetSampleRate / _sourceFormat.SampleRate) + 64;
            if (_resampled.Length < maxOut) _resampled = new float[maxOut * 2];
            int produced = _resampler.ResampleOut(_resampled, 0, Math.Min(monoCount, inNeeded), maxOut, 1);
            if (produced > 0) ProcessSamples(_resampled.AsSpan(0, produced));
        }
        catch (Exception ex)
        {
            CaptureFailed?.Invoke($"Audio processing error: {ex.Message}");
        }
    }

    /// <summary>Decode interleaved PCM/float bytes and average all channels into _monoBuffer.</summary>
    private int ConvertToMono(byte[] buffer, int bytes, WaveFormat format)
    {
        int channels = format.Channels;
        int bytesPerSample = format.BitsPerSample / 8;
        if (bytesPerSample <= 0) return 0;
        int frames = bytes / (bytesPerSample * channels);
        if (_monoBuffer.Length < frames) _monoBuffer = new float[frames * 2];

        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                       || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32 && IsFloatExtensible(format));
        ReadOnlySpan<byte> span = buffer.AsSpan(0, frames * bytesPerSample * channels);
        float inv = 1f / channels;

        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int baseIndex = f * bytesPerSample * channels;
            for (int c = 0; c < channels; c++)
            {
                var s = span.Slice(baseIndex + c * bytesPerSample, bytesPerSample);
                sum += bytesPerSample switch
                {
                    4 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(s),
                    4 => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                    3 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
                    2 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                    1 => (s[0] - 128) / 128f,
                    8 => (float)BinaryPrimitives.ReadDoubleLittleEndian(s),
                    _ => 0f,
                };
            }
            _monoBuffer[f] = sum * inv;
        }
        return frames;
    }

    private static bool IsFloatExtensible(WaveFormat format)
    {
        // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = 00000003-0000-0010-8000-00aa00389b71
        if (format is WaveFormatExtensible ext)
            return ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71");
        return true; // WASAPI shared-mode 32-bit mix formats are float in practice
    }

    private void ProcessSamples(ReadOnlySpan<float> samples)
    {
        int offset = 0;
        while (offset < samples.Length)
        {
            int take = Math.Min(FrameSamples - _frameFill, samples.Length - offset);
            samples.Slice(offset, take).CopyTo(_frame.AsSpan(_frameFill));
            _frameFill += take;
            offset += take;

            if (_frameFill == FrameSamples)
            {
                ProcessFrame(_frame);
                _frameFill = 0;
            }
        }
    }

    private void ProcessFrame(float[] frame)
    {
        double sumSquares = 0;
        for (int i = 0; i < frame.Length; i++) sumSquares += frame[i] * frame[i];
        float rms = (float)Math.Sqrt(sumSquares / frame.Length);
        LevelChanged?.Invoke(rms);

        SpeechSegment? utterance = null;
        float[]? partial = null;
        bool started = false;
        long now = Environment.TickCount64;

        lock (_sync)
        {
            TrackNoiseFloor(rms);
            float threshold = EffectiveThreshold;
            if (!_inSpeech)
            {
                if (rms > threshold)
                {
                    _inSpeech = true;
                    started = true;
                    _utteranceId = Interlocked.Increment(ref s_utteranceCounter);
                    _speechStartTick = now;
                    _revision = 0;
                    _earlyPauseSent = false;
                    _currentGapMs = _previousSpeechEndTick == long.MinValue
                        ? int.MaxValue
                        : (int)Math.Min(int.MaxValue, now - _previousSpeechEndTick);
                    _speech.Clear();
                    AppendPreRoll();
                    _speech.AddRange(frame);
                    _voicedMs = FrameMs;
                    _lastVoiceTick = now;
                    _lastPartialTick = now;
                    _samplesAtLastVoice = _speech.Count;
                }
                else
                {
                    PushPreRoll(frame);
                }
            }
            else
            {
                _speech.AddRange(frame);
                // Hysteresis: a softer level keeps an utterance alive than starts one.
                if (rms > threshold * 0.6f)
                {
                    _voicedMs += FrameMs;
                    _lastVoiceTick = now;
                    _samplesAtLastVoice = _speech.Count;
                    if (_earlyPauseSent)
                    {
                        // Speaker resumed after an early pause: any early transcription is now stale.
                        _earlyPauseSent = false;
                        _revision++;
                    }
                }

                int lengthMs = _speech.Count * 1000 / TargetSampleRate;
                if (lengthMs >= MaxUtteranceMs)
                {
                    utterance = MakeSegment(_speech.ToArray());
                    EndSpeech();
                }
                // Only while the speaker is actually talking: a partial started during the closing pause would
                // occupy Whisper just when the final transcript needs it.
                else if (EmitPartials && _lastVoiceTick == now && now - _lastPartialTick >= PartialIntervalMs && lengthMs >= 1500)
                {
                    _lastPartialTick = now;
                    partial = _speech.ToArray();
                }
            }
        }

        if (started) SpeechStarted?.Invoke();
        if (partial is not null) PartialAudioReady?.Invoke(partial);
        if (utterance is not null) UtteranceReady?.Invoke(utterance);
    }

    private void OnSilenceTick()
    {
        SpeechSegment? utterance = null;
        SpeechSegment? early = null;
        lock (_sync)
        {
            if (!_inSpeech) return;
            long silentFor = Environment.TickCount64 - _lastVoiceTick;
            if (silentFor < EarlyPauseMs) return;

            // Keep a little trailing silence (helps Whisper end the sentence) but drop the rest.
            int keep = Math.Min(_speech.Count, _samplesAtLastVoice + TargetSampleRate * TrailingSilenceKeepMs / 1000);

            if (silentFor < PauseTriggerMs)
            {
                if (!_earlyPauseSent && _voicedMs >= MinSpeechMs)
                {
                    _earlyPauseSent = true;
                    early = MakeSegment(_speech.GetRange(0, keep).ToArray());
                }
            }
            else
            {
                if (_voicedMs >= MinSpeechMs)
                    utterance = MakeSegment(_speech.GetRange(0, keep).ToArray());
                EndSpeech();
            }
        }

        if (early is not null)
        {
            SpeechPaused?.Invoke(early);
            return;
        }
        if (utterance is null && _inSpeech) return;

        // Loopback stops sending packets during true silence, so the level meter needs a nudge.
        LevelChanged?.Invoke(0f);
        if (utterance is not null) UtteranceReady?.Invoke(utterance);
    }

    /// <summary>Threshold actually used: the configured one, raised above steady background noise.</summary>
    public float EffectiveThreshold => Math.Max(SilenceThreshold, Math.Min(MaxAdaptiveThreshold, _noiseFloor * NoiseFloorFactor));

    private void TrackNoiseFloor(float rms)
    {
        _levelHistory[_levelHistoryPos] = rms;
        _levelHistoryPos = (_levelHistoryPos + 1) % FloorWindowFrames;
        if (_levelHistoryCount < FloorWindowFrames) _levelHistoryCount++;
        if (_levelHistoryCount < FloorWindowFrames || _levelHistoryPos % 10 != 0) return;

        var sorted = (float[])_levelHistory.Clone();
        Array.Sort(sorted);
        _noiseFloor = sorted[FloorWindowFrames / 10]; // 10th percentile: the quietest moments, even inside speech
    }

    private SpeechSegment MakeSegment(float[] samples) =>
        new(samples, _currentGapMs, _utteranceId, _revision)
        {
            Source = DeviceName,
            StartTick = _speechStartTick,
            EndTick = _lastVoiceTick,
        };

    private void EndSpeech()
    {
        if (_inSpeech) _previousSpeechEndTick = _lastVoiceTick;
        _inSpeech = false;
        _speech.Clear();
        _voicedMs = 0;
        _samplesAtLastVoice = 0;
        _preRollCount = 0;
        _preRollPos = 0;
    }

    private void PushPreRoll(float[] frame)
    {
        foreach (float s in frame)
        {
            _preRoll[_preRollPos] = s;
            _preRollPos = (_preRollPos + 1) % PreRollSamples;
            if (_preRollCount < PreRollSamples) _preRollCount++;
        }
    }

    private void AppendPreRoll()
    {
        int start = (_preRollPos - _preRollCount + PreRollSamples) % PreRollSamples;
        for (int i = 0; i < _preRollCount; i++)
            _speech.Add(_preRoll[(start + i) % PreRollSamples]);
        _preRollCount = 0;
        _preRollPos = 0;
    }

    private void ResetDetector()
    {
        lock (_sync)
        {
            EndSpeech();
            _frameFill = 0;
            _previousSpeechEndTick = long.MinValue;
            _currentGapMs = int.MaxValue;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    /// <summary>Windows audio endpoint notifications (device plugged, unplugged, default changed).</summary>
    private sealed class DeviceNotifier(AudioCaptureService owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && role == Role.Multimedia && owner._usingDefaultDevice
                && !string.Equals(defaultDeviceId, owner._deviceId, StringComparison.Ordinal))
            {
                owner.DeviceChanged?.Invoke();
            }
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if (newState != DeviceState.Active && string.Equals(deviceId, owner._deviceId, StringComparison.Ordinal))
                owner.DeviceChanged?.Invoke();
        }

        public void OnDeviceRemoved(string deviceId)
        {
            if (string.Equals(deviceId, owner._deviceId, StringComparison.Ordinal)) owner.DeviceChanged?.Invoke();
        }

        public void OnDeviceAdded(string pwstrDeviceId)
        {
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }
    }
}
