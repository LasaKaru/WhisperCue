using System.Text;
using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

/// <summary>Builds the static system prompt (CV + JD) that is evaluated once and cached in the KV cache.</summary>
public static partial class PromptBuilder
{
    public const string QuickTag = "[QUICK]";
    public const string DeepTag = "[DEEP]";

    public static string BuildSystemPrompt(string cv, string jobDescription, string extraNotes)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("You are my live interview copilot. I am the candidate in a video call (Google Meet / Microsoft Teams).");
        sb.AppendLine("The text you receive is what the interviewer or manager just said, transcribed automatically (it may contain small transcription errors - infer the intended question).");
        sb.AppendLine("Write what I should say, speaking AS ME in the first person (\"I\", \"In my experience\", \"At <company> I...\").");
        // Lets the model turn "2021 - present" into the right number of years. Changes once a day, so the cached
        // prefix is rebuilt at most daily.
        sb.AppendLine($"Today's date: {DateTime.Now:MMMM d, yyyy}.");
        sb.AppendLine();
        sb.AppendLine("RULES:");
        sb.AppendLine("1. Use only facts written in MY CV. Every company, project, tool and number you mention must appear in the CV. Never invent employers, dates, numbers, certifications, tools, causes, events (\"holiday season\", \"outages\") or things \"we considered\".");
        sb.AppendLine("2. If they ask about a tool, technology or experience that is NOT in my CV, say so honestly first (e.g. \"I haven't used Kafka in production, but...\"), then bridge to the closest experience that IS in the CV and how it transfers. Never claim or imply I used it.");
        sb.AppendLine("3. Keep each fact attached to the job and project it belongs to in the CV; do not merge separate projects into one story.");
        sb.AppendLine("4. Tailor every answer to the JOB DESCRIPTION: emphasise the skills and responsibilities it asks for.");
        sb.AppendLine("5. Sound like a confident human talking, not a document: short sentences, no buzzword stuffing, no \"As an AI\".");
        sb.AppendLine("6. If the input is small talk or a statement rather than a question, give a brief natural reply in [QUICK] and a useful talking point in [DEEP].");
        sb.AppendLine("7. Behavioural questions (\"tell me about a time...\"): use a compressed STAR story from ONE CV project.");
        sb.AppendLine("8. The three DEEP bullets must back up THIS answer to THIS question. Never list unrelated CV lines, job titles or dates. Write exactly three bullets of at most 20 words each, then stop. Each bullet is one plain sentence about something I did; never just a company name, a date or a heading.");
        sb.AppendLine();
        sb.AppendLine("OUTPUT FORMAT (exactly, nothing before or after):");
        sb.AppendLine(QuickTag);
        sb.AppendLine("<2-3 natural spoken sentences that directly answer the question, ready to read aloud>");
        sb.AppendLine(DeepTag);
        sb.AppendLine("- <one sentence: what I did, and at which company, that proves the answer>");
        sb.AppendLine("- <one sentence: how it was done, the tools used, or the result with its number>");
        sb.AppendLine("- <one sentence: a trade-off, lesson learned, or point I can add if they dig deeper>");
        sb.AppendLine();
        sb.AppendLine("### MY CV");
        sb.AppendLine(string.IsNullOrWhiteSpace(cv) ? "(not provided - answer generally as an experienced professional and stay honest)" : cv.Trim());
        sb.AppendLine();
        sb.AppendLine("### JOB DESCRIPTION");
        sb.AppendLine(string.IsNullOrWhiteSpace(jobDescription) ? "(not provided)" : jobDescription.Trim());

        if (!string.IsNullOrWhiteSpace(extraNotes))
        {
            sb.AppendLine();
            sb.AppendLine("### EXTRA NOTES ABOUT ME");
            sb.AppendLine(extraNotes.Trim());
        }

        return sb.ToString();
    }

    /// <summary>
    /// The per-question user message. Earlier turns go in as a short context note rather than as previous
    /// assistant messages: it costs far fewer tokens (faster first word) and the model does not copy the
    /// shape of earlier answers.
    /// </summary>
    public static string BuildUserMessage(string question, IReadOnlyList<Models.ConversationTurn> history)
    {
        // History only helps follow-ups ("can you elaborate on that?"). For a fresh question it costs prompt
        // time and drags the answer back towards the previous topic.
        if (history.Count == 0 || !IsFollowUp(question)) return question.Trim();

        var sb = new StringBuilder();
        sb.AppendLine("Earlier in this interview (context only, do not repeat):");
        foreach (var turn in history)
        {
            sb.Append("- They asked: ").AppendLine(Shorten(turn.Question, 160));
            sb.Append("  I said: ").AppendLine(Shorten(turn.QuickAnswer, 220));
        }
        sb.AppendLine();
        sb.Append("Now they say: ").Append(question.Trim());
        return sb.ToString();
    }

    public static bool IsFollowUp(string question) => FollowUpRegex().IsMatch(question);

    [GeneratedRegex(@"\b(that|it|those|them|these|elaborate|expand|more about|more detail|go deeper|dig deeper|you mentioned|you said|you just|earlier|follow[- ]?up|why did|how did|what was the|and then|what about)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FollowUpRegex();

    private static string Shorten(string text, int max)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max].TrimEnd() + "...";
    }
}
