using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>One DEEP bullet and the CV card it most likely came from (so a claim can be checked at a glance).</summary>
public sealed record DeepItem(string Text, string Source)
{
    public string SourceText => string.IsNullOrEmpty(Source) ? string.Empty : $"↳ from: {Source}";
}

/// <summary>Profiles, story bank, CV fact cards, prepared answers, ratings and history.</summary>
public sealed partial class MainViewModel
{
    private IReadOnlyList<FactCard> _factCards = Array.Empty<FactCard>();

    public ObservableCollection<JobProfile> Profiles { get; } = new();
    public ObservableCollection<Story> Stories { get; } = new();
    public ObservableCollection<PreparedAnswer> PreparedAnswers { get; } = new();
    public ObservableCollection<FactCard> FactCards { get; } = new();
    public ObservableCollection<DeepItem> DeepItems { get; } = new();
    /// <summary>Questions and answers of this session, newest first.</summary>
    public ObservableCollection<ConversationTurn> History { get; } = new();

    public IReadOnlyList<string> AnswerLengths { get; } = new[] { "Short", "Normal", "Detailed" };
    public IReadOnlyList<string> AnswerTones { get; } = new[] { "Professional", "Friendly", "Simple" };

    [ObservableProperty] private JobProfile _selectedProfile;
    [ObservableProperty] private string _profileName;
    [ObservableProperty] private Story? _selectedStory;
    [ObservableProperty] private PreparedAnswer? _selectedPreparedAnswer;
    [ObservableProperty] private ConversationTurn? _selectedHistoryTurn;
    [ObservableProperty] private string _answerLength;
    [ObservableProperty] private string _answerTone;
    [ObservableProperty] private bool _useFactCards;
    /// <summary>"Behavioural · STAR", "Technical"... for the chip above the answer.</summary>
    [ObservableProperty] private string _questionTypeLabel = string.Empty;
    /// <summary>"⚡ prepared answer" when an answer was shown instantly.</summary>
    [ObservableProperty] private string _answerBadge = string.Empty;
    [ObservableProperty] private string _factCardSummary = string.Empty;

    partial void OnCvTextChanged(string value) => RebuildFactCards(value);

    partial void OnDeepResponseChanged(string value)
    {
        var bullets = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        DeepItems.Clear();
        foreach (var b in bullets)
        {
            string text = b.TrimStart('•', '-', ' ');
            if (text.Length == 0) continue;
            DeepItems.Add(new DeepItem(text, CvKnowledge.FindSource(_factCards, text) ?? string.Empty));
        }
    }

    partial void OnSelectedHistoryTurnChanged(ConversationTurn? value)
    {
        if (value is null) return;
        LiveTranscript = value.Question;
        QuickResponse = value.QuickAnswer;
        DeepResponse = value.DeepAnswer;
        AnswerBadge = $"🕘 from {value.Timestamp:HH:mm}";
        UpdateUnsupportedClaims();
    }

    private void RebuildFactCards(string cv)
    {
        _factCards = CvKnowledge.BuildCards(cv ?? string.Empty);
        FactCards.Clear();
        foreach (var card in _factCards) FactCards.Add(card);
        FactCardSummary = _factCards.Count == 0
            ? "Paste your CV to see how it is split into fact cards."
            : $"{_factCards.Count} fact cards: each job, project and section of your CV. Facts are kept with their company so answers don't mix them up.";
    }

    private void AddTurn(ConversationTurn turn)
    {
        _turns.Add(turn);
        if (_turns.Count > 50) _turns.RemoveAt(0);
        History.Insert(0, turn);
    }

    // ------------------------------------------------------------------ prepared answers + ratings

    /// <summary>A prepared or liked answer for (nearly) the same question, if any.</summary>
    private PreparedAnswer? FindPreparedAnswer(string question)
    {
        var q = CvKnowledge.Terms(question).ToHashSet();
        if (q.Count < 2) return null;
        PreparedAnswer? best = null;
        double bestScore = 0;
        foreach (var p in PreparedAnswers)
        {
            var t = CvKnowledge.Terms(p.Question).ToHashSet();
            if (t.Count < 2) continue;
            double jaccard = (double)q.Intersect(t).Count() / q.Union(t).Count();
            if (jaccard > bestScore)
            {
                bestScore = jaccard;
                best = p;
            }
        }
        return bestScore >= 0.6 ? best : null;
    }

    private bool HasAnswer => !string.IsNullOrWhiteSpace(QuickResponse) && !string.IsNullOrWhiteSpace(_lastHeardText);

    /// <summary>👍: keep this answer and show it instantly if the question comes up again.</summary>
    [RelayCommand]
    private void LikeAnswer()
    {
        if (!HasAnswer) return;
        string question = _lastHeardText;
        var existing = FindPreparedAnswer(question);
        if (existing is not null) PreparedAnswers.Remove(existing);
        PreparedAnswers.Insert(0, new PreparedAnswer { Question = question, QuickAnswer = QuickResponse, DeepAnswer = DeepResponse, Origin = "liked" });
        AnswerBadge = "👍 saved: shown instantly next time";
        SaveSettings();
    }

    /// <summary>👎: forget a saved version of this answer and write a fresh one.</summary>
    [RelayCommand]
    private void DislikeAnswer()
    {
        if (string.IsNullOrWhiteSpace(_lastHeardText)) return;
        var existing = FindPreparedAnswer(_lastHeardText);
        if (existing is not null)
        {
            PreparedAnswers.Remove(existing);
            SaveSettings();
        }
        StartAnswer(_lastHeardText, continuesActive: false, forceFresh: true);
    }

    /// <summary>↻: generate a fresh answer for the last question (skips prepared answers).</summary>
    [RelayCommand]
    private void Regenerate()
    {
        if (string.IsNullOrWhiteSpace(_lastHeardText)) return;
        StartAnswer(_lastHeardText, continuesActive: false, forceFresh: true);
    }

    [RelayCommand]
    private void DeletePreparedAnswer()
    {
        if (SelectedPreparedAnswer is null) return;
        PreparedAnswers.Remove(SelectedPreparedAnswer);
        SaveSettings();
    }

    // ------------------------------------------------------------------ stories

    [RelayCommand]
    private void AddStory()
    {
        var story = new Story { Title = "New story", Tags = "e.g. production bug, deadline, teamwork" };
        Stories.Add(story);
        SelectedStory = story;
    }

    [RelayCommand]
    private void DeleteStory()
    {
        if (SelectedStory is null) return;
        Stories.Remove(SelectedStory);
        SelectedStory = Stories.FirstOrDefault();
    }

    /// <summary>Refresh the story list titles after editing.</summary>
    [RelayCommand]
    private void SaveStories()
    {
        var keep = SelectedStory;
        var all = Stories.ToList();
        Stories.Clear();
        foreach (var s in all) Stories.Add(s);
        SelectedStory = keep;
        SaveSettings();
        StatusDetail = $"Saved {all.Count} stories. They are matched to questions by their tags.";
    }

    // ------------------------------------------------------------------ profiles

    partial void OnSelectedProfileChanged(JobProfile? oldValue, JobProfile newValue)
    {
        if (newValue is null || ReferenceEquals(oldValue, newValue)) return;
        if (oldValue is not null) StoreProfileFields(oldValue);
        LoadProfileFields(newValue);
        StatusDetail = $"Switched to \"{newValue.Name}\". Click Save & Warmup to cache this CV + job.";
    }

    private void StoreProfileFields(JobProfile? profile = null)
    {
        profile ??= SelectedProfile;
        if (profile is null) return;
        profile.CvText = CvText;
        profile.JobDescriptionText = JobDescriptionText;
        profile.ExtraNotes = ExtraNotes;
        profile.Stories = Stories.ToList();
        profile.PreparedAnswers = PreparedAnswers.ToList();
    }

    private void LoadProfileFields(JobProfile profile)
    {
        CvText = profile.CvText;
        JobDescriptionText = profile.JobDescriptionText;
        ExtraNotes = profile.ExtraNotes;
        ProfileName = profile.Name;
        Stories.Clear();
        foreach (var s in profile.Stories) Stories.Add(s);
        PreparedAnswers.Clear();
        foreach (var p in profile.PreparedAnswers) PreparedAnswers.Add(p);
        SelectedStory = Stories.FirstOrDefault();
    }

    [RelayCommand]
    private void NewProfile()
    {
        StoreProfileFields();
        var profile = new JobProfile { Name = $"Interview {Profiles.Count + 1}", CvText = CvText };
        Profiles.Add(profile);
        SelectedProfile = profile;
        JobDescriptionText = string.Empty;
        StatusDetail = "New profile (your CV was copied). Paste the new job description.";
    }

    // Setting the backing field on purpose: switching through the property would store the deleted or renamed
    // profile's fields back into it.
#pragma warning disable MVVMTK0034
    [RelayCommand]
    private void DeleteProfile()
    {
        if (Profiles.Count <= 1 || SelectedProfile is null) return;
        var doomed = SelectedProfile;
        int index = Profiles.IndexOf(doomed);
        _selectedProfile = Profiles[index == 0 ? 1 : index - 1];
        Profiles.Remove(doomed);
        LoadProfileFields(_selectedProfile);
        OnPropertyChanged(nameof(SelectedProfile));
        SaveSettings();
    }

    [RelayCommand]
    private void RenameProfile()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(ProfileName)) return;
        SelectedProfile.Name = ProfileName.Trim();
        var keep = SelectedProfile;
        int index = Profiles.IndexOf(keep);
        Profiles.RemoveAt(index);
        Profiles.Insert(index, keep);
        _selectedProfile = keep;
        OnPropertyChanged(nameof(SelectedProfile));
        SaveSettings();
    }
#pragma warning restore MVVMTK0034
}
