using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>Expert answers for technical questions outside the CV: the built-in library and its tab.</summary>
public sealed partial class MainViewModel
{
    private string _answerQuestion = string.Empty;
    private QuestionType _answerType = QuestionType.General;

    [ObservableProperty] private bool _useTechAnswers;
    [ObservableProperty] private string _techAnswerFilter = string.Empty;
    [ObservableProperty] private TechAnswer? _selectedTechAnswer = TechAnswerLibrary.All[0];

    public ObservableCollection<TechAnswer> FilteredTechAnswers { get; } = new(TechAnswerLibrary.All);

    public int TechAnswerCount => TechAnswerLibrary.All.Count;

    partial void OnUseTechAnswersChanged(bool value) => SaveSettings();

    partial void OnTechAnswerFilterChanged(string value)
    {
        string f = value.Trim();
        var keep = TechAnswerLibrary.All.Where(a => f.Length == 0 ||
            a.Topic.Contains(f, StringComparison.OrdinalIgnoreCase) || a.Category.Contains(f, StringComparison.OrdinalIgnoreCase) ||
            a.Question.Contains(f, StringComparison.OrdinalIgnoreCase) || a.Quick.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
        FilteredTechAnswers.Clear();
        foreach (var a in keep) FilteredTechAnswers.Add(a);
        if (SelectedTechAnswer is null || !keep.Contains(SelectedTechAnswer)) SelectedTechAnswer = keep.FirstOrDefault();
    }

    /// <summary>Shows a library answer on the cards, exactly as when the interviewer asks it.</summary>
    private void ShowTechAnswer(string question, TechAnswer answer, string badge)
    {
        ResetAnswerView();
        CancelGeneration();
        ++_generationId;
        _activeQuestion = string.Empty;
        _turnTracker.AnswerFinished();
        QuickResponse = answer.Quick;
        DeepResponse = answer.Deep;
        AnswerBadge = badge;
        UpdateUnsupportedClaims();
        AddTurn(new ConversationTurn(question, answer.Quick, answer.Deep, DateTime.Now));
        SetStatus(IsListening ? AppStatus.Listening : AppStatus.Idle, $"Expert answer: {answer.Topic}. Press ↻ for a version that links it to your CV.");
    }

    [RelayCommand]
    private void ShowTechAnswerOnCards()
    {
        if (SelectedTechAnswer is not { } a) return;
        _lastHeardText = a.Question;
        LiveTranscript = a.Question;
        TranscriptSource = "preview";
        _answerQuestion = a.Question;
        _answerType = QuestionClassifier.Classify(a.Question);
        QuestionTypeLabel = QuestionClassifier.Label(_answerType);
        ShowTechAnswer(a.Question, a, "📘 expert answer (preview)");
    }

    [RelayCommand]
    private void CopyTechAnswer()
    {
        if (SelectedTechAnswer is not { } a) return;
        CopyToClipboard($"{a.Question}\n\n{a.Quick}\n\n{a.Deep}");
    }

    /// <summary>Copies a library answer into this profile's prepared answers, where it can be edited.</summary>
    [RelayCommand]
    private void AddTechAnswerToPrep()
    {
        if (SelectedTechAnswer is not { } a) return;
        if (PreparedAnswers.Any(p => p.Question == a.Question)) return;
        PreparedAnswers.Insert(0, new PreparedAnswer { Question = a.Question, QuickAnswer = a.Quick, DeepAnswer = a.Deep, Origin = "prep" });
        SaveSettings();
        StatusDetail = $"Added to Prep: \"{a.Question}\". Edit it there to make it yours.";
    }
}
