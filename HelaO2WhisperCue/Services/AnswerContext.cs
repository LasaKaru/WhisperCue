namespace HelaO2WhisperCue.Services;

/// <summary>Per-question extras placed next to the question: CV fact cards, a matching story, a type hint.</summary>
public sealed record AnswerContext(string Facts, string Story, string TypeHint);
