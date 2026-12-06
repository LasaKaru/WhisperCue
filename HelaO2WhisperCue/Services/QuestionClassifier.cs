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
}

/// <summary>Recognises the kind of interview question so the answer can take the right shape.</summary>
public static partial class QuestionClassifier
{
    public static QuestionType Classify(string question)
    {
        string q = question.ToLowerInvariant();
        if (YourQuestionsRegex().IsMatch(q)) return QuestionType.YourQuestions;
        if (SalaryRegex().IsMatch(q)) return QuestionType.Salary;
        if (IntroRegex().IsMatch(q)) return QuestionType.Introduction;
        if (BehaviouralRegex().IsMatch(q)) return QuestionType.Behavioural;
        if (StrengthRegex().IsMatch(q)) return QuestionType.StrengthsWeaknesses;
        if (MotivationRegex().IsMatch(q)) return QuestionType.Motivation;
        if (TechnicalRegex().IsMatch(q)) return QuestionType.Technical;
        return QuestionType.General;
    }

    public static string Label(QuestionType type) => type switch
    {
        QuestionType.Introduction => "Intro",
        QuestionType.Behavioural => "Behavioural · STAR",
        QuestionType.Technical => "Technical",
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

    [GeneratedRegex(@"\b(how would you (design|build|implement|scale|optimi[sz]e|debug|handle)|what is (a|an|the)? ?\w+|difference between|explain|how does|how do (you|we) (ensure|make sure|test|deploy|secure|handle)|design (a|an)|architecture|algorithm|complexity|database|api|sql|security|testing|deploy)")]
    private static partial Regex TechnicalRegex();
}
