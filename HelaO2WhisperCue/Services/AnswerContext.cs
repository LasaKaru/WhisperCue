namespace HelaO2WhisperCue.Services;

/// <summary>
/// Per-question extras placed next to the question: CV fact cards, a matching story, a type hint, the question
/// kind, and correct background from the built-in technical answers (general knowledge, never experience).
/// </summary>
public sealed record AnswerContext(string Facts, string Story, string TypeHint,
    QuestionType Type = QuestionType.General, string Reference = "");
