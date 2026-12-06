using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;
using Microsoft.Win32;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>Prep pack (likely questions + ready answers), interview summary export and thank-you email.</summary>
public sealed partial class MainViewModel
{
    private CancellationTokenSource? _prepCts;

    public ObservableCollection<string> PracticeQuestions { get; } = new();

    [ObservableProperty] private bool _isPreparing;
    [ObservableProperty] private string _prepStatus = "Generate likely questions with ready answers before the call: matching questions are then answered instantly.";
    [ObservableProperty] private double _prepProgress;
    [ObservableProperty] private string _thankYouDraft = string.Empty;

    private static readonly string[] FallbackQuestions =
    {
        "Tell me about yourself.",
        "Why do you want this job?",
        "Tell me about a time you solved a difficult technical problem.",
        "Tell me about a time you worked under a tight deadline.",
        "How do you make sure your code is well tested?",
        "Describe the architecture of a system you built.",
        "What is your biggest weakness?",
        "Where do you see yourself in five years?",
        "What are your salary expectations?",
        "Do you have any questions for us?",
    };

    [RelayCommand]
    private async Task GeneratePrepPackAsync()
    {
        if (IsPreparing)
        {
            _prepCts?.Cancel();
            return;
        }
        IsPreparing = true;
        _prepCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _prepCts.Token;
        try
        {
            PrepStatus = "Loading models…";
            await EnsureModelsReadyAsync(ct);
            PrepStatus = "Predicting the questions this interviewer is most likely to ask…";
            var questions = await GenerateLikelyQuestionsAsync(ct);
            PracticeQuestions.Clear();
            foreach (var q in questions) PracticeQuestions.Add(q);

            string systemPrompt = BuildSystemPrompt();
            int bullets = PromptBuilder.BulletCount(AnswerLength);
            for (int i = 0; i < questions.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string q = questions[i];
                PrepStatus = $"Preparing answer {i + 1} of {questions.Count}: {q}";
                PrepProgress = (double)i / questions.Count;
                var parser = new DualResponseParser();
                await _llm.GenerateAsync(systemPrompt, BuildUserMessage(q, QuestionClassifier.Classify(q)), MaxTokens, (float)Temperature,
                    piece => parser.Append(piece), ct, maxBullets: bullets);
                var (quick, deep) = parser.Complete();
                if (string.IsNullOrWhiteSpace(quick)) continue;
                var old = FindPreparedAnswer(q);
                if (old is not null && old.Origin == "prep") PreparedAnswers.Remove(old);
                PreparedAnswers.Add(new PreparedAnswer { Question = q, QuickAnswer = quick, DeepAnswer = deep, Origin = "prep" });
            }
            PrepProgress = 1;
            SaveSettings();
            PrepStatus = $"Ready: {questions.Count} answers prepared. Review them below, delete weak ones, or export the prep report.";
        }
        catch (OperationCanceledException)
        {
            PrepStatus = "Prep stopped. Answers prepared so far are kept.";
        }
        catch (Exception ex)
        {
            PrepStatus = $"Prep failed: {ex.Message}";
        }
        finally
        {
            IsPreparing = false;
            _prepCts?.Dispose();
            _prepCts = null;
        }
    }

    private async Task<List<string>> GenerateLikelyQuestionsAsync(CancellationToken ct)
    {
        string text = await _llm.CompleteAsync(BuildSystemPrompt(),
            "List the 10 questions this interviewer is most likely to ask me, based on the job description and my CV: " +
            "1 asking me to introduce myself, 3 technical questions about skills in the job description, 3 behavioural questions " +
            "(\"Tell me about a time...\"), 1 about something the job needs that my CV does not show, 1 about why I want this job, " +
            "1 about salary or notice period. Write one question per line and nothing else.",
            450, 0.5f, ct);
        var questions = text.Split('\n')
            .Select(l => Regex.Replace(l, @"^\s*(?:\d+[.)]|[-*•])\s*", string.Empty).Trim().Trim('"'))
            .Where(l => l.Length > 12 && (l.EndsWith('?') || l.StartsWith("Tell", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Describe", StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        foreach (var fallback in FallbackQuestions)
        {
            if (questions.Count >= 10) break;
            if (!questions.Any(q => q.Equals(fallback, StringComparison.OrdinalIgnoreCase))) questions.Add(fallback);
        }
        return questions;
    }

    /// <summary>Markdown prep report: gaps to prepare for, fact cards, prepared answers and stories.</summary>
    [RelayCommand]
    private void ExportPrepReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Interview prep: {SelectedProfile?.Name}");
        sb.AppendLine($"_Generated {DateTime.Now:dddd d MMMM yyyy, HH:mm} by WhisperCue (a product by {CompanyName}, {WebsiteUrl})_");
        sb.AppendLine();
        var gaps = SkillGapFinder.Find(CvText, JobDescriptionText);
        sb.AppendLine("## The job asks for these, your CV doesn't show them");
        if (gaps.Count == 0) sb.AppendLine("Nothing obvious: your CV covers the main requirements.");
        foreach (var g in gaps) sb.AppendLine($"- **{g}**: prepare an honest answer (\"I haven't used it in production, but…\") and a closest-experience example.");
        sb.AppendLine();
        sb.AppendLine("## Prepared answers");
        foreach (var p in PreparedAnswers)
        {
            sb.AppendLine($"### {p.Question}");
            sb.AppendLine(p.QuickAnswer);
            sb.AppendLine();
            sb.AppendLine(p.DeepAnswer);
            sb.AppendLine();
        }
        if (Stories.Count > 0)
        {
            sb.AppendLine("## Your stories");
            foreach (var s in Stories)
                sb.AppendLine($"- **{s.Title}** ({s.Tags}): {s.Situation} → {s.Action} → {s.Result}");
            sb.AppendLine();
        }
        sb.AppendLine("## How your CV is split into fact cards");
        foreach (var c in FactCards) sb.AppendLine($"- {c.Title} ({c.Lines.Count} facts)");
        SaveMarkdown(sb.ToString(), $"Prep - {SelectedProfile?.Name}.md");
    }

    /// <summary>Markdown summary of this interview: every question and the suggested answers.</summary>
    [RelayCommand]
    private void ExportSummary()
    {
        if (History.Count == 0)
        {
            StatusDetail = "Nothing to export yet: no questions were answered in this session.";
            return;
        }
        var sb = new StringBuilder();
        sb.AppendLine($"# Interview summary: {SelectedProfile?.Name}");
        sb.AppendLine($"_{DateTime.Now:dddd d MMMM yyyy}, exported by WhisperCue (a product by {CompanyName})_");
        sb.AppendLine();
        foreach (var turn in History.Reverse())
        {
            sb.AppendLine($"## {turn.Timestamp:HH:mm} · {turn.Question}");
            sb.AppendLine(turn.QuickAnswer);
            sb.AppendLine();
            sb.AppendLine(turn.DeepAnswer);
            sb.AppendLine();
        }
        sb.AppendLine("## Follow-ups to research");
        var gaps = SkillGapFinder.FindMissingFromCv(string.Join(' ', History.Select(h => h.Question)), CvText);
        if (gaps.Count == 0) sb.AppendLine("- (none detected)");
        foreach (var g in gaps) sb.AppendLine($"- {g}: it came up and isn't in your CV.");
        if (!string.IsNullOrWhiteSpace(ThankYouDraft))
        {
            sb.AppendLine();
            sb.AppendLine("## Thank-you email draft");
            sb.AppendLine(ThankYouDraft);
        }
        SaveMarkdown(sb.ToString(), $"Interview summary - {DateTime.Now:yyyy-MM-dd HHmm}.md");
    }

    [RelayCommand]
    private async Task DraftThankYouAsync()
    {
        try
        {
            IsBusy = true;
            await EnsureModelsReadyAsync(_lifetime.Token);
            string topics = History.Count == 0
                ? "(no questions recorded)"
                : string.Join("; ", History.Take(8).Select(h => h.Question));
            ThankYouDraft = "Writing…";
            ThankYouDraft = await _llm.CompleteAsync(BuildSystemPrompt(),
                "Write a short, warm thank-you email to the interviewer after today's interview for this job. " +
                $"Questions discussed: {topics}. Mention one specific topic we discussed and one strength from my CV that fits the job. " +
                "Under 150 words, with a subject line, signed with my name from the CV. No placeholders except [Interviewer name].",
                320, 0.5f, _lifetime.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ThankYouDraft = $"Couldn't write the email: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CopyThankYou() => CopyToClipboard(ThankYouDraft);

    private void SaveMarkdown(string markdown, string fileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save as Markdown",
            FileName = string.Concat(fileName.Split(Path.GetInvalidFileNameChars())),
            Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, markdown);
            StatusDetail = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusDetail = $"Couldn't save: {ex.Message}";
        }
    }
}
