namespace HelaO2WhisperCue.Models;

/// <summary>One answered question, kept so follow-up questions have context.</summary>
public sealed record ConversationTurn(string Question, string QuickAnswer, string DeepAnswer, DateTime Timestamp);
