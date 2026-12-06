namespace HelaO2WhisperCue.Models;

public enum AppStatus
{
    Idle,
    LoadingModels,
    Listening,
    Thinking,
    Streaming,
    /// <summary>The question sounded unfinished: waiting a moment for the rest.</summary>
    Waiting,
    Error,
}
