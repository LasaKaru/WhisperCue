using System.Text;
using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

/// <summary>
/// Splits one streamed LLM output into the QUICK and DEEP panels as tokens arrive.
/// Markers can arrive split across tokens ("[DE" + "EP]"), so a trailing partial marker is held back.
/// </summary>
public sealed partial class DualResponseParser
{
    private readonly StringBuilder _raw = new();

    public string Raw => _raw.ToString();

    public (string Quick, string Deep) Append(string chunk)
    {
        _raw.Append(chunk);
        return Parse(_raw.ToString(), isFinal: false);
    }

    public (string Quick, string Deep) Complete() => Parse(_raw.ToString(), isFinal: true);

    public static (string Quick, string Deep) Parse(string raw, bool isFinal)
    {
        string text = StopTokenRegex().Replace(raw, string.Empty);
        text = QuickTagRegex().Replace(text, string.Empty);

        string quick;
        string deep;
        var deepMatch = DeepTagRegex().Match(text);
        if (deepMatch.Success)
        {
            quick = text[..deepMatch.Index];
            deep = text[(deepMatch.Index + deepMatch.Length)..];
        }
        else
        {
            quick = text;
            deep = string.Empty;
            if (!isFinal) quick = TrimPartialMarker(quick);
        }

        if (!isFinal) deep = TrimPartialMarker(deep);
        return (CleanQuick(quick), CleanDeep(deep));
    }

    /// <summary>Number of bullet lines already present in the DEEP section.</summary>
    public static int CountDeepBullets(string raw)
    {
        var m = DeepTagRegex().Match(raw);
        if (!m.Success) return 0;
        return BulletRegex().Matches(raw[(m.Index + m.Length)..]).Count;
    }

    private static string TrimPartialMarker(string s)
    {
        // Hold back "[", "[D", "[DE", "[DEE", "[DEEP" and "<|im_..." fragments at the end.
        int bracket = s.LastIndexOf('[');
        if (bracket >= 0 && s.Length - bracket <= 7 && s.IndexOf(']', bracket) < 0)
            return s[..bracket];
        int angle = s.LastIndexOf('<');
        if (angle >= 0 && s.Length - angle <= 12 && s.IndexOf('>', angle) < 0)
            return s[..angle];
        return s;
    }

    private static string CleanQuick(string s)
    {
        s = s.Replace("**", string.Empty);
        s = LeadingLabelRegex().Replace(s, string.Empty);
        return s.Trim();
    }

    private static string CleanDeep(string s)
    {
        s = s.Replace("**", string.Empty).Trim('\r', '\n', ' ');
        // Normalise "* " / "• " / "1. " bullets to "• ".
        s = BulletPrefixRegex().Replace(s, "• ");
        // Source tags small models like to add: "• [MY CV] ...", "(JD: Mentor engineers)".
        s = BulletLabelRegex().Replace(s, "• ");
        s = SourceNoteRegex().Replace(s, string.Empty);
        // A bullet marker with no text yet (the model was stopped at, or is about to write, the next bullet).
        s = DanglingBulletRegex().Replace(s, string.Empty);
        return s.Trim();
    }

    [GeneratedRegex(@"<\|[^|>]*\|>|</s>|<eos>|<end_of_turn>", RegexOptions.IgnoreCase)]
    private static partial Regex StopTokenRegex();

    [GeneratedRegex(@"\[\s*QUICK\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex QuickTagRegex();

    [GeneratedRegex(@"\[\s*DEEP\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex DeepTagRegex();

    [GeneratedRegex(@"(?m)^\s*(?:[-*•]|\d+[.)])\s+")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"(?m)^[ \t]*(?:[-*•]|\d+[.)])[ \t]+")]
    private static partial Regex BulletPrefixRegex();

    [GeneratedRegex(@"(?m)^• *\[[^\]\n]{1,24}\] *:? *")]
    private static partial Regex BulletLabelRegex();

    [GeneratedRegex(@" *\((?:JD|Job Description|CV|My CV|Source)\b[^)\n]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex SourceNoteRegex();

    [GeneratedRegex(@"(?:\r?\n|^)[ \t]*(?:[-*•]|\d+[.)])?[ \t]*$")]
    private static partial Regex DanglingBulletRegex();

    [GeneratedRegex(@"^\s*(?:quick(?: spoken)? answer|answer|say this)\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingLabelRegex();
}
