using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;
using Microsoft.Win32;

namespace HelaO2WhisperCue.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly AppSettings _settings;
    private readonly AudioCaptureHub _audio = new();
    private readonly MicActivityMonitor _mic = new();
    private readonly TurnTracker _turnTracker = new();
    private readonly DispatcherTimer _turnTimer;
    private readonly WhisperTranscriptionService _whisper = new();
    private readonly LocalLlmService _llm = new();
    private readonly List<ConversationTurn> _turns = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _modelGate = new(1, 1);


    private CancellationTokenSource? _generationCts;
    private Task _generationTask = Task.CompletedTask;
    private int _generationId;
    private string _activeQuestion = string.Empty;
    private string _lastHeardText = string.Empty;
    private long _lastLevelUiTick;
    private int _partialPending;
    private CancellationTokenSource? _partialCts;
    private readonly object _speculativeLock = new();
    // Early transcriptions by utterance id: several devices (Teams headset + browser speakers) can be speaking.
    private readonly Dictionary<long, (int Revision, Task<string> Text)> _speculative = new();
    private bool _disposed;

    public MainViewModel(AppSettings settings)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _settings = settings;

        foreach (var profile in settings.Profiles) Profiles.Add(profile);
        _selectedProfile = settings.ActiveProfile;
        _cvText = _selectedProfile.CvText;
        _jobDescriptionText = _selectedProfile.JobDescriptionText;
        _extraNotes = _selectedProfile.ExtraNotes;
        _profileName = _selectedProfile.Name;
        foreach (var story in _selectedProfile.Stories) Stories.Add(story);
        foreach (var prepared in _selectedProfile.PreparedAnswers) PreparedAnswers.Add(prepared);
        RebuildFactCards(_cvText);
        _answerLength = settings.AnswerLength;
        _answerTone = settings.AnswerTone;
        _quickFontSize = settings.QuickFontSize;
        _compactMode = settings.CompactMode;
        _teleprompter = settings.Teleprompter;
        _teleprompterSpeed = settings.TeleprompterSpeed;
        _encryptSettings = settings.EncryptSettings;
        _kvCacheType = settings.KvCacheType;
        _keepWarmCacheOnDisk = settings.KeepWarmCacheOnDisk;
        _lockModelInRam = settings.LockModelInRam;
        _useFactCards = settings.UseFactCards;
        _useTechAnswers = settings.UseTechAnswers;
        _whisperModelPath = settings.WhisperModelPath;
        _llmModelPath = settings.LlmModelPath;
        _selectedModelProfile = ModelProfile.Match(settings.WhisperModelPath, settings.LlmModelPath);
        _silenceThreshold = settings.SilenceThreshold;
        _pauseTriggerMs = settings.PauseTriggerMs;
        _minSpeechMs = settings.MinSpeechMs;
        _cpuThreads = settings.CpuThreads;
        _maxTokens = settings.MaxTokens;
        _contextSize = settings.ContextSize;
        _gpuLayerCount = settings.GpuLayerCount;
        _temperature = settings.Temperature;
        _historyTurns = settings.HistoryTurns;
        _autoAnswer = settings.AutoAnswer;
        _smartFilter = settings.SmartFilter;
        _livePartials = settings.LivePartials;
        _detectMyVoice = settings.DetectMyVoice;
        _micThreshold = settings.MicThreshold;
        _waitForCompleteQuestions = settings.WaitForCompleteQuestions;
        _answeringQuietMs = settings.AnsweringQuietMs;
        _extraWaitMs = settings.ExtraWaitMs;
        _isInvisible = settings.InvisibleMode;
        _isTopmost = settings.Topmost;
        _hideFromTaskbar = settings.HideFromTaskbar;
        _windowOpacity = settings.Opacity;
        _isSetupOpen = string.IsNullOrWhiteSpace(_cvText);

        _audio.LevelChanged += OnAudioLevel;
        _audio.SpeechStarted += OnSpeechStarted;
        _audio.UtteranceReady += segment => _ = HandleUtteranceAsync(segment, forced: false);
        _audio.PartialAudioReady += samples => _ = HandlePartialAsync(samples);
        _audio.SpeechPaused += StartSpeculativeTranscription;
        _audio.CaptureFailed += message => Ui(() => _ = RecoverCaptureAsync(message));
        _audio.DeviceChanged += () => Ui(() => _ = RecoverCaptureAsync(null));

        _mic.SpeakingChanged += speaking => Ui(() => IsUserSpeaking = speaking);
        _audio.LevelChanged += level => _mic.ReportCallLevel(level);
        _mic.CaptureFailed += message => Ui(() =>
        {
            _turnTracker.User = null;
            IsUserSpeaking = false;
            StatusDetail = $"{message}. Continuing without voice detection.";
        });
        ApplyTurnSettings();

        // Releases questions that were held because they sounded unfinished.
        _turnTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _turnTimer.Tick += (_, _) =>
        {
            if (_turnTracker.OnTick() is { } decision) ApplyDecision(decision, sttSeconds: null);
        };
        _turnTimer.Start();

        RefreshDevices();
        foreach (var mic in MicActivityMonitor.GetCaptureDevices()) MicDevices.Add(mic);
        _selectedMicDevice = MicDevices.FirstOrDefault(d => d.Id == settings.MicDeviceId) ?? MicDevices.FirstOrDefault();
        var match = AudioDevices.FirstOrDefault(d => d.Id == settings.AudioDeviceId);
        _selectedAudioDevice = match ?? AudioDevices.FirstOrDefault();
        SetStatus(AppStatus.Idle, "Open Setup, paste your CV + job description, then click Save & Warmup.");
    }

    // ------------------------------------------------------------------ Setup / settings

    [ObservableProperty] private string _cvText;
    [ObservableProperty] private string _jobDescriptionText;
    [ObservableProperty] private string _extraNotes;
    [ObservableProperty] private string _whisperModelPath;
    [ObservableProperty] private string _llmModelPath;
    [ObservableProperty] private ModelProfile _selectedModelProfile;

    public IReadOnlyList<ModelProfile> ModelProfiles { get; } = ModelProfile.All.Append(ModelProfile.Custom).ToList();

    private bool _syncingProfile;

    partial void OnSelectedModelProfileChanged(ModelProfile value)
    {
        if (_syncingProfile || value.Key == ModelProfile.Custom.Key) return;
        _syncingProfile = true;
        WhisperModelPath = value.WhisperModelPath;
        LlmModelPath = value.LlmModelPath;
        _syncingProfile = false;
    }

    partial void OnWhisperModelPathChanged(string value) => SyncProfileWithPaths();

    partial void OnLlmModelPathChanged(string value) => SyncProfileWithPaths();

    private void SyncProfileWithPaths()
    {
        if (_syncingProfile) return;
        _syncingProfile = true;
        SelectedModelProfile = ModelProfile.Match(WhisperModelPath, LlmModelPath);
        _syncingProfile = false;
    }
    [ObservableProperty] private double _silenceThreshold;
    [ObservableProperty] private int _pauseTriggerMs;
    [ObservableProperty] private int _minSpeechMs;
    [ObservableProperty] private int _cpuThreads;
    [ObservableProperty] private int _maxTokens;
    [ObservableProperty] private int _contextSize;
    [ObservableProperty] private int _gpuLayerCount;
    [ObservableProperty] private double _temperature;
    [ObservableProperty] private int _historyTurns;
    [ObservableProperty] private bool _autoAnswer;
    [ObservableProperty] private bool _smartFilter;
    [ObservableProperty] private bool _livePartials;
    [ObservableProperty] private AudioDeviceInfo? _selectedAudioDevice;

    public ObservableCollection<AudioDeviceInfo> AudioDevices { get; } = new();
    public ObservableCollection<AudioDeviceInfo> MicDevices { get; } = new();

    // ----- "me vs them" and unfinished questions
    [ObservableProperty] private bool _detectMyVoice;
    [ObservableProperty] private AudioDeviceInfo? _selectedMicDevice;
    [ObservableProperty] private double _micThreshold;
    [ObservableProperty] private bool _waitForCompleteQuestions;
    [ObservableProperty] private int _extraWaitMs;
    /// <summary>The user is speaking into their microphone right now.</summary>
    [ObservableProperty] private bool _isUserSpeaking;

    partial void OnDetectMyVoiceChanged(bool value)
    {
        OnPropertyChanged(nameof(ThemOnly));
        ApplyTurnSettings();
        if (IsListening) RestartMic();
    }

    partial void OnSelectedMicDeviceChanged(AudioDeviceInfo? value)
    {
        if (IsListening && DetectMyVoice) RestartMic();
    }

    partial void OnMicThresholdChanged(double value) => ApplyTurnSettings();
    partial void OnWaitForCompleteQuestionsChanged(bool value) => ApplyTurnSettings();
    partial void OnExtraWaitMsChanged(int value) => ApplyTurnSettings();

    private void ApplyTurnSettings()
    {
        _mic.Threshold = (float)MicThreshold;
        _turnTracker.WaitForCompleteQuestions = WaitForCompleteQuestions;
        _turnTracker.HoldMs = ExtraWaitMs;
        _turnTracker.AnsweringQuietMs = AnsweringQuietMs;
        _turnTracker.User = DetectMyVoice && _mic.IsCapturing ? _mic : null;
    }

    private void StartMic()
    {
        if (!DetectMyVoice) return;
        try
        {
            _mic.Start(SelectedMicDevice?.Id);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            StatusDetail = $"Microphone not available ({ex.Message}). Continuing without voice detection.";
        }
        ApplyTurnSettings();
    }

    private void RestartMic()
    {
        _mic.Stop();
        IsUserSpeaking = false;
        StartMic();
    }

    // ------------------------------------------------------------------ Window

    [ObservableProperty] private bool _isInvisible;
    [ObservableProperty] private bool _isTopmost;
    [ObservableProperty] private bool _hideFromTaskbar;
    [ObservableProperty] private double _windowOpacity;
    [ObservableProperty] private bool _isSetupOpen;
    [ObservableProperty] private string _captureProtectionText = string.Empty;
    [ObservableProperty] private string _hotkeyText = "Ctrl+Shift+H hide · Ctrl+Shift+Space answer now · Ctrl+Shift+L listen";

    // ------------------------------------------------------------------ Live state

    [ObservableProperty] private AppStatus _status = AppStatus.Idle;
    [ObservableProperty] private string _statusText = "IDLE";
    [ObservableProperty] private string _statusDetail = string.Empty;
    [ObservableProperty] private double _audioLevel;
    [ObservableProperty] private bool _isListening;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isSpeechActive;
    [ObservableProperty] private string _liveTranscript = string.Empty;
    /// <summary>Which output device the last question was heard on (shown when listening to several).</summary>
    [ObservableProperty] private string _transcriptSource = string.Empty;
    [ObservableProperty] private string _partialTranscript = string.Empty;
    [ObservableProperty] private string _manualQuestion = string.Empty;
    [ObservableProperty] private string _quickResponse = string.Empty;
    [ObservableProperty] private string _deepResponse = string.Empty;
    /// <summary>"⚠ Not in your CV: ..." when the answer mentions technologies or industries the CV doesn't.</summary>
    [ObservableProperty] private string _unsupportedClaims = string.Empty;
    [ObservableProperty] private string _latencyText = string.Empty;

    public string ListenButtonText => IsListening ? "■  Stop" : "●  Start Listening";

    partial void OnIsListeningChanged(bool value) => OnPropertyChanged(nameof(ListenButtonText));

    partial void OnSilenceThresholdChanged(double value) => ApplyAudioSettings();
    partial void OnPauseTriggerMsChanged(int value) => ApplyAudioSettings();
    partial void OnMinSpeechMsChanged(int value) => ApplyAudioSettings();
    partial void OnLivePartialsChanged(bool value) => ApplyAudioSettings();

    // ------------------------------------------------------------------ Commands

    [RelayCommand]
    private async Task ToggleListeningAsync()
    {
        if (IsListening)
        {
            StopListening();
            return;
        }

        try
        {
            IsBusy = true;
            await EnsureModelsReadyAsync(_lifetime.Token);

            ApplyAudioSettings();
            _audio.Start(SelectedAudioDevice?.Id);
            StartMic();
            IsListening = true;
            SetStatus(AppStatus.Listening, $"Listening to: {_audio.DeviceName}");
        }
        catch (OperationCanceledException)
        {
            SetStatus(AppStatus.Idle, "Cancelled.");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException or FileNotFoundException or IOException)
        {
            _audio.Stop();
            IsListening = false;
            SetStatus(AppStatus.Error, ex.Message);
        }
        catch (Exception ex)
        {
            _audio.Stop();
            IsListening = false;
            SetStatus(AppStatus.Error, $"Could not start: {ex.Message}");
            Debug.WriteLine(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task TriggerNowAsync()
    {
        if (_turnTracker.ReleaseHeld() is { } held)
        {
            ApplyDecision(held, sttSeconds: null);
            return;
        }

        SpeechSegment? buffered = _audio.IsCapturing ? _audio.ForceFlush() : null;
        if (buffered is not null)
        {
            await HandleUtteranceAsync(buffered, forced: true);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_lastHeardText))
        {
            StartAnswer(_lastHeardText, continuesActive: false);
        }
        else
        {
            StatusDetail = "Nothing heard yet to answer.";
        }
    }

    [RelayCommand]
    private void Clear()
    {
        CancelGeneration();
        _turns.Clear();
        History.Clear();
        ResetAnswerView();
        _turnTracker.Reset();
        _lastHeardText = string.Empty;
        _activeQuestion = string.Empty;
        LiveTranscript = string.Empty;
        TranscriptSource = string.Empty;
        PartialTranscript = string.Empty;
        QuickResponse = string.Empty;
        DeepResponse = string.Empty;
        UnsupportedClaims = string.Empty;
        LatencyText = string.Empty;
        SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle, "Cleared. Conversation history reset.");
    }

    [RelayCommand]
    private void ToggleSetup() => IsSetupOpen = !IsSetupOpen;

    [RelayCommand]
    private async Task SaveAndWarmupAsync()
    {
        try
        {
            IsBusy = true;
            SaveSettings();
            var sw = Stopwatch.StartNew();
            await EnsureModelsReadyAsync(_lifetime.Token);
            var gaps = SkillGapFinder.Find(CvText, JobDescriptionText);
            string gapText = gaps.Count > 0 ? $" Not in your CV (answers stay honest about these): {string.Join(", ", gaps)}." : string.Empty;
            SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle,
                $"Saved. CV + JD cached ({_llm.CachedPrefixTokens} tokens) in {sw.Elapsed.TotalSeconds:0.0}s{WarmupSourceText}.{gapText}");
        }
        catch (OperationCanceledException)
        {
            SetStatus(AppStatus.Idle, "Cancelled.");
        }
        catch (Exception ex)
        {
            SetStatus(AppStatus.Error, ex.Message);
            Debug.WriteLine(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Ask()
    {
        string question = ManualQuestion.Trim();
        if (question.Length == 0) return;
        ManualQuestion = string.Empty;
        _lastHeardText = question;
        LiveTranscript = question;
        TranscriptSource = "typed";
        PartialTranscript = string.Empty;
        StartAnswer(question, continuesActive: false);
    }

    [RelayCommand]
    private void CopyQuick() => CopyToClipboard(QuickResponse);

    [RelayCommand]
    private void CopyDeep() => CopyToClipboard(DeepResponse);

    [RelayCommand]
    private async Task LoadCvFileAsync()
    {
        string? text = await PickDocumentAsync("Load CV");
        if (text is not null) CvText = text;
    }

    [RelayCommand]
    private async Task LoadJdFileAsync()
    {
        string? text = await PickDocumentAsync("Load Job Description");
        if (text is not null) JobDescriptionText = text;
    }

    [RelayCommand]
    private void BrowseWhisperModel()
    {
        string? path = PickFile("Select Whisper model", "Whisper ggml model (*.bin)|*.bin|All files (*.*)|*.*", WhisperModelPath);
        if (path is not null) WhisperModelPath = path;
    }

    [RelayCommand]
    private void BrowseLlmModel()
    {
        string? path = PickFile("Select GGUF model", "GGUF model (*.gguf)|*.gguf|All files (*.*)|*.*", LlmModelPath);
        if (path is not null) LlmModelPath = path;
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        string? currentId = SelectedAudioDevice?.Id;
        AudioDevices.Clear();
        foreach (var device in AudioCaptureService.GetRenderDevices()) AudioDevices.Add(device);
        SelectedAudioDevice = AudioDevices.FirstOrDefault(d => d.Id == currentId) ?? AudioDevices.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.SettingsDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppSettings.SettingsDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            StatusDetail = ex.Message;
        }
    }

    // ------------------------------------------------------------------ Pipeline

    private async Task EnsureModelsReadyAsync(CancellationToken ct)
    {
        await _modelGate.WaitAsync(ct);
        AppStatus before = Status;
        try
        {
            string whisperPath = AppSettings.ResolvePath(WhisperModelPath);
            string llmPath = AppSettings.ResolvePath(LlmModelPath);
            int threads = Math.Clamp(CpuThreads, 1, Environment.ProcessorCount);

            if (!File.Exists(whisperPath))
                throw new FileNotFoundException($"Whisper model not found:\n{whisperPath}\nRun scripts\\download-models.ps1 or browse to the file in Setup.");
            if (!File.Exists(llmPath))
                throw new FileNotFoundException($"LLM model not found:\n{llmPath}\nRun scripts\\download-models.ps1 or browse to the file in Setup.");

            SetStatus(AppStatus.LoadingModels, "Loading Whisper speech model…");
            string vocabulary = WhisperTranscriptionService.BuildVocabularyPrompt(CvText, JobDescriptionText);
            await _whisper.LoadAsync(whisperPath, threads, vocabulary, ct);

            SetStatus(AppStatus.LoadingModels, "Loading language model (first time can take ~10-30 s)…");
            _llm.DiskCacheDirectory = KeepWarmCacheOnDisk ? AppSettings.WarmCacheDirectory : null;
            await _llm.LoadAsync(new LlmLoadOptions(llmPath, ContextSize, threads, GpuLayerCount, KvCacheType, LockModelInRam), ct);

            SetStatus(AppStatus.LoadingModels, "Caching CV + job description in the model (KV cache warm-up)…");
            await _llm.WarmupAsync(BuildSystemPrompt(), ct);
            UpdateMemoryInfo();
        }
        finally
        {
            _modelGate.Release();
            if (Status == AppStatus.LoadingModels)
                SetStatus(before == AppStatus.LoadingModels ? AppStatus.Idle : before, string.Empty);
        }
    }

    private async Task HandleUtteranceAsync(SpeechSegment segment, bool forced)
    {
        if (_disposed || !_whisper.IsLoaded) return;
        try
        {
            var sw = Stopwatch.StartNew();
            string text = await TakeSpeculativeOrTranscribeAsync(segment);
            double sttSeconds = sw.Elapsed.TotalSeconds;

            Ui(() =>
            {
                IsSpeechActive = false;
                PartialTranscript = string.Empty;
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (Status == AppStatus.Listening) StatusDetail = "Heard audio but no clear speech.";
                    return;
                }

                // Who spoke, is the question finished, does it continue the previous one? See TurnTracker.
                var decision = _turnTracker.OnTranscript(text, segment, forced, AutoAnswer, SmartFilter);
                if (decision.Action != TurnAction.Ignore || decision.Reason != "that was your own voice")
                    TranscriptSource = segment.Source;
                ApplyDecision(decision, sttSeconds);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Ui(() => SetStatus(AppStatus.Error, $"Transcription failed: {ex.Message}"));
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// The speaker has been quiet for a moment: start transcribing now instead of waiting for the full pause.
    /// If they keep talking the result is simply discarded.
    /// </summary>
    private void StartSpeculativeTranscription(SpeechSegment segment)
    {
        if (_disposed || !_whisper.IsLoaded) return;
        lock (_speculativeLock)
        {
            _speculative[segment.UtteranceId] = (segment.Revision, TranscribeWithPriorityAsync(segment.Samples));
        }
    }

    private async Task<string> TakeSpeculativeOrTranscribeAsync(SpeechSegment segment)
    {
        Task<string>? early = null;
        lock (_speculativeLock)
        {
            if (_speculative.Remove(segment.UtteranceId, out var s) && s.Revision == segment.Revision) early = s.Text;
            // Drop leftovers from utterances that ended without a final segment (too short, device restarted).
            if (_speculative.Count > 8) _speculative.Clear();
        }

        if (early is not null)
        {
            try
            {
                return await early;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_lifetime.IsCancellationRequested)
            {
                Debug.WriteLine($"Early transcription failed, retrying: {ex.Message}");
            }
        }
        return await TranscribeWithPriorityAsync(segment.Samples);
    }

    /// <summary>Final transcription gets the CPU: stop any live preview and pause answer streaming meanwhile.</summary>
    private async Task<string> TranscribeWithPriorityAsync(float[] samples)
    {
        try { _partialCts?.Cancel(); } catch (ObjectDisposedException) { }
        using (_llm.YieldCpu())
        {
            return await _whisper.TranscribeAsync(samples, _lifetime.Token);
        }
    }

    private async Task HandlePartialAsync(float[] samples)
    {
        if (_disposed || !LivePartials || !_whisper.IsLoaded) return;
        // Never queue partials and never compete with the LLM while it is producing an answer.
        if (!_generationTask.IsCompleted) return;
        if (Interlocked.Exchange(ref _partialPending, 1) == 1) return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _partialCts = cts;
        try
        {
            string? text = await _whisper.TryTranscribePartialAsync(samples, cts.Token);
            if (!string.IsNullOrWhiteSpace(text))
                Ui(() => { if (IsSpeechActive) PartialTranscript = text; });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Partial transcription failed: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _partialCts, null, cts);
            cts.Dispose();
            Interlocked.Exchange(ref _partialPending, 0);
        }
    }

    /// <summary>
    /// Cancel whatever is being generated and start answering <paramref name="question"/>. UI thread only.
    /// <paramref name="continuesActive"/>: the question is the in-progress one plus more words (not a new question).
    /// </summary>
    private void StartAnswer(string question, bool continuesActive, bool forceFresh = false)
    {
        if (!_llm.IsLoaded)
        {
            SetStatus(AppStatus.Error, "Models are not loaded yet. Click Save & Warmup Cache or Start Listening.");
            return;
        }

        // A new question is replacing an answer that is still streaming: keep what was already shown in the
        // history, otherwise a follow-up such as "can you go deeper on that?" has nothing to refer to.
        if (!continuesActive && !_generationTask.IsCompleted && !string.IsNullOrEmpty(_activeQuestion)
            && !string.IsNullOrWhiteSpace(QuickResponse) && _activeQuestion != question)
        {
            AddTurn(new ConversationTurn(_activeQuestion, QuickResponse, DeepResponse, DateTime.Now));
        }

        ResetAnswerView();
        var type = QuestionClassifier.Classify(question);
        QuestionTypeLabel = QuestionClassifier.Label(type);
        _answerQuestion = question;
        _answerType = type;

        // Prepared before the call or saved with 👍: show it instantly instead of generating.
        if (!forceFresh && FindPreparedAnswer(question) is { } prepared)
        {
            CancelGeneration();
            ++_generationId;
            _activeQuestion = string.Empty;
            _turnTracker.AnswerFinished();
            QuickResponse = prepared.QuickAnswer;
            DeepResponse = prepared.DeepAnswer;
            AnswerBadge = prepared.Origin == "liked" ? "👍 your saved answer" : "⚡ prepared answer";
            UpdateUnsupportedClaims();
            AddTurn(new ConversationTurn(question, prepared.QuickAnswer, prepared.DeepAnswer, DateTime.Now));
            SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle, "Shown instantly from your prepared answers. Press ↻ for a fresh one.");
            return;
        }

        // "What is a deadlock?": a textbook question with an expert answer in the library. Instant and correct.
        if (!forceFresh && UseTechAnswers && TechAnswerLibrary.FindInstant(question, type) is { } reference)
        {
            ShowTechAnswer(question, reference, "📘 expert answer · ↻ for one in your words");
            return;
        }
        AnswerBadge = string.Empty;

        CancelGeneration();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _generationCts = cts;
        int id = ++_generationId;
        _activeQuestion = question;
        _turnTracker.AnswerStarted(question);

        // A continued question keeps the previous answer on screen until the new one starts (no blank flash).
        if (!continuesActive)
        {
            QuickResponse = string.Empty;
            DeepResponse = string.Empty;
            UnsupportedClaims = string.Empty;
        }
        SetStatus(AppStatus.Thinking, string.Empty);

        string systemPrompt = BuildSystemPrompt();
        string userMessage = BuildUserMessage(question, type);
        int maxTokens = MaxTokens;
        float temperature = (float)Temperature;
        int bullets = PromptBuilder.BulletCount(AnswerLength);
        string opening = PromptBuilder.HonestOpening(question, CvText, type, out var avoid);
        // The honest opening is fixed text: show it at once, so they can start saying it while the rest is written.
        if (opening.Length > 0)
        {
            QuickResponse = opening + " …";
            DeepResponse = string.Empty;
            UnsupportedClaims = string.Empty;
        }

        _generationTask = RunGenerationAsync(id, question, systemPrompt, userMessage, bullets, maxTokens, temperature, cts, opening, avoid);
    }

    /// <summary>The question plus its relevant CV fact cards, a matching story, the type hint and follow-up history.</summary>
    private string BuildUserMessage(string question, QuestionType type)
    {
        // A knowledge question ("How does Kafka work?") needs the topic, not CV lines: skipping the cards keeps the
        // DEEP bullets technical, and the shorter prompt starts the answer sooner. The whole CV is still in the
        // cached system prompt for an honest link to my own work.
        bool knowledge = QuestionClassifier.IsKnowledgeQuestion(type) && !QuestionClassifier.AsksAboutMyExperience(question);
        // "Have you used Kafka?" shares no words with a CV that lacks Kafka: look up the nearest real work instead.
        string related = knowledge ? string.Empty : SkillGapFinder.RelatedTerms(SkillGapFinder.FindMissingFromCv(question, CvText));
        var cards = knowledge ? Array.Empty<(FactCard, double)>() : CvKnowledge.ForQuestion(_factCards, (question + " " + related).Trim(), type);
        if (related.Length > 0) cards = cards.Take(1).ToList(); // the single closest job: every prompt token delays the answer
        string facts = UseFactCards ? CvKnowledge.FormatForPrompt(cards, (question + " " + related).Trim()) : string.Empty;
        string story = knowledge ? string.Empty : CvKnowledge.FindStory(Stories.ToList(), question)?.ToPromptText() ?? string.Empty;
        string reference = UseTechAnswers && QuestionClassifier.IsKnowledgeQuestion(type) ? TechAnswerLibrary.ReferenceFor(question) : string.Empty;
        var history = _turns.TakeLast(Math.Max(0, HistoryTurns)).ToList();
        return PromptBuilder.BuildUserMessage(question, history, CvText, new AnswerContext(facts, story, QuestionClassifier.Hint(type), type, reference));
    }

    private async Task RunGenerationAsync(int id, string question, string systemPrompt, string userMessage, int bullets,
        int maxTokens, float temperature, CancellationTokenSource cts, string opening = "", IReadOnlyList<string>? avoid = null)
    {
        var parser = new DualResponseParser();
        // The forced honest opening ("I haven't used Kafka directly, but") is part of the answer: show it too.
        if (opening.Length > 0) parser.Append(opening);
        bool firstPiece = true;
        try
        {
            var stats = await _llm.GenerateAsync(systemPrompt, userMessage, maxTokens, temperature, piece =>
            {
                var (quick, deep) = parser.Append(piece);
                Ui(() =>
                {
                    if (id != _generationId) return;
                    if (firstPiece)
                    {
                        firstPiece = false;
                        SetStatus(AppStatus.Streaming, string.Empty);
                    }
                    QuickResponse = quick;
                    DeepResponse = deep;
                    UpdateUnsupportedClaims();
                });
            }, cts.Token, maxBullets: bullets,
                prefill: PromptBuilder.QuickTag + "\n" + opening, bannedWords: avoid);

            var (finalQuick, finalDeep) = parser.Complete();
            Ui(() =>
            {
                if (id != _generationId) return;
                QuickResponse = finalQuick;
                DeepResponse = finalDeep;
                UpdateUnsupportedClaims();
                AddTurn(new ConversationTurn(question, finalQuick, finalDeep, DateTime.Now));

                double tps = stats.GeneratedTokens / Math.Max(0.001, (stats.Total - stats.TimeToFirstToken).TotalSeconds);
                string stt = LatencyText.StartsWith("speech", StringComparison.Ordinal) ? LatencyText.Split(" · ")[0] + " · " : string.Empty;
                LatencyText = $"{stt}first word {stats.TimeToFirstToken.TotalSeconds:0.0}s · {tps:0} tok/s";
                _activeQuestion = string.Empty;
                _turnTracker.AnswerFinished();
                SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle, string.Empty);
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer question, Clear, or app shutdown.
        }
        catch (Exception ex)
        {
            Ui(() =>
            {
                if (id != _generationId) return;
                _activeQuestion = string.Empty;
                _turnTracker.AnswerFinished();
                SetStatus(AppStatus.Error, $"Answer failed: {ex.Message}");
            });
            Debug.WriteLine(ex);
        }
        finally
        {
            cts.Dispose();
            Ui(() => { if (ReferenceEquals(_generationCts, cts)) _generationCts = null; });
        }
    }

    private void CancelGeneration()
    {
        try
        {
            _generationCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _generationCts = null;
    }

    private int _recovering;

    /// <summary>
    /// Headphones plugged in or unplugged, Bluetooth switching to hands-free, default device changed: reconnect to
    /// the right output automatically so listening survives the change mid-call.
    /// </summary>
    private async Task RecoverCaptureAsync(string? failure)
    {
        if (!IsListening || Interlocked.Exchange(ref _recovering, 1) == 1) return;
        try
        {
            for (int attempt = 1; attempt <= 3 && IsListening; attempt++)
            {
                await Task.Delay(attempt == 1 ? 700 : 1500); // let Windows finish switching devices
                if (!IsListening) return;
                try
                {
                    _audio.Stop();
                    ApplyAudioSettings();
                    _audio.Start(SelectedAudioDevice?.Id);
                    SetStatus(Status is AppStatus.Thinking or AppStatus.Streaming ? Status : AppStatus.Listening,
                        $"Audio device changed — now listening to: {_audio.DeviceName}");
                    return;
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
                {
                    failure = ex.Message;
                }
            }

            _audio.Stop();
            IsListening = false;
            SetStatus(AppStatus.Error, $"Lost the audio device: {failure ?? "unknown error"}. Pick a device in Setup and press Start.");
        }
        finally
        {
            Interlocked.Exchange(ref _recovering, 0);
        }
    }

    private void StopListening()
    {
        _audio.Stop();
        _mic.Stop();
        IsUserSpeaking = false;
        ApplyTurnSettings();
        _turnTracker.Reset();
        IsListening = false;
        IsSpeechActive = false;
        AudioLevel = 0;
        PartialTranscript = string.Empty;
        SetStatus(AppStatus.Idle, "Stopped listening.");
    }

    private void ApplyAudioSettings()
    {
        _audio.SilenceThreshold = (float)SilenceThreshold;
        _audio.PauseTriggerMs = PauseTriggerMs;
        _audio.MinSpeechMs = MinSpeechMs;
        _audio.EmitPartials = LivePartials;
        _audio.ApplySettings();
    }

    private void UpdateUnsupportedClaims()
    {
        var claims = SkillGapFinder.FindUnsupportedClaims($"{QuickResponse}\n{DeepResponse}", CvText);
        if (claims.Count > 0)
        {
            UnsupportedClaims = $"⚠ Not in your CV: {string.Join(", ", claims)}. Only say it if true.";
            return;
        }
        // "What is Kafka?" with no Kafka in the CV: the explanation is fine, a claim would not be.
        var missing = QuestionClassifier.IsKnowledgeQuestion(_answerType) ? SkillGapFinder.FindMissingFromCv(_answerQuestion, CvText) : Array.Empty<string>();
        UnsupportedClaims = missing.Count == 0 ? string.Empty
            : $"ℹ {string.Join(", ", missing.Select(SkillGapFinder.SpokenName))} isn't in your CV: explain it, but don't say you've used it.";
    }

    private string BuildSystemPrompt() => PromptBuilder.BuildSystemPrompt(CvText, JobDescriptionText, ExtraNotes, AnswerLength, AnswerTone);

    private void OnAudioLevel(float rms)
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastLevelUiTick) < 50 && rms > 0) return;
        Interlocked.Exchange(ref _lastLevelUiTick, now);
        // Map RMS to a perceptual 0..1 meter (-60 dB .. 0 dB).
        double db = 20 * Math.Log10(Math.Max(rms, 1e-6));
        double level = Math.Clamp((db + 60) / 60, 0, 1);
        Ui(() => AudioLevel = level);
    }

    private void OnSpeechStarted() => Ui(() =>
    {
        IsSpeechActive = true;
        _turnTracker.OnSpeechStarted();
        if (_turnTracker.HeldQuestion is null) PartialTranscript = "…";
    });

    /// <summary>Carry out what the turn tracker decided. UI thread only.</summary>
    private void ApplyDecision(TurnDecision decision, double? sttSeconds)
    {
        if (sttSeconds is { } stt) LatencyText = $"speech→text {stt:0.0}s";
        switch (decision.Action)
        {
            case TurnAction.Answer:
                _lastHeardText = decision.Question;
                LiveTranscript = decision.Question;
                PartialTranscript = string.Empty;
                StartAnswer(decision.Question, decision.ContinuesActive);
                if (decision.Reason.Length > 0) StatusDetail = $"Answering ({decision.Reason}).";
                break;

            case TurnAction.Hold:
                _lastHeardText = decision.Question;
                LiveTranscript = decision.Question;
                PartialTranscript = "… waiting: the question sounds unfinished";
                if (Status is not (AppStatus.Thinking or AppStatus.Streaming)) SetStatus(AppStatus.Waiting, string.Empty);
                break;

            case TurnAction.Ignore:
                if (decision.Reason == "that was your own voice")
                {
                    StatusDetail = "Ignored your own voice coming back through the call audio.";
                    break;
                }
                if (decision.Reason == "same sentence heard on two devices") break;
                if (IsReactionWhileAnswering(decision.Reason))
                {
                    // Keep the question, its answer, and what 👍/↻ act on: they only reacted to what you're saying.
                    StatusDetail = $"They said \"{Shorten(decision.Question, 60)}\" while you were answering: your answer stays.";
                    break;
                }
                _lastHeardText = decision.Question;
                LiveTranscript = decision.Question;
                StatusDetail = decision.Reason switch
                {
                    "not a question" => "Not a question — press Trigger Now to answer anyway.",
                    "auto-answer is off" => "Auto-answer is off — press Trigger Now to answer.",
                    _ => $"Not answered: {decision.Reason}.",
                };
                if (Status == AppStatus.Waiting) SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle, string.Empty);
                break;
        }
    }

    public static bool LooksLikeQuestion(string text) => TurnTracker.LooksLikeQuestion(text);

    // ------------------------------------------------------------------ Helpers

    private void SetStatus(AppStatus status, string detail)
    {
        Status = status;
        StatusText = status switch
        {
            AppStatus.Idle => "IDLE",
            AppStatus.LoadingModels => "LOADING MODELS",
            AppStatus.Listening => "LISTENING",
            AppStatus.Thinking => "THINKING",
            AppStatus.Streaming => "STREAMING",
            AppStatus.Waiting => "WAITING",
            AppStatus.Error => "ERROR",
            _ => status.ToString().ToUpperInvariant(),
        };
        if (!string.IsNullOrEmpty(detail) || status is AppStatus.Thinking or AppStatus.Streaming) StatusDetail = detail;
    }

    private void Ui(Action action)
    {
        if (_disposed) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
    }

    private void CopyToClipboard(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                StatusDetail = "Copied to clipboard.";
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(30); // clipboard briefly locked by another app
            }
        }
        StatusDetail = "Clipboard is busy — try again.";
    }

    private async Task<string?> PickDocumentAsync(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = DocumentTextLoader.FileDialogFilter, CheckFileExists = true };
        if (dialog.ShowDialog() != true) return null;
        try
        {
            return await DocumentTextLoader.LoadAsync(dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            SetStatus(AppStatus.Error, $"Could not read file: {ex.Message}");
            return null;
        }
    }

    private static string? PickFile(string title, string filter, string current)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        try
        {
            string resolved = AppSettings.ResolvePath(current);
            string? dir = Path.GetDirectoryName(resolved);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dialog.InitialDirectory = dir;
        }
        catch (ArgumentException)
        {
        }
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>Copy the view-model state into settings and write settings.json.</summary>
    public void SaveSettings()
    {
        StoreProfileFields();
        _settings.Profiles = Profiles.ToList();
        _settings.ActiveProfileIndex = Math.Max(0, Profiles.IndexOf(SelectedProfile));
        _settings.AnswerLength = AnswerLength;
        _settings.AnswerTone = AnswerTone;
        _settings.QuickFontSize = QuickFontSize;
        _settings.CompactMode = CompactMode;
        _settings.Teleprompter = Teleprompter;
        _settings.TeleprompterSpeed = TeleprompterSpeed;
        _settings.EncryptSettings = EncryptSettings;
        _settings.KvCacheType = KvCacheType;
        _settings.KeepWarmCacheOnDisk = KeepWarmCacheOnDisk;
        _settings.LockModelInRam = LockModelInRam;
        _settings.UseFactCards = UseFactCards;
        _settings.UseTechAnswers = UseTechAnswers;
        _settings.AudioDeviceId = SelectedAudioDevice?.Id ?? string.Empty;
        _settings.WhisperModelPath = WhisperModelPath;
        _settings.LlmModelPath = LlmModelPath;
        _settings.SilenceThreshold = SilenceThreshold;
        _settings.PauseTriggerMs = PauseTriggerMs;
        _settings.MinSpeechMs = MinSpeechMs;
        _settings.CpuThreads = CpuThreads;
        _settings.MaxTokens = MaxTokens;
        _settings.ContextSize = ContextSize;
        _settings.GpuLayerCount = GpuLayerCount;
        _settings.Temperature = Temperature;
        _settings.HistoryTurns = HistoryTurns;
        _settings.AutoAnswer = AutoAnswer;
        _settings.SmartFilter = SmartFilter;
        _settings.LivePartials = LivePartials;
        _settings.DetectMyVoice = DetectMyVoice;
        _settings.MicDeviceId = SelectedMicDevice?.Id ?? string.Empty;
        _settings.MicThreshold = MicThreshold;
        _settings.WaitForCompleteQuestions = WaitForCompleteQuestions;
        _settings.AnsweringQuietMs = AnsweringQuietMs;
        _settings.ExtraWaitMs = ExtraWaitMs;
        _settings.InvisibleMode = IsInvisible;
        _settings.Topmost = IsTopmost;
        _settings.HideFromTaskbar = HideFromTaskbar;
        _settings.Opacity = WindowOpacity;
        try
        {
            _settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusDetail = $"Could not save settings: {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _turnTimer.Stop();
        _audio.Dispose();
        _mic.Dispose();
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        CancelGeneration();
        try
        {
            await _generationTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
        }

        _llm.Dispose();
        await _whisper.DisposeAsync();
        _lifetime.Dispose();
        _modelGate.Dispose();
    }
}
