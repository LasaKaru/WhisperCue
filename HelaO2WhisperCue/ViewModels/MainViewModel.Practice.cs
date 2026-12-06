using System.Speech.Synthesis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>
/// Practice mode: the app asks a likely question out loud, records the spoken answer from the microphone,
/// transcribes it and scores it against the CV and job description, with an improved version.
/// </summary>
public sealed partial class MainViewModel
{
    private const int PracticeMaxSeconds = 120;
    private const int PracticeSilenceStopMs = 2500;

    private CancellationTokenSource? _practiceCts;
    private TaskCompletionSource? _practiceDone;
    private int _practiceIndex = -1;

    [ObservableProperty] private bool _isPracticing;
    [ObservableProperty] private string _practiceQuestion = string.Empty;
    [ObservableProperty] private string _practiceStatus = "Practise out loud: the app asks a likely question, listens to your answer, and coaches you.";
    [ObservableProperty] private string _practiceTranscript = string.Empty;
    [ObservableProperty] private string _practiceFeedback = string.Empty;
    [ObservableProperty] private bool _speakPracticeQuestions = true;

    [RelayCommand]
    private async Task NextPracticeQuestionAsync()
    {
        if (IsPracticing)
        {
            _practiceDone?.TrySetResult(); // "Done" while recording
            return;
        }

        IsPracticing = true;
        _practiceCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _practiceCts.Token;
        bool startedMic = false;
        try
        {
            if (IsListening) StopListening(); // the app's own voice must not be answered as an interviewer
            PracticeStatus = "Loading models…";
            await EnsureModelsReadyAsync(ct);

            if (PracticeQuestions.Count == 0)
            {
                PracticeStatus = "Choosing likely questions for this job…";
                foreach (var q in await GenerateLikelyQuestionsAsync(ct)) PracticeQuestions.Add(q);
            }
            _practiceIndex = (_practiceIndex + 1) % PracticeQuestions.Count;
            PracticeQuestion = PracticeQuestions[_practiceIndex];
            PracticeTranscript = string.Empty;
            PracticeFeedback = string.Empty;

            if (SpeakPracticeQuestions)
            {
                PracticeStatus = "🔊 Asking the question…";
                await SpeakAsync(PracticeQuestion, ct);
            }

            if (!_mic.IsCapturing)
            {
                _mic.Start(SelectedMicDevice?.Id);
                startedMic = true;
            }
            _mic.StartRecording();
            _practiceDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PracticeStatus = "🎙 Your turn: answer out loud. It stops after a 2.5 s pause, or press Done.";

            long started = Environment.TickCount64;
            long lastVoice = 0;
            bool spoke = false;
            while (!_practiceDone.Task.IsCompleted)
            {
                await Task.WhenAny(_practiceDone.Task, Task.Delay(100, ct));
                long now = Environment.TickCount64;
                if (_mic.IsSpeaking) { spoke = true; lastVoice = now; }
                if (spoke && now - lastVoice > PracticeSilenceStopMs) break;
                if (now - started > PracticeMaxSeconds * 1000) break;
                if (!spoke && now - started > 20_000)
                {
                    PracticeStatus = "Didn't hear you. Check the microphone in the Voice tab, then try again.";
                    _mic.StopRecording();
                    return;
                }
            }

            float[] audio = _mic.StopRecording();
            PracticeStatus = "Transcribing your answer…";
            PracticeTranscript = await TranscribeLongAsync(audio, ct);
            if (string.IsNullOrWhiteSpace(PracticeTranscript))
            {
                PracticeStatus = "Couldn't make out the answer. Try again a bit closer to the microphone.";
                return;
            }

            PracticeStatus = "Scoring your answer…";
            PracticeFeedback = string.Empty;
            await _llm.CompleteAsync(BuildSystemPrompt(),
                "This is interview PRACTICE. Coach me.\n" +
                $"Question: {PracticeQuestion}\n" +
                $"My spoken answer (automatic transcript): \"{PracticeTranscript}\"\n\n" +
                "Reply in exactly this form:\n" +
                "Score: <1-10>/10\n" +
                "Good: <one sentence on what worked>\n" +
                "Improve: <two short, specific tips: a real example from my CV, a result, fewer filler words, the job's keywords>\n" +
                "Stronger answer: <2-3 sentences I could say instead, using only facts from my CV>\n\n" +
                "Never invent numbers, percentages or results. If a number would help but my CV has none, write [your number] so I fill in a real one.",
                320, 0.3f, ct, piece => Ui(() => PracticeFeedback += piece));
            PracticeStatus = "Done. Press Next question to continue.";
        }
        catch (OperationCanceledException)
        {
            PracticeStatus = "Practice stopped.";
        }
        catch (Exception ex)
        {
            PracticeStatus = $"Practice failed: {ex.Message}";
        }
        finally
        {
            if (_mic.IsRecording) _mic.StopRecording();
            if (startedMic) _mic.Stop();
            IsPracticing = false;
            _practiceCts?.Dispose();
            _practiceCts = null;
        }
    }

    [RelayCommand]
    private void StopPractice() => _practiceCts?.Cancel();

    /// <summary>Whisper decodes one 30 s window at a time: transcribe long answers in 25 s pieces.</summary>
    private async Task<string> TranscribeLongAsync(float[] audio, CancellationToken ct)
    {
        const int chunk = AudioCaptureService.TargetSampleRate * 25;
        var parts = new List<string>();
        for (int offset = 0; offset < audio.Length; offset += chunk)
        {
            var piece = audio.AsSpan(offset, Math.Min(chunk, audio.Length - offset)).ToArray();
            if (piece.Length < AudioCaptureService.TargetSampleRate / 2) break;
            parts.Add(await _whisper.TranscribeAsync(piece, ct));
        }
        return string.Join(' ', parts.Where(p => p.Length > 0)).Trim();
    }

    private static Task SpeakAsync(string text, CancellationToken ct) => Task.Run(() =>
    {
        using var synth = new SpeechSynthesizer();
        synth.SetOutputToDefaultAudioDevice();
        synth.Rate = 0;
        var prompt = synth.SpeakAsync(text);
        while (!prompt.IsCompleted)
        {
            if (ct.IsCancellationRequested)
            {
                synth.SpeakAsyncCancelAll();
                break;
            }
            Thread.Sleep(50);
        }
    }, ct);
}
