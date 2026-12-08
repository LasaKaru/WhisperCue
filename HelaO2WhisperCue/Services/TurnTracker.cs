using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

public enum TurnAction
{
    /// <summary>Do not answer (small talk, your own voice, a duplicate...).</summary>
    Ignore,
    /// <summary>The question sounds unfinished: show it, but wait a little for the rest before answering.</summary>
    Hold,
    /// <summary>Answer <see cref="TurnDecision.Question"/> now.</summary>
    Answer,
}

public sealed record TurnDecision(TurnAction Action, string Question, bool ContinuesActive, string Reason);

/// <summary>
/// Decides when the interviewer has finished their turn and what exactly to answer. UI-independent so the same
/// logic runs in the app and in the end-to-end tests. Not thread-safe: call it from one thread.
///
/// Problems it solves:
///  - People pause mid-question ("Tell me about a time when you... [pause] ...had to fix a production bug").
///    A sentence that sounds unfinished is held for <see cref="HoldMs"/> instead of being answered half-way;
///    if the interviewer continues, both parts are answered as one question.
///  - "Me" vs "them": with the microphone monitor, the user's own voice leaking into the call audio is ignored,
///    the interviewer's "mm-hm / right" while the user is talking is ignored, and if the user starts speaking
///    while a question is held, the question is clearly finished, so it is answered at once.
///  - Context: a statement just before a question ("We use Kafka heavily.") is kept and answered with it.
///  - The answer stays while the user is answering: from the user's first words after an answer appears until
///    they have been quiet for <see cref="AnsweringQuietMs"/> (thinking pauses included), only a clear question
///    from the interviewer replaces it; "right", "OK, makes sense" or a long remark without a question do not.
///    Without the microphone ("them only"), remarks soon after an answer must be clear questions too.
/// </summary>
public sealed partial class TurnTracker
{
    private const int DuplicateWindowMs = 4000;
    private const int ContextWindowMs = 12000;
    private const int MaxHeldWhileSpeakingMs = 8000;
    /// <summary>Without a microphone: for this long after an answer, only clear questions replace it.</summary>
    private const int ThemOnlyProtectMs = 45000;

    private readonly Func<long> _clock;
    private Held? _held;
    private (string Text, string Source, long Tick)? _context;
    private string _activeQuestion = string.Empty;
    private bool _answerInFlight;
    private string _lastText = string.Empty;
    private long _lastTextTick = long.MinValue / 2;
    // When the interviewer last started talking, and when the words of the question being answered ended.
    private long _lastSpeechStartTick = long.MinValue / 2;
    private long _activeQuestionEndTick = long.MinValue / 2;
    // When the last answer was triggered: the user's answering starts after this.
    private long _lastAnswerTick = long.MinValue / 2;

    private sealed record Held(string Text, string Source, long EndTick, long Until);

    public TurnTracker(Func<long>? clock = null)
    {
        _clock = clock ?? (() => Environment.TickCount64);
    }

    /// <summary>Microphone voice activity, or null when "detect my voice" is off.</summary>
    public IUserVoiceActivity? User { get; set; }

    /// <summary>A new utterance starting this soon after the previous one ended is the same speaker continuing.</summary>
    public int ContinuationGapMs { get; set; } = 2500;

    /// <summary>Extra wait for the rest of a question that sounds unfinished.</summary>
    public int HoldMs { get; set; } = 1500;

    public bool WaitForCompleteQuestions { get; set; } = true;

    /// <summary>The user is done answering after this much silence (thinking pauses shorter than this don't end it).</summary>
    public int AnsweringQuietMs { get; set; } = 4000;

    /// <summary>
    /// The user is answering the last question: they have spoken since it was answered, and their last words
    /// were less than <see cref="AnsweringQuietMs"/> before <paramref name="at"/> (or they're still talking).
    /// </summary>
    public bool IsUserAnswering(long at)
    {
        if (User is null || _lastAnswerTick <= long.MinValue / 2) return false;
        var mine = User.SpansBetween(_lastAnswerTick, at)
            .Where(sp => sp.End >= _lastAnswerTick && sp.End - sp.Start >= 300)
            .ToList();
        return mine.Count > 0 && at - mine.Max(sp => sp.End) <= AnsweringQuietMs;
    }

    /// <summary>Same, for right now (the UI's "you're answering" hint).</summary>
    public bool UserIsAnsweringNow => IsUserAnswering(_clock());

    public string? HeldQuestion => _held?.Text;

    public void AnswerStarted(string question)
    {
        _activeQuestion = question;
        _answerInFlight = true;
    }

    public void AnswerFinished()
    {
        _activeQuestion = string.Empty;
        _answerInFlight = false;
    }

    public void Reset()
    {
        _lastSpeechStartTick = long.MinValue / 2;
        _activeQuestionEndTick = long.MinValue / 2;
        _lastAnswerTick = long.MinValue / 2;
        _held = null;
        _context = null;
        AnswerFinished();
        _lastText = string.Empty;
    }

    /// <summary>The interviewer started talking again: if a question is held, wait for this utterance too.</summary>
    public void OnSpeechStarted()
    {
        _lastSpeechStartTick = _clock();
        if (_held is { } h && _clock() - h.EndTick <= ContinuationGapMs)
            _held = h with { Until = Math.Max(h.Until, _clock() + MaxHeldWhileSpeakingMs) };
    }

    /// <summary>"Answer now" pressed while a question is held.</summary>
    public TurnDecision? ReleaseHeld()
    {
        if (_held is not { } h) return null;
        _held = null;
        return Answer(h.Text, false, "answer now", h.EndTick);
    }

    /// <summary>A finished utterance from the interviewer side was transcribed.</summary>
    public TurnDecision OnTranscript(string text, SpeechSegment segment, bool forced, bool autoAnswer, bool smartFilter)
    {
        long now = _clock();
        text = text.Trim();
        if (text.Length == 0) return Ignore("heard audio but no clear speech");

        if (!forced && now - _lastTextTick < DuplicateWindowMs && string.Equals(text, _lastText, StringComparison.OrdinalIgnoreCase))
            return Ignore("same sentence heard on two devices");
        _lastText = text;
        _lastTextTick = now;

        if (!forced && IsUserEcho(segment)) return Ignore("that was your own voice");

        // Silence between the end of the words we would join with and this utterance. Measured here rather than by
        // the audio layer, so neither an ignored echo nor a separate statement in between counts as "continuing".
        int GapAfter(long previousEnd) => segment.StartTick > 0 && previousEnd > long.MinValue / 2
            ? (int)Math.Clamp(segment.StartTick - previousEnd, 0, int.MaxValue)
            : segment.GapBeforeMs;

        // Join with a held (unfinished) question or with the answer in progress when the speaker just continued.
        string question = text;
        bool continuing = false;
        bool mergedHeld = false;
        bool sameSpeaker = _held is { } h0 && (string.IsNullOrEmpty(segment.Source) || h0.Source == segment.Source);
        if (_held is { } h && sameSpeaker && GapAfter(h.EndTick) <= ContinuationGapMs)
        {
            question = $"{h.Text} {text}";
            mergedHeld = true;
        }
        else if (_answerInFlight && _activeQuestion.Length > 0 && GapAfter(_activeQuestionEndTick) <= ContinuationGapMs)
        {
            question = $"{_activeQuestion} {text}";
            continuing = true;
        }
        _held = null;

        long endTick = segment.EndTick > 0 ? segment.EndTick : now;
        if (forced) return Answer(question, continuing, "answer now", endTick);

        bool merged = continuing || mergedHeld;
        bool userTalking = UserWasAlreadySpeaking(segment);
        // Paused to think mid-answer: still answering, so the answer on screen is protected the same way.
        bool answering = !userTalking && IsUserAnswering(segment.StartTick > 0 ? segment.StartTick : now);
        bool strict = userTalking || answering || (User is null && now - _lastAnswerTick <= ThemOnlyProtectMs);
        if (!merged)
        {
            if (userTalking && WordCount(text) < 4)
                return Ignore("short interjection while you were speaking");
            bool isQuestion = strict ? IsClearQuestion(text) : LooksLikeQuestion(text);
            if ((smartFilter || userTalking || answering) && !isQuestion)
            {
                if (!userTalking && WordCount(text) >= 4) _context = (text, segment.Source, now);
                return Ignore(userTalking || answering ? "interviewer reacting while you answer" : "not a question");
            }
            if (!autoAnswer) return Ignore("auto-answer is off");

            // "We use Kafka heavily. [pause] How would you handle ordering?" -> answer both as one question.
            if (_context is { } c && now - c.Tick <= ContextWindowMs && (string.IsNullOrEmpty(segment.Source) || c.Source == segment.Source))
                question = $"{c.Text} {question}";
        }
        else if (!autoAnswer)
        {
            return Ignore("auto-answer is off");
        }
        _context = null;

        if (WaitForCompleteQuestions && IsLikelyIncomplete(question))
        {
            // The transcript can arrive after the interviewer has already resumed: then keep waiting for that too.
            bool alreadyResumed = _lastSpeechStartTick > endTick && _lastSpeechStartTick - endTick <= ContinuationGapMs;
            _held = new Held(question, segment.Source, endTick, now + (alreadyResumed ? MaxHeldWhileSpeakingMs : HoldMs));
            return new TurnDecision(TurnAction.Hold, question, false, "the question sounds unfinished");
        }

        return Answer(question, continuing, merged ? "the speaker continued" : string.Empty, endTick);

        TurnDecision Ignore(string reason)
        {
            // Nothing will merge into a held question any more: let the next tick answer it.
            if (_held is { } held) _held = held with { Until = Math.Min(held.Until, now) };
            return new TurnDecision(TurnAction.Ignore, text, false, reason);
        }
    }

    /// <summary>Call every ~100 ms. Returns an answer decision when a held question should now be answered.</summary>
    public TurnDecision? OnTick()
    {
        if (_held is not { } h) return null;
        long now = _clock();

        // The user started answering: the question was complete after all.
        bool userStarted = User?.SpansBetween(h.EndTick + 250, now).Any(s => s.Start >= h.EndTick + 250) == true;
        if (!userStarted && now < h.Until) return null;

        _held = null;
        return Answer(h.Text, false, userStarted ? "you started answering" : "waited for the rest of the question", h.EndTick);
    }

    private TurnDecision Answer(string question, bool continuing, string reason, long questionEndTick)
    {
        _activeQuestionEndTick = questionEndTick;
        _lastAnswerTick = _clock();
        return new TurnDecision(TurnAction.Answer, question, continuing, reason);
    }

    /// <summary>
    /// The user's own voice came back through the call audio (an app's side-tone, the other side's speakers):
    /// the mic was already speaking before it and the two stretches match. The reverse case (the interviewer's
    /// voice from the user's speakers reaching the mic) starts in the call audio first, so it is not mistaken.
    /// </summary>
    private bool IsUserEcho(SpeechSegment segment)
    {
        if (User is null || segment.StartTick == 0 || segment.EndTick <= segment.StartTick) return false;
        long start = segment.StartTick, end = segment.EndTick, duration = end - start;
        var spans = User.SpansBetween(start - 1000, end + 1000).OrderBy(s => s.Start).ToList();
        if (spans.Count == 0) return false;

        // An echo starts just after the user starts (a fraction of a second of delay) and ends with them. An
        // interviewer interrupting in the middle of a long answer overlaps too, but starts much later.
        bool startsAfterUser = spans.Any(s => start - s.Start >= 150 && start - s.Start <= 700 && s.End >= start);
        bool endsWithUser = spans.Any(s => Math.Abs(s.End - end) <= 800);
        if (!startsAfterUser || !endsWithUser) return false;

        // The user's speech may be split into several stretches (e.g. briefly drowned out): count total coverage.
        long covered = 0;
        foreach (var s in spans) covered += Math.Max(0, Math.Min(s.End, end) - Math.Max(s.Start, start));
        return covered >= duration * 0.75;
    }

    /// <summary>The user was already talking when the interviewer started (an interjection or interruption).</summary>
    private bool UserWasAlreadySpeaking(SpeechSegment segment)
    {
        if (User is null || segment.StartTick == 0) return false;
        return User.SpansBetween(segment.StartTick, segment.StartTick)
            .Any(s => s.Start <= segment.StartTick - 150 && s.End >= segment.StartTick);
    }

    private static int WordCount(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    // ------------------------------------------------------------------ language heuristics

    // Questions and requests: "?", interrogatives, or imperative prompts like "tell me", "walk me through".
    [GeneratedRegex(@"\?|^\s*(so|and|okay|ok|right|well|now|alright)?[\s,]*(what|why|how|when|where|which|who|whose|can|could|would|will|do|does|did|have|has|are|is|were|was|should|shall|may)\b|\b(tell me|walk me|talk me|describe|explain|share|give me|talk about|take me through|elaborate|example of|your experience|how would you|what would you|have you ever|do you have|are you familiar|why do you|why should)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuestionRegex();

    /// <summary>A question by its words or "?", not merely by its length.</summary>
    public static bool IsClearQuestion(string text) => !string.IsNullOrWhiteSpace(text) && QuestionRegex().IsMatch(text);

    public static bool LooksLikeQuestion(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (QuestionRegex().IsMatch(text)) return true;
        return WordCount(text) >= 14; // a long statement usually expects a response
    }

    // A sentence cannot end on these words.
    private static readonly HashSet<string> NeverLast = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "or", "but", "so", "because", "the", "a", "an", "of", "to", "for", "with", "about", "in", "on", "at",
        "from", "by", "into", "your", "my", "our", "their", "his", "her", "its", "that", "which", "who", "whose",
        "where", "when", "if", "than", "as", "like", "um", "uh", "uhm", "er", "erm", "ah", "hmm", "i", "mean",
        "whether", "while", "although", "though", "such", "between", "during", "through", "also",
    };

    // Unlikely last words unless the transcript already ended the sentence.
    private static readonly HashSet<string> RarelyLast = new(StringComparer.OrdinalIgnoreCase)
    {
        "is", "are", "was", "were", "be", "been", "being", "have", "has", "had", "do", "does", "did", "can", "could",
        "would", "should", "will", "what", "how", "why", "any", "some", "maybe", "kind", "sort", "just", "then",
        "we", "they", "he", "she", "this", "these", "those", "very", "really", "more", "most", "there", "how's",
        "what's", "you're", "we're", "basically", "actually", "let's",
    };

    private static readonly HashSet<string> Pronouns = new(StringComparer.OrdinalIgnoreCase) { "you", "we", "i", "they", "he", "she", "it" };

    private static readonly HashSet<string> ClauseOpeners = new(StringComparer.OrdinalIgnoreCase)
    {
        "when", "if", "where", "that", "which", "how", "what", "why", "did", "do", "have", "can", "could", "would",
        "will", "should", "about", "of", "to", "for", "with", "because", "while", "whether",
    };

    [GeneratedRegex(@"[\p{L}\p{N}'’]+")]
    private static partial Regex WordRegex();

    /// <summary>
    /// Does this transcript sound like the speaker stopped mid-sentence? ("Tell me about a time when you...",
    /// "So, um,", "What's your experience with") A false "unfinished" only costs <see cref="HoldMs"/>.
    /// </summary>
    public static bool IsLikelyIncomplete(string text)
    {
        string t = text.Trim();
        if (t.Length == 0) return false;
        if (t.EndsWith("...", StringComparison.Ordinal) || t.EndsWith('…') || t.EndsWith(',') || t.EndsWith('-') ||
            t.EndsWith('–') || t.EndsWith(':') || t.EndsWith(';'))
            return true;

        bool ended = t.EndsWith('?') || t.EndsWith('.') || t.EndsWith('!');
        bool question = t.EndsWith('?');
        var words = WordRegex().Matches(t).Select(m => m.Value).ToList();
        if (words.Count == 0) return false;
        string last = words[^1];

        if (!ended && words.Count < 3) return true;
        if (NeverLast.Contains(last)) return true;
        if (!ended && RarelyLast.Contains(last)) return true;

        // "...a time when you." / "...the project that we" : a clause that never got its verb.
        if (!question && words.Count >= 2 && Pronouns.Contains(last) && ClauseOpeners.Contains(words[^2])) return true;
        return false;
    }
}
