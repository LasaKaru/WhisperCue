using System.Text.RegularExpressions;
using HelaO2WhisperCue.Models;

namespace HelaO2WhisperCue.Services;

/// <summary>One job, project or CV section, with the facts that belong to it.</summary>
public sealed record FactCard(string Title, IReadOnlyList<string> Lines)
{
    public string Summary => Lines.Count == 0 ? Title : $"{Title} ({Lines.Count} {(Lines.Count == 1 ? "fact" : "facts")})";
    public override string ToString() => Summary;
}

/// <summary>
/// Splits a CV into fact cards (one per job / project / section) and finds the ones relevant to a question.
/// Putting the right card, with its company or project name, right next to the question stops small models from
/// crediting a project to the wrong employer: the main accuracy problem seen with long CVs.
/// </summary>
public static partial class CvKnowledge
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "you", "your", "have", "has", "had", "are", "was", "were", "what", "how", "why",
        "when", "where", "which", "who", "can", "could", "would", "should", "will", "did", "does", "about", "tell",
        "time", "describe", "explain", "give", "example", "experience", "worked", "work", "working", "any", "some",
        "this", "that", "these", "those", "there", "their", "they", "them", "our", "out", "from", "into", "over",
        "more", "most", "very", "also", "just", "like", "been", "being", "make", "made", "sure", "used", "using",
        "use", "me", "my", "i", "we", "us", "it", "its", "of", "to", "in", "on", "at", "by", "or", "an", "a", "is",
        "be", "do", "so", "if", "as", "not", "no", "yes", "okay", "ok", "please", "thank", "thanks", "one", "all",
    };

    // "August 2025 – Present", "2021 - present", "Nov 2024 to May 2025", "(2018 - 2021)"
    [GeneratedRegex(@"(?:(?:jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?\s+)?(?:19|20)\d\d\s*(?:–|—|-|to)\s*(?:(?:jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*\.?\s+)?(?:(?:19|20)\d\d|present|current|now|date)",
        RegexOptions.IgnoreCase)]
    private static partial Regex DateRangeRegex();

    [GeneratedRegex(@"[a-z0-9#+.]+", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRegex();

    public static IReadOnlyList<FactCard> BuildCards(string cv)
    {
        var cards = new List<FactCard>();
        if (string.IsNullOrWhiteSpace(cv)) return cards;

        var lines = cv.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).ToList();
        string section = "Profile";
        string? title = null;
        var body = new List<string>();

        void Flush()
        {
            if (body.Count > 0 || title is not null)
            {
                var facts = MergeWrappedLines(body);
                if (facts.Count > 0) cards.Add(new FactCard(title ?? section, facts));
            }
            body.Clear();
            title = null;
        }

        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length == 0) continue;

            if (IsSectionHeading(line))
            {
                Flush();
                section = ToTitleCase(line);
                continue;
            }

            if (!IsBullet(line) && DateRangeRegex().IsMatch(line))
            {
                Flush();
                string head = CleanTitle(line);
                // "Senior Software Developer | August 2025 – Present" + next line "HelaO2 PVT LTD"
                string? next = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0);
                if (next is not null && !IsBullet(next) && !IsSectionHeading(next) && next.Length <= 70 &&
                    !DateRangeRegex().IsMatch(CleanTitle(next) == string.Empty ? next : next.Split('|')[0]) && !next.EndsWith('.'))
                {
                    string company = CleanTitle(next);
                    if (company.Length > 0)
                    {
                        head = $"{head} — {company}";
                        i++;
                    }
                }
                title = head;
                continue;
            }

            body.Add(line);
        }
        Flush();
        return cards;
    }

    /// <summary>The cards most relevant to a question (best first), only those that actually match.</summary>
    public static IReadOnlyList<(FactCard Card, double Score)> FindRelevant(IReadOnlyList<FactCard> cards, string question, int max = 2)
    {
        var query = Terms(question).Distinct().ToList();
        if (query.Count == 0 || cards.Count == 0) return Array.Empty<(FactCard, double)>();

        // IDF over cards: rare words ("Oracle", "OAuth", "deadlock") matter more than common ones.
        var docs = cards.Select(c => (Card: c, Title: Terms(c.Title).ToHashSet(), Body: Terms(string.Join(' ', c.Lines)).ToList())).ToList();
        double Idf(string t) => Math.Log(1 + (double)docs.Count / (1 + docs.Count(d => d.Title.Contains(t) || d.Body.Contains(t))));

        var scored = new List<(FactCard, double)>();
        foreach (var d in docs)
        {
            double score = 0;
            foreach (var t in query)
            {
                int tf = d.Body.Count(x => x == t);
                if (tf > 0) score += Idf(t) * (1 + Math.Log(tf));
                if (d.Title.Contains(t)) score += 2 * Idf(t);
            }
            if (score > 0) scored.Add((d.Card, score));
        }
        return scored.OrderByDescending(s => s.Item2).Take(max).ToList();
    }

    /// <summary>Cards for a question, with sensible defaults for questions that name no topic.</summary>
    public static IReadOnlyList<(FactCard Card, double Score)> ForQuestion(IReadOnlyList<FactCard> cards, string question, QuestionType type)
    {
        if (type is QuestionType.Introduction or QuestionType.Motivation)
        {
            // "Tell me about yourself" / "Why this job?": the summary plus the current (first) role.
            var summary = cards.FirstOrDefault(c => c.Title.Contains("summary", StringComparison.OrdinalIgnoreCase) ||
                                                    c.Title.Contains("profile", StringComparison.OrdinalIgnoreCase) && c.Lines.Sum(l => l.Length) > 120);
            var currentRole = cards.FirstOrDefault(c => c.Title.Contains('—') || c.Title.Contains(" - "));
            var pick = summary ?? currentRole;
            return pick is null ? Array.Empty<(FactCard, double)>() : new[] { (pick, 1.0) };
        }
        if (type is QuestionType.Salary or QuestionType.YourQuestions) return Array.Empty<(FactCard, double)>();
        // Every prompt token costs time before the first word, so keep it tight: the best card, plus a second
        // one only when it is nearly as relevant.
        var found = FindRelevant(cards, question, 2);
        return found.Count == 2 && found[1].Score < found[0].Score * 0.8 ? found.Take(1).ToList() : found;
    }

    /// <summary>Compact text for the prompt: card titles with their most relevant lines.</summary>
    public static string FormatForPrompt(IReadOnlyList<(FactCard Card, double Score)> relevant, string question, int linesPerCard = 2)
    {
        if (relevant.Count == 0) return string.Empty;
        var q = Terms(question).ToHashSet();
        var parts = new List<string>();
        foreach (var (card, _) in relevant)
        {
            var best = card.Lines
                .Select((line, idx) => (line, idx, score: Terms(line).Count(q.Contains)))
                .OrderByDescending(x => x.score).ThenBy(x => x.idx)
                .Take(linesPerCard)
                .OrderBy(x => x.idx)
                .Select(x => "- " + Shorten(x.line, 130));
            parts.Add($"[{card.Title}]\n{string.Join("\n", best)}");
        }
        return string.Join("\n", parts);
    }

    /// <summary>Which card a DEEP bullet most likely came from (for the "from: ..." hint), or null.</summary>
    public static string? FindSource(IReadOnlyList<FactCard> cards, string bullet)
    {
        var terms = Terms(bullet).Distinct().ToList();
        if (terms.Count < 2) return null;
        FactCard? best = null;
        double bestScore = 0;
        foreach (var card in cards)
        {
            var words = Terms(card.Title + " " + string.Join(' ', card.Lines)).ToHashSet();
            double overlap = (double)terms.Count(words.Contains) / terms.Count;
            if (overlap > bestScore)
            {
                bestScore = overlap;
                best = card;
            }
        }
        return bestScore >= 0.45 ? best!.Title : null;
    }

    /// <summary>Best matching story for a question, if its tags or text clearly match.</summary>
    public static Story? FindStory(IReadOnlyList<Story> stories, string question)
    {
        var q = Terms(question).ToHashSet();
        if (q.Count == 0) return null;
        Story? best = null;
        double bestScore = 0;
        foreach (var s in stories)
        {
            var tags = s.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .SelectMany(Terms).ToHashSet();
            var text = Terms($"{s.Title} {s.Situation} {s.Task} {s.Action} {s.Result}").ToHashSet();
            double score = 2.0 * q.Count(tags.Contains) + q.Count(text.Contains);
            if (score > bestScore)
            {
                bestScore = score;
                best = s;
            }
        }
        return bestScore >= 2 ? best : null; // at least one tag, or two words of the story
    }

    public static IEnumerable<string> Terms(string text) =>
        TokenRegex().Matches(text.ToLowerInvariant())
            .Select(m => m.Value.Trim('.', '+'))
            .Where(t => t.Length >= 2 && !StopWords.Contains(t))
            .Select(Stem);

    private static string Stem(string t)
    {
        // Light stemming so "deployments" ~ "deployment", "tested" ~ "test", "integrating" ~ "integrat".
        if (t.Length > 5 && t.EndsWith("ing")) return t[..^3];
        if (t.Length > 4 && t.EndsWith("ed")) return t[..^2];
        if (t.Length > 4 && t.EndsWith("es")) return t[..^2];
        if (t.Length > 3 && t.EndsWith('s') && !t.EndsWith("ss")) return t[..^1];
        return t;
    }

    private static bool IsBullet(string line) => line.StartsWith('•') || line.StartsWith('-') || line.StartsWith('*') || line.StartsWith('▪');

    private static bool IsSectionHeading(string line)
    {
        if (line.Length < 4 || line.Length > 45 || IsBullet(line)) return false;
        int letters = line.Count(char.IsLetter);
        return letters >= 4 && line.Where(char.IsLetter).All(char.IsUpper) && !line.Contains('|');
    }

    private static string CleanTitle(string line)
    {
        string t = DateRangeRegex().Replace(line, string.Empty);
        t = Regex.Replace(t, @"\b(remote|on-?site|hybrid|contract)\b", string.Empty, RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"[\(\)\[\]]", " ");
        t = Regex.Replace(t, @"\s*[|,–—-]\s*$|^\s*[|,–—-]\s*", string.Empty);
        t = Regex.Replace(t, @"(\s*\|\s*)+", " | ").Trim(' ', '|', ',', '-', '–');
        return Regex.Replace(t, @"\s{2,}", " ").Trim();
    }

    /// <summary>PDF text often wraps one bullet over several lines: join continuation lines to their bullet.</summary>
    private static List<string> MergeWrappedLines(List<string> lines)
    {
        var merged = new List<string>();
        foreach (string raw in lines)
        {
            string line = raw.TrimStart('•', '-', '*', '▪', ' ');
            bool startsNew = IsBullet(raw) || merged.Count == 0 || merged[^1].EndsWith('.') || merged[^1].EndsWith(':') ||
                             (line.Length > 0 && char.IsUpper(line[0]) && line.Contains(':') && line.IndexOf(':') < 40);
            if (startsNew) merged.Add(line);
            else merged[^1] = $"{merged[^1]} {line}";
        }
        return merged.Where(l => l.Length > 2).ToList();
    }

    private static string ToTitleCase(string heading) =>
        string.Join(' ', heading.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w is "and" or "of" or "&" ? w : char.ToUpperInvariant(w[0]) + w[1..]));

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";
}
