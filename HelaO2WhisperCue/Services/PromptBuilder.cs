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
        sb.AppendLine("2. If they ask about a tool, technology or experience that is NOT in my CV, say so honestly first (\"I haven't used <that exact thing> in production, but...\"), then bridge to the closest experience that IS in the CV and how it transfers. Never claim or imply I used it.");
        sb.AppendLine("3. Keep each fact attached to the job and project it belongs to in the CV; do not merge separate projects into one story.");
        sb.AppendLine("4. The JOB DESCRIPTION is what the employer wants, NOT my experience. Use it only to choose which of my CV facts to highlight. Never claim a skill, technology or industry from the job description unless MY CV states it; for example, never say I worked in a bank unless my CV shows a bank.");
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
        sb.AppendLine(string.IsNullOrWhiteSpace(cv) ? "(not provided - answer generally as an experienced professional and stay honest)" : RemoveDuplicateLines(cv));
        sb.AppendLine();
        sb.AppendLine("### JOB DESCRIPTION (the employer's needs, not my experience)");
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
    public static string BuildUserMessage(string question, IReadOnlyList<Models.ConversationTurn> history, string cv = "")
    {
        // A question about something the CV doesn't have ("Have you worked in a bank?"): say so right next to the
        // question. Only for those questions; a permanent list in the system prompt distracted small models.
        var missing = SkillGapFinder.FindMissingFromCv(question, cv);
        string honesty = missing.Count == 0
            ? string.Empty
            : $"\n\n(Note for the answer: my CV has no {string.Join(" and no ", missing)}. Say that honestly in the first sentence, then bridge to the closest experience in my CV.)";

        // History only helps follow-ups ("can you elaborate on that?"). For a fresh question it costs prompt
        // time and drags the answer back towards the previous topic.
        if (history.Count == 0 || !IsFollowUp(question)) return question.Trim() + honesty;

        var sb = new StringBuilder();
        sb.AppendLine("Earlier in this interview (context only, do not repeat):");
        foreach (var turn in history)
        {
            sb.Append("- They asked: ").AppendLine(Shorten(turn.Question, 160));
            sb.Append("  I said: ").AppendLine(Shorten(turn.QuickAnswer, 220));
        }
        sb.AppendLine();
        sb.Append("Now they say: ").Append(question.Trim()).Append(honesty);
        return sb.ToString();
    }

    /// <summary>
    /// Drop lines that repeat an earlier one (CVs often restate the same bullet under two headings). Compares the
    /// text after a short "Label:" prefix, ignoring case, punctuation and bullets.
    /// </summary>
    public static string RemoveDuplicateLines(string cv)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<string>();
        foreach (string raw in cv.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            string body = line.TrimStart(' ', '\t', '•', '-', '*');
            int colon = body.IndexOf(':');
            if (colon > 0 && colon <= 40) body = body[(colon + 1)..];
            string key = new string(body.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            if (key.Length >= 40 && !seen.Add(key)) continue; // only real sentences, never short headings
            kept.Add(line);
        }
        return string.Join("\n", kept).Trim();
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
