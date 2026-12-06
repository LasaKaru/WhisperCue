namespace HelaO2WhisperCue.Models;

/// <summary>One job application: the CV version, job description, notes, stories and prepared answers for it.</summary>
public sealed class JobProfile
{
    public string Name { get; set; } = "My interview";
    public string CvText { get; set; } = string.Empty;
    public string JobDescriptionText { get; set; } = string.Empty;
    public string ExtraNotes { get; set; } = string.Empty;
    public List<Story> Stories { get; set; } = new();
    /// <summary>Answers prepared before the call (prep pack) or saved with 👍: shown instantly when asked again.</summary>
    public List<PreparedAnswer> PreparedAnswers { get; set; } = new();

    public override string ToString() => Name;
}

/// <summary>A STAR story the user wants to tell (Situation, Task, Action, Result), found by its tags.</summary>
public sealed class Story
{
    public string Title { get; set; } = "New story";
    /// <summary>Comma-separated topics, e.g. "production bug, deadlock, SQL Server, on-call".</summary>
    public string Tags { get; set; } = string.Empty;
    public string Situation { get; set; } = string.Empty;
    public string Task { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string Result { get; set; } = string.Empty;

    public string ToPromptText() =>
        $"\"{Title}\" - Situation: {Situation} Task: {Task} Action: {Action} Result: {Result}".Replace("  ", " ").Trim();

    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? "(untitled story)" : Title;
}

public sealed class PreparedAnswer
{
    public string Question { get; set; } = string.Empty;
    public string QuickAnswer { get; set; } = string.Empty;
    public string DeepAnswer { get; set; } = string.Empty;
    /// <summary>"prep" (generated before the call) or "liked" (saved with 👍).</summary>
    public string Origin { get; set; } = "prep";
    public DateTime Created { get; set; } = DateTime.Now;

    public override string ToString() => Question;
}
