using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>
/// While you answer: the answer stays, "Them only" mode, and ◀ ▶ to look back at earlier answers.
/// </summary>
public sealed partial class MainViewModel
{
    // Index into _turns of the earlier answer on screen, or -1 for the latest one.
    private int _viewIndex = -1;

    /// <summary>"2 / 5" while an earlier answer is shown; empty for the latest.</summary>
    [ObservableProperty] private string _answerPosition = string.Empty;

    /// <summary>Seconds of silence after which you are done answering (thinking pauses shorter than this don't count).</summary>
    [ObservableProperty] private int _answeringQuietMs;

    partial void OnAnsweringQuietMsChanged(int value) => ApplyTurnSettings();

    /// <summary>
    /// "Them only": listen to the interviewer (what the speakers play) and never open the microphone. The
    /// microphone is never transcribed anyway; it only tells WhisperCue when you are speaking.
    /// </summary>
    public bool ThemOnly
    {
        get => !DetectMyVoice;
        set => DetectMyVoice = !value;
    }

    partial void OnIsUserSpeakingChanged(bool value)
    {
        if (value && IsListening && _viewIndex < 0 && !string.IsNullOrWhiteSpace(QuickResponse) && string.IsNullOrEmpty(_activeQuestion))
            StatusDetail = "You're answering: the answer stays until they ask a new question.";
    }

    /// <summary>The interviewer reacted while you were answering ("right", "OK, makes sense"): keep everything.</summary>
    private static bool IsReactionWhileAnswering(string reason) =>
        reason is "interviewer reacting while you answer" or "short interjection while you were speaking";

    private static string Shorten(string text, int max)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "…";
    }

    private void ResetAnswerView()
    {
        _viewIndex = -1;
        AnswerPosition = string.Empty;
    }

    [RelayCommand]
    private void ShowEarlierAnswer()
    {
        if (!string.IsNullOrEmpty(_activeQuestion) || _turns.Count == 0) return; // an answer is streaming
        bool latestSaved = _turns[^1].QuickAnswer == QuickResponse;
        int current = _viewIndex >= 0 ? _viewIndex : latestSaved ? _turns.Count - 1 : _turns.Count;
        if (current - 1 < 0) return;
        ShowTurn(current - 1);
    }

    [RelayCommand]
    private void ShowLaterAnswer()
    {
        if (_viewIndex < 0) return;
        if (_viewIndex + 1 >= _turns.Count - 1)
        {
            ShowTurn(_turns.Count - 1);
            ResetAnswerView();
            AnswerBadge = string.Empty;
            return;
        }
        ShowTurn(_viewIndex + 1);
    }

    private void ShowTurn(int index)
    {
        var turn = _turns[index];
        _viewIndex = index;
        AnswerPosition = $"{index + 1} / {_turns.Count}";
        QuickResponse = turn.QuickAnswer;
        DeepResponse = turn.DeepAnswer;
        LiveTranscript = turn.Question;
        TranscriptSource = "earlier answer";
        _lastHeardText = turn.Question; // 👍 and ↻ act on the answer you are looking at
        _answerQuestion = turn.Question;
        _answerType = QuestionClassifier.Classify(turn.Question);
        QuestionTypeLabel = QuestionClassifier.Label(_answerType);
        AnswerBadge = index == _turns.Count - 1 ? string.Empty : "◀ earlier answer";
        UpdateUnsupportedClaims();
    }
}
