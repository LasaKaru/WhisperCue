using System.Text;
using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

/// <summary>Builds the static system prompt (CV + JD) that is evaluated once and cached in the KV cache.</summary>
public static partial class PromptBuilder
{
    public const string QuickTag = "[QUICK]";
    public const string DeepTag = "[DEEP]";

    public static string BuildSystemPrompt(string cv, string jobDescription, string extraNotes, string answerLength = "Normal", string answerTone = "Professional")
    {
        int bullets = BulletCount(answerLength);
        string bulletWords = answerLength switch { "Short" => "15", "Detailed" => "30", _ => "20" };
        string quickShape = answerLength switch
        {
            "Short" => "<1-2 short spoken sentences that directly answer the question>",
            "Detailed" => "<3-4 natural spoken sentences that directly answer the question, ready to read aloud>",
            _ => "<2-3 natural spoken sentences that directly answer the question, ready to read aloud>",
        };
        var sb = new StringBuilder(4096);
        sb.AppendLine("You are my live interview copilot. I am the candidate in a video call (Google Meet / Microsoft Teams).");
        sb.AppendLine("The text you receive is what the interviewer or manager just said, transcribed automatically (it may contain small transcription errors - infer the intended question).");
        sb.AppendLine("Write what I should say, speaking AS ME in the first person (\"I\", \"In my experience\", \"At <company> I...\").");
        // Lets the model turn "2021 - present" into the right number of years. Changes once a day, so the cached
        // prefix is rebuilt at most daily.
        sb.AppendLine($"Today's date: {DateTime.Now:MMMM d, yyyy}.");
        sb.AppendLine();
        sb.AppendLine("RULES:");
        sb.AppendLine("1. Everything about MY experience must come from MY CV: every company, project, tool and number I claim must appear in it. Never invent employers, dates, numbers, certifications, tools, causes, events (\"holiday season\", \"outages\") or things \"we considered\".");
        sb.AppendLine("2. If they ask about a tool, technology or experience that is NOT in my CV, say so honestly first (\"I haven't used <that exact thing> in production, but...\"), then bridge to the closest experience that IS in the CV and how it transfers. Never claim or imply I used it.");
        sb.AppendLine("3. Keep each fact attached to the job and project it belongs to in the CV; do not merge separate projects into one story.");
        sb.AppendLine("4. The JOB DESCRIPTION is what the employer wants, NOT my experience. Use it only to choose which of my CV facts to highlight. Never claim a skill, technology or industry from the job description unless MY CV states it; for example, never say I worked in a bank unless my CV shows a bank.");
        sb.AppendLine("5. Sound like a confident human talking, not a document: short sentences, no buzzword stuffing, no \"As an AI\"." + answerTone switch
        {
            "Friendly" => " Use a warm, friendly, conversational tone.",
            "Simple" => " The interviewer may not be technical: avoid jargon and acronyms and explain things simply.",
            _ => string.Empty,
        });
        sb.AppendLine("6. If the input is small talk or a statement rather than a question, give a brief natural reply in [QUICK] and a useful talking point in [DEEP].");
        sb.AppendLine("7. Behavioural questions (\"tell me about a time...\"): use a compressed STAR story from ONE CV project.");
        sb.AppendLine($"8. The {bullets} DEEP bullets must back up THIS answer to THIS question. Never list unrelated CV lines, job titles or dates. Write exactly {bullets} bullets of at most {bulletWords} words each, then stop. Each bullet is one plain sentence; never just a company name, a date or a heading.");
        sb.AppendLine("9. Technical knowledge questions (\"what is X\", \"explain\", \"how does X work\", \"difference between\", coding and system design): answer like a senior engineer, correctly and specifically: what it is, how it works, the key functions or steps, complexity or trade-offs. This general knowledge is allowed even when X is not in my CV, and then the DEEP bullets are technical points, not CV lines. Still never say I used X unless my CV shows it.");
        sb.AppendLine();
        sb.AppendLine("OUTPUT FORMAT (exactly, nothing before or after):");
        sb.AppendLine(QuickTag);
        sb.AppendLine(quickShape);
        sb.AppendLine(DeepTag);
        sb.AppendLine("- <one sentence: what I did, and at which company, that proves the answer>");
        sb.AppendLine("- <one sentence: how it was done, the tools used, or the result with its number>");
        if (bullets >= 3) sb.AppendLine("- <one sentence: a trade-off, lesson learned, or point I can add if they dig deeper>");
        sb.AppendLine();
        sb.AppendLine("### MY CV");
        sb.AppendLine(string.IsNullOrWhiteSpace(cv) ? "(not provided - answer generally as an experienced professional and stay honest)" : FormatCv(cv));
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
    public static string BuildUserMessage(string question, IReadOnlyList<Models.ConversationTurn> history, string cv = "", AnswerContext? context = null)
    {
        var sb = new StringBuilder();

        // Relevant CV facts and a matching story, right before the question so the model uses them (and keeps each
        // fact with its company: the card title).
        if (!string.IsNullOrWhiteSpace(context?.Facts))
        {
            sb.AppendLine("Most relevant parts of my CV for this question (each fact belongs to the job or project in brackets):");
            sb.AppendLine(context.Facts.Trim());
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(context?.Reference))
        {
            sb.AppendLine("Correct background on this topic (general knowledge: use it, in my own words; it is not my experience):");
            sb.AppendLine(context.Reference.Trim());
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(context?.Story))
        {
            sb.AppendLine("A story of mine that may fit (use it only if it really answers the question):");
            sb.AppendLine(context.Story.Trim());
            sb.AppendLine();
        }

        // History only helps follow-ups ("can you elaborate on that?"). For a fresh question it costs prompt
        // time and drags the answer back towards the previous topic.
        if (history.Count > 0 && IsFollowUp(question))
        {
            sb.AppendLine("Earlier in this interview (context only, do not repeat):");
            foreach (var turn in history)
            {
                sb.Append("- They asked: ").AppendLine(Shorten(turn.Question, 160));
                sb.Append("  I said: ").AppendLine(Shorten(turn.QuickAnswer, 220));
            }
            sb.AppendLine();
        }

        sb.Append(sb.Length > 0 ? "Now they say: " : string.Empty).Append(question.Trim());

        // When the answer will start with a forced honest opening, the opening does the work of the long hints:
        // leaving them out shortens the prompt (each token delays the first word).
        bool forcedOpening = HonestOpening(question, cv, context?.Type ?? QuestionType.General).Length > 0;
        if (!forcedOpening && !string.IsNullOrWhiteSpace(context?.TypeHint)) sb.Append("\n\n(").Append(context.TypeHint.Trim()).Append(')');

        // A question about something the CV doesn't have ("Have you worked in a bank?"): say so right next to the
        // question. Only for those questions; a permanent list in the system prompt distracted small models.
        var missing = SkillGapFinder.FindMissingFromCv(question, cv);
        if (missing.Count > 0)
        {
            var type = context?.Type ?? QuestionType.General;
            if (QuestionClassifier.IsKnowledgeQuestion(type) && !QuestionClassifier.AsksAboutMyExperience(question))
                // "What is Kafka?": they want the explanation. Give it; just don't turn it into a claim.
                sb.Append($"\n\n(Note: my CV has no {string.Join(" and no ", missing)}. Explain it correctly as general knowledge, but never say I used it.)");
            else if (forcedOpening)
                sb.Append($"\n\n(Note: my CV has no {string.Join(" and no ", missing)}. Continue with my most similar real CV work. DEEP: real CV work only.)");
            else
                sb.Append($"\n\n(Note: my CV has no {string.Join(" and no ", missing)}. Start with an honest \"Not directly\" or \"No\" - never \"Yes\" - then my most similar real CV work. DEEP: real CV work only.)");
        }

        return sb.ToString();
    }

    /// <summary>
    /// The CV as fact cards: every fact sits under the job or project it belongs to, so the model can't credit it
    /// to another employer. Part of the cached prefix, so it costs nothing per question.
    /// </summary>
    public static string FormatCv(string cv)
    {
        var cards = CvKnowledge.BuildCards(RemoveDuplicateLines(cv));
        if (cards.Count < 3) return RemoveDuplicateLines(cv); // not structured enough: keep it as written
        var sb = new StringBuilder("(Each fact is listed under the job, project or section it belongs to. Never move a fact to another heading.)\n");
        foreach (var card in cards)
        {
            sb.Append('[').Append(card.Title).AppendLine("]");
            foreach (var line in card.Lines) sb.Append("- ").AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Number of DEEP bullets for an answer-length setting.</summary>
    public static int BulletCount(string answerLength) => answerLength == "Short" ? 2 : 3;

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

    /// <summary>
    /// The opening words the answer is forced to start with, or "" for none. "Have you used Kafka?" with no Kafka
    /// in the CV: a small model will otherwise often say "Yes" or "I have experience with Kafka". Starting the
    /// answer for it ("I haven't used Kafka directly, but") makes the honest opening certain, and the model
    /// continues with the bridge to real CV work.
    /// </summary>
    public static string HonestOpening(string question, string cv, QuestionType type) => HonestOpening(question, cv, type, out _);

    /// <summary>The opening, plus the words the rest of the answer may not use (so it can't claim them).</summary>
    public static string HonestOpening(string question, string cv, QuestionType type, out IReadOnlyList<string> wordsToAvoid)
    {
        wordsToAvoid = Array.Empty<string>();
        bool asksExperience = type == QuestionType.SkillCheck ||
                              (type is QuestionType.Technical or QuestionType.General && QuestionClassifier.AsksAboutMyExperience(question));
        if (!asksExperience) return string.Empty;
        var missing = SkillGapFinder.FindMissingFromCv(question, cv);
        if (missing.Count == 0) return string.Empty;
        var industries = missing.Where(SkillGapFinder.IsIndustry).Select(SkillGapFinder.SpokenName).ToList();
        var tools = missing.Where(m => !SkillGapFinder.IsIndustry(m)).Select(SkillGapFinder.SpokenName).ToList();
        wordsToAvoid = SkillGapFinder.WordsToAvoid(missing, cv);
        string opening = tools.Count > 0
            ? $"I haven't used {JoinOr(tools)} directly{(industries.Count > 0 ? $" or worked in {JoinOr(industries)}" : string.Empty)}, but"
            : $"I haven't worked in {JoinOr(industries)} directly, but";
        return opening;
    }

    private static string JoinOr(IReadOnlyList<string> items) =>
        items.Count <= 1 ? string.Concat(items) : string.Join(", ", items.Take(items.Count - 1)) + " or " + items[^1];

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
