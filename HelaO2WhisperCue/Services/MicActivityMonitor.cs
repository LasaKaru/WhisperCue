using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HelaO2WhisperCue.Services;

/// <summary>A stretch of time the user was speaking (Environment.TickCount64 values).</summary>
public readonly record struct VoiceSpan(long Start, long End);

/// <summary>Who-is-speaking information the turn logic needs. Implemented by <see cref="MicActivityMonitor"/>.</summary>
public interface IUserVoiceActivity
{
    bool IsSpeaking { get; }
    /// <summary>Spans of the user's own speech that overlap [from, to]; an ongoing span ends "now".</summary>
    IReadOnlyList<VoiceSpan> SpansBetween(long from, long to);
}

/// <summary>
/// Watches the user's microphone to know WHEN the user is speaking. During interviews nothing is recorded or
/// transcribed: only a voice-activity timeline is kept (last two minutes). Practice mode alone records an answer,
/// on request, to give feedback on it. Shared-mode capture, so Teams/Meet keep using the mic.
///
/// Used to tell "me" from "them": the interviewer is what the speakers play (loopback), the user is the mic.
/// </summary>
public sealed class MicActivityMonitor : IUserVoiceActivity, IDisposable
{
    private const int FrameMs = 30;
    private const int FloorWindowFrames = 100;

    private readonly object _sync = new();
    private readonly List<VoiceSpan> _spans = new();
    private readonly float[] _levelHistory = new float[FloorWindowFrames];
    private int _levelHistoryPos;
    private int _levelHistoryCount;
    private float _noiseFloor;

    private float[] _frame = Array.Empty<float>();
    private int _frameFill;
    private int _frameRate;
    private bool _speaking;
    private long _spanStart;
    private long _lastVoice;

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private WasapiCapture? _capture;
    private WaveFormat? _format;
    private bool _disposed;

    // Level of the call audio (what the speakers play). On laptop speakers the interviewer's voice also reaches
    // the mic, but much quieter than the call audio itself, so mic sound below a share of it is not the user.
    private const float LeakRatio = 0.6f;
    private const int CallLevelHoldMs = 250;
    private float _callLevel;
    private long _callLevelTick;

    private List<float>? _recording;
    private int _recordingRate;

    public event Action<bool>? SpeakingChanged;
    public event Action<float>? LevelChanged;
    public event Action<string>? CaptureFailed;

    /// <summary>Minimum RMS for "voice"; raised automatically above steady background noise.</summary>
    public float Threshold { get; set; } = 0.02f;
    /// <summary>Short gaps between words shorter than this keep one continuous span.</summary>
    public int HangoverMs { get; set; } = 400;

    public bool IsCapturing { get; private set; }
    public string DeviceName { get; private set; } = string.Empty;

    public bool IsSpeaking
    {
        get { lock (_sync) return _speaking; }
    }

    /// <summary>Report the current call-audio level (loopback RMS) so speaker leakage isn't taken as the user.</summary>
    public void ReportCallLevel(float rms)
    {
        long now = Environment.TickCount64;
        lock (_sync)
        {
            // Keep the loudest level of the last moment: the mic hears the speakers a few ms later.
            if (rms >= _callLevel || now - _callLevelTick > CallLevelHoldMs)
            {
                _callLevel = rms;
                _callLevelTick = now;
            }
        }
    }

    public static IReadOnlyList<AudioDeviceInfo> GetCaptureDevices()
    {
        var list = new List<AudioDeviceInfo> { new(string.Empty, "Default microphone (the one Teams/Meet use)") };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device) list.Add(new AudioDeviceInfo(device.ID, device.FriendlyName));
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
        }
        return list;
    }

    public void Start(string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsCapturing) return;

        _enumerator = new MMDeviceEnumerator();
        _device = null;
        if (!string.IsNullOrEmpty(deviceId))
        {
            try
            {
                var d = _enumerator.GetDevice(deviceId);
                if (d.State == DeviceState.Active) _device = d; else d.Dispose();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
            }
        }
        // Meeting apps use the *communications* microphone by default.
        _device ??= _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
        DeviceName = _device.FriendlyName;

        _capture = new WasapiCapture(_device) { ShareMode = AudioClientShareMode.Shared };
        _format = _capture.WaveFormat;
        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null && IsCapturing) CaptureFailed?.Invoke($"Microphone stopped: {e.Exception.Message}");
        };
        _capture.StartRecording();
        IsCapturing = true;
    }

    public void Stop()
    {
        IsCapturing = false;
        if (_capture is not null)
        {
            _capture.DataAvailable -= OnDataAvailable;
            try { _capture.StopRecording(); } catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            _capture.Dispose();
            _capture = null;
        }
        _device?.Dispose();
        _device = null;
        _enumerator?.Dispose();
        _enumerator = null;
        lock (_sync)
        {
            if (_speaking) CloseSpan();
            _frameFill = 0;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var format = _format;
        if (format is null || e.BytesRecorded <= 0) return;
        int bytesPerSample = format.BitsPerSample / 8;
        int channels = format.Channels;
        if (bytesPerSample <= 0 || channels <= 0) return;
        int frames = e.BytesRecorded / (bytesPerSample * channels);
        bool isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat
                       || (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32);

        var mono = new float[frames];
        var span = e.Buffer.AsSpan(0, frames * bytesPerSample * channels);
        for (int f = 0; f < frames; f++)
        {
            // The first channel is enough to know whether someone is talking.
            var s = span.Slice(f * bytesPerSample * channels, bytesPerSample);
            mono[f] = bytesPerSample switch
            {
                4 when isFloat => BinaryPrimitives.ReadSingleLittleEndian(s),
                4 => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                3 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
                2 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                _ => 0f,
            };
        }
        ProcessSamples(mono, format.SampleRate);
    }

    public bool IsRecording
    {
        get { lock (_sync) return _recording is not null; }
    }

    /// <summary>Practice mode only: start keeping the microphone audio.</summary>
    public void StartRecording()
    {
        lock (_sync)
        {
            _recording = new List<float>(48000 * 60);
            _recordingRate = 0;
        }
    }

    /// <summary>Stop recording and return the audio as 16 kHz mono (what Whisper needs).</summary>
    public float[] StopRecording()
    {
        List<float>? recorded;
        int rate;
        lock (_sync)
        {
            recorded = _recording;
            rate = _recordingRate;
            _recording = null;
        }
        if (recorded is null || recorded.Count == 0 || rate <= 0) return Array.Empty<float>();
        if (rate == AudioCaptureService.TargetSampleRate) return recorded.ToArray();

        var resampler = new NAudio.Dsp.WdlResampler();
        resampler.SetMode(true, 2, false);
        resampler.SetFilterParms();
        resampler.SetFeedMode(true);
        resampler.SetRates(rate, AudioCaptureService.TargetSampleRate);
        var input = recorded.ToArray();
        int inNeeded = resampler.ResamplePrepare(input.Length, 1, out float[] inBuffer, out int inOffset);
        Array.Copy(input, 0, inBuffer, inOffset, Math.Min(input.Length, inNeeded));
        var output = new float[(int)((long)input.Length * AudioCaptureService.TargetSampleRate / rate) + 256];
        int produced = resampler.ResampleOut(output, 0, Math.Min(input.Length, inNeeded), output.Length, 1);
        return output.AsSpan(0, produced).ToArray();
    }

    /// <summary>Feed mono samples (public so recorded audio can be fed in tests).</summary>
    public void ProcessSamples(ReadOnlySpan<float> mono, int sampleRate)
    {
        bool? changed = null;
        float lastRms = 0;
        lock (_sync)
        {
            if (_recording is not null)
            {
                _recordingRate = sampleRate;
                foreach (float v in mono) _recording.Add(v);
            }

            if (_frameRate != sampleRate || _frame.Length == 0)
            {
                _frameRate = sampleRate;
                _frame = new float[Math.Max(1, sampleRate * FrameMs / 1000)];
                _frameFill = 0;
            }

            int offset = 0;
            while (offset < mono.Length)
            {
                int take = Math.Min(_frame.Length - _frameFill, mono.Length - offset);
                mono.Slice(offset, take).CopyTo(_frame.AsSpan(_frameFill));
                _frameFill += take;
                offset += take;
                if (_frameFill < _frame.Length) break;
                _frameFill = 0;

                double sum = 0;
                foreach (float v in _frame) sum += v * v;
                lastRms = (float)Math.Sqrt(sum / _frame.Length);
                bool? c = OnFrame(lastRms, Environment.TickCount64);
                if (c.HasValue) changed = c;
            }
        }
        LevelChanged?.Invoke(lastRms);
        if (changed.HasValue) SpeakingChanged?.Invoke(changed.Value);
    }

    private bool? OnFrame(float rms, long now)
    {
        _levelHistory[_levelHistoryPos] = rms;
        _levelHistoryPos = (_levelHistoryPos + 1) % FloorWindowFrames;
        if (_levelHistoryCount < FloorWindowFrames) _levelHistoryCount++;
        if (_levelHistoryCount == FloorWindowFrames && _levelHistoryPos % 10 == 0)
        {
            var sorted = (float[])_levelHistory.Clone();
            Array.Sort(sorted);
            _noiseFloor = sorted[FloorWindowFrames / 10];
        }

        float threshold = Math.Max(Threshold, Math.Min(0.15f, _noiseFloor * 3f));
        float call = now - _callLevelTick <= CallLevelHoldMs ? _callLevel : 0f;
        bool leakage = call > 0.01f && rms < call * LeakRatio;
        if (rms > threshold && !leakage)
        {
            _lastVoice = now;
            if (!_speaking)
            {
                _speaking = true;
                _spanStart = now - FrameMs;
                return true;
            }
        }
        else if (_speaking && now - _lastVoice > HangoverMs)
        {
            CloseSpan();
            return false;
        }
        return null;
    }

    private void CloseSpan()
    {
        _speaking = false;
        _spans.Add(new VoiceSpan(_spanStart, _lastVoice));
        long cutoff = Environment.TickCount64 - 120_000;
        _spans.RemoveAll(s => s.End < cutoff);
    }

    public IReadOnlyList<VoiceSpan> SpansBetween(long from, long to)
    {
        lock (_sync)
        {
            var result = _spans.Where(s => s.End >= from && s.Start <= to).ToList();
            if (_speaking && _spanStart <= to) result.Add(new VoiceSpan(_spanStart, Environment.TickCount64));
            return result;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }
}
