using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

public enum QuestionType
{
    General,
    Introduction,
    Behavioural,
    Technical,
    Motivation,
    StrengthsWeaknesses,
    Salary,
    YourQuestions,
    /// <summary>"What is X?", "Explain X", "How does X work?", "Difference between X and Y": general knowledge.</summary>
    Concept,
    /// <summary>"How would you reverse a linked list?", "Write a query that...": an approach with its complexity.</summary>
    Coding,
    /// <summary>"Design a URL shortener", "How would you scale...": components, data flow, trade-offs.</summary>
    SystemDesign,
    /// <summary>"Have you worked with X?", "What's your experience with X?": only yes if the CV says so.</summary>
    SkillCheck,
}

/// <summary>Recognises the kind of interview question so the answer can take the right shape.</summary>
public static partial class QuestionClassifier
{
    public static QuestionType Classify(string question)
    {
        string q = question.ToLowerInvariant();
        if (YourQuestionsRegex().IsMatch(q)) return QuestionType.YourQuestions;
        // Before salary: "Write a query to find the second highest salary" is a coding question.
        if (WriteCodeRegex().IsMatch(q)) return QuestionType.Coding;
        if (SalaryRegex().IsMatch(q)) return QuestionType.Salary;
        if (IntroRegex().IsMatch(q)) return QuestionType.Introduction;
        if (BehaviouralRegex().IsMatch(q)) return QuestionType.Behavioural;
        if (SkillCheckRegex().IsMatch(q)) return QuestionType.SkillCheck;
        if (StrengthRegex().IsMatch(q)) return QuestionType.StrengthsWeaknesses;
        if (MotivationRegex().IsMatch(q)) return QuestionType.Motivation;
        if (SystemDesignRegex().IsMatch(q)) return QuestionType.SystemDesign;
        if (CodingRegex().IsMatch(q)) return QuestionType.Coding;
        if (ConceptRegex().IsMatch(q)) return QuestionType.Concept;
        if (TechnicalRegex().IsMatch(q)) return QuestionType.Technical;
        return QuestionType.General;
    }

    public static string Label(QuestionType type) => type switch
    {
        QuestionType.Introduction => "Intro",
        QuestionType.Behavioural => "Behavioural · STAR",
        QuestionType.Technical => "Technical",
        QuestionType.Concept => "Concept · expert",
        QuestionType.Coding => "Coding · approach",
        QuestionType.SystemDesign => "System design",
        QuestionType.SkillCheck => "Skill check",
        QuestionType.Motivation => "Motivation",
        QuestionType.StrengthsWeaknesses => "Strengths / weaknesses",
        QuestionType.Salary => "Salary / notice",
        QuestionType.YourQuestions => "Your questions for them",
        _ => string.Empty,
    };

    /// <summary>Extra instruction for the answer, placed next to the question.</summary>
    public static string Hint(QuestionType type) => type switch
    {
        QuestionType.Introduction => "Intro: a 30-second pitch - current role, my top 1-2 CV achievements, why this job.",
        QuestionType.Behavioural => "Behavioural: one real CV story in STAR form.",
        QuestionType.Technical => "Technical: explain briefly, then where I used it (or say honestly I haven't).",
        QuestionType.Concept => "Technical concept: answer like an expert engineer. QUICK: what it is and how it works, in plain spoken words. DEEP: how it works step by step or its key parts and functions; a trade-off or common mistake; when to use it.",
        QuestionType.Coding => "Coding question: QUICK: my approach in plain words, with its time and space complexity. DEEP: the key steps or lines of code; an edge case to handle; an alternative approach.",
        QuestionType.SystemDesign => "System design: QUICK: the high-level design in plain words. DEEP: the main components and data flow; storage and scaling choices; the key trade-off.",
        QuestionType.SkillCheck => "Skill check: say yes only if my CV shows it, with where and how I used it.",
        QuestionType.Motivation => "Motivation: link this job to what I have done; specific, no flattery.",
        QuestionType.StrengthsWeaknesses => "One genuine point with a CV example; for a weakness, how I improve it.",
        QuestionType.Salary => "Salary/notice: only figures from EXTRA NOTES; never invent a number.",
        QuestionType.YourQuestions => "They ask if I have questions: QUICK a short lead-in; DEEP three smart questions about the team, the tech and success in the role.",
        _ => string.Empty,
    };

    [GeneratedRegex(@"\b(any|do you have( any)?|got any) questions (for (me|us)|about)|anything (you'?d like|you want) to ask|questions for us")]
    private static partial Regex YourQuestionsRegex();

    [GeneratedRegex(@"\b(salary|compensation|expected (pay|package|ctc)|expectations? (for|on) (pay|salary)|notice period|how soon can you (start|join)|current (ctc|package))\b")]
    private static partial Regex SalaryRegex();

    [GeneratedRegex(@"\b(tell (me|us) about yourself|introduce yourself|walk (me|us) through your (background|cv|resume|career)|(quick|brief) (overview|introduction) of your (background|self|experience)|about your background)\b")]
    private static partial Regex IntroRegex();

    [GeneratedRegex(@"\b(tell (me|us) about a time|describe a (time|situation)|give (me|us) an example|share an example|a time when you|how did you (handle|deal|manage|resolve)|have you ever (had|faced|dealt))\b")]
    private static partial Regex BehaviouralRegex();

    [GeneratedRegex(@"\b(strength|weakness|biggest (challenge|failure|mistake)|what are you (good|bad) at|area(s)? (of|for) improvement)")]
    private static partial Regex StrengthRegex();

    [GeneratedRegex(@"\b(why (do you want|are you interested|this (role|company|job|bank|position)|should we hire|join)|where do you see yourself|what (motivates|interests) you|why are you leaving)\b")]
    private static partial Regex MotivationRegex();

    /// <summary>True when the question is general technical knowledge rather than about my own experience.</summary>
    public static bool IsKnowledgeQuestion(QuestionType type) => type is QuestionType.Concept or QuestionType.Coding or QuestionType.SystemDesign;

    /// <summary>"... and how have you used it?": the question also asks about my own experience.</summary>
    public static bool AsksAboutMyExperience(string question) => ExperienceRegex().IsMatch(question.ToLowerInvariant());

    [GeneratedRegex(@"\b(have you (ever )?(worked|used|done|built|written|coded|programmed|deployed|implemented|configured|managed|tried)|did you (ever )?(work|use|build)|(your|any) (experience|exposure|background|knowledge) (with|in|on|of)|are you (familiar|comfortable|experienced|proficient) with|do you (have|know|use) (any )?(experience|hands[- ]on)|how (much|many years of) experience|worked (with|on) \w+ before)")]
    private static partial Regex SkillCheckRegex();

    [GeneratedRegex(@"\bwrite (a|an|the|some)? ?(function|method|program|query|code|class|algorithm|sql|script)")]
    private static partial Regex WriteCodeRegex();

    [GeneratedRegex(@"\b(how would you (design|architect|scale)|design (a|an)\b|system design|high[- ]level design|architecture (for|of) (a|an)\b)")]
    private static partial Regex SystemDesignRegex();

    [GeneratedRegex(@"\b(write (a|an|the|some)? ?(function|method|program|query|code|class|algorithm|sql|script)|implement (a|an)\b|how (would|do|can|will) you (reverse|sort|find|detect|check|remove|merge|count|search|traverse|swap|validate|parse|convert|implement|code)|reverse (a|an|the)\b|(time|space) complexity|big[- ]?o\b|fizz ?buzz|palindrome|fibonacci|binary search|linked list|two sum|anagram|bubble sort|quick ?sort|merge sort)")]
    private static partial Regex CodingRegex();

    [GeneratedRegex(@"\b(what(?:'s| is| are| does) (?!your|you\b|the (?:biggest|best|worst|most|salary|notice)|it like|a time|that like)|explain(?! (?:your|how you|what you|why you|about your))|how does|how do \w+(?: \w+){0,3} work|what happens (?:when|if)|differences? between|compare|why (?:do|would|should) (?:we|you|one|someone) use|when (?:would|should) you use|advantages|disadvantages|pros and cons|can you define|meaning of|stands? for)")]
    private static partial Regex ConceptRegex();

    [GeneratedRegex(@"\b(have you|did you|you (?:have )?used|you worked|your (?:experience|project|team|company|current|last|previous)|in your|at your|tell (?:me|us) about a time|where have you)\b")]
    private static partial Regex ExperienceRegex();

    [GeneratedRegex(@"\b(how would you (design|build|implement|scale|optimi[sz]e|debug|handle)|what is (a|an|the)? ?\w+|difference between|explain|how does|how do (you|we) (ensure|make sure|test|deploy|secure|handle)|design (a|an)|architecture|algorithm|complexity|database|api|sql|security|testing|deploy)")]
    private static partial Regex TechnicalRegex();
}
