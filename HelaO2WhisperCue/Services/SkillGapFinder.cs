using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

/// <summary>
/// Finds technologies and industries the job description asks for that the CV never mentions, so the model can
/// be told explicitly to be honest about them instead of "tailoring" its way into claiming them.
/// </summary>
public static class SkillGapFinder
{
    // Display name -> aliases. Separators inside an alias (" ", "/", "-", ".") match any of them or nothing,
    // so "pl/sql" also matches "PLSQL" and "PL SQL".
    private static readonly (string Name, string[] Aliases)[] Catalog =
    {
        ("banking / financial-institution experience", new[] { "bank", "banks", "banking", "financial institution", "financial services", "fintech" }),
        ("insurance-industry experience", new[] { "insurance" }),
        ("healthcare-industry experience", new[] { "healthcare", "hospital", "clinical" }),
        ("telecom-industry experience", new[] { "telecom", "telecommunications" }),
        ("Oracle database", new[] { "oracle", "oracle sql", "oracle db" }),
        ("PL/SQL", new[] { "pl/sql" }),
        ("Java", new[] { "java", "spring boot", "spring" }),
        ("Kotlin", new[] { "kotlin" }),
        ("Swift / iOS", new[] { "swift", "ios" }),
        ("Android", new[] { "android" }),
        ("mobile app development", new[] { "mobile", "android", "ios", "flutter", "react native", "xamarin", "maui" }),
        ("Flutter", new[] { "flutter" }),
        ("Angular", new[] { "angular" }),
        ("Vue", new[] { "vue" }),
        ("React", new[] { "react", "react.js", "reactjs" }),
        ("TypeScript", new[] { "typescript" }),
        ("Python", new[] { "python" }),
        ("Go", new[] { "golang" }),
        ("PHP", new[] { "php", "laravel" }),
        ("Ruby", new[] { "ruby", "rails" }),
        ("Scala", new[] { "scala" }),
        ("COBOL / mainframe", new[] { "cobol", "mainframe", "as/400" }),
        ("SAP", new[] { "sap" }),
        ("Salesforce", new[] { "salesforce" }),
        ("Kafka", new[] { "kafka" }),
        ("RabbitMQ", new[] { "rabbitmq" }),
        ("AWS", new[] { "aws", "amazon web services" }),
        ("Google Cloud", new[] { "gcp", "google cloud" }),
        ("Azure", new[] { "azure" }),
        ("Kubernetes", new[] { "kubernetes", "k8s", "aks", "eks", "gke" }),
        ("Docker", new[] { "docker", "container", "containers" }),
        ("Terraform", new[] { "terraform" }),
        ("Jenkins", new[] { "jenkins" }),
        ("MongoDB", new[] { "mongodb", "mongo" }),
        ("Redis", new[] { "redis" }),
        ("Elasticsearch", new[] { "elasticsearch", "elastic search" }),
        ("Spark / Hadoop", new[] { "spark", "hadoop" }),
        ("Power BI", new[] { "power bi" }),
        ("GraphQL", new[] { "graphql" }),
        ("WCF", new[] { "wcf" }),
        ("Blazor", new[] { "blazor" }),
        ("unit testing", new[] { "unit test", "unit tests", "unit testing", "xunit", "nunit", "junit", "mstest", "tdd", "test driven" }),
        ("automated UI testing", new[] { "selenium", "cypress", "playwright" }),
        ("Git", new[] { "git", "github", "gitlab", "bitbucket", "gitflow" }),
        ("Jira", new[] { "jira" }),
        ("ITIL", new[] { "itil" }),
        ("PCI DSS", new[] { "pci dss", "pci" }),
        ("ISO 27001", new[] { "iso 27001" }),
        ("SWIFT payments", new[] { "swift message", "swift messages", "mt103" }),
        ("core banking systems", new[] { "core banking", "t24", "temenos", "finacle", "flexcube" }),
    };

    public static IReadOnlyList<string> Find(string cv, string jobDescription)
    {
        if (string.IsNullOrWhiteSpace(cv) || string.IsNullOrWhiteSpace(jobDescription)) return Array.Empty<string>();

        var gaps = new List<string>();
        foreach (var (name, aliases) in Catalog)
        {
            if (Mentions(jobDescription, aliases) && !Mentions(cv, aliases) && !gaps.Contains(name)) gaps.Add(name);
        }
        // "Swift / iOS" vs the SWIFT payments network: keep the more specific one only.
        if (gaps.Contains("SWIFT payments")) gaps.Remove("Swift / iOS");
        return gaps;
    }

    /// <summary>
    /// Technologies or industries an answer mentions that the CV never does: a warning for the user, because a
    /// small model sometimes "borrows" them from the job description or invents them.
    /// </summary>
    public static IReadOnlyList<string> FindUnsupportedClaims(string answer, string cv)
    {
        if (string.IsNullOrWhiteSpace(answer) || string.IsNullOrWhiteSpace(cv)) return Array.Empty<string>();
        var found = new List<string>();
        // Sentences that deny the skill or talk about learning it are honest, not claims.
        var claimSentences = SentenceSplit().Split(answer).Where(s => !HonestyCue().IsMatch(s)).ToList();
        foreach (var (name, aliases) in Catalog)
        {
            // Broad umbrella entries would double-report what a specific entry already covers.
            if (name == "mobile app development") continue;
            if (!found.Contains(name) && !Mentions(cv, aliases) && claimSentences.Any(s => Mentions(s, aliases))) found.Add(name);
        }
        if (found.Contains("SWIFT payments")) found.Remove("Swift / iOS");
        return found;
    }

    private static bool Mentions(string text, IEnumerable<string> aliases) =>
        aliases.Any(a => AliasRegex(a).IsMatch(text));

    /// <summary>Technologies or industries <paramref name="text"/> (e.g. a question) mentions that the CV doesn't.</summary>
    public static IReadOnlyList<string> FindMissingFromCv(string text, string cv)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(cv)) return Array.Empty<string>();
        var found = Catalog.Where(c => c.Name != "mobile app development" && Mentions(text, c.Aliases) && !Mentions(cv, c.Aliases))
            .Select(c => c.Name).Distinct().ToList();
        if (found.Contains("SWIFT payments")) found.Remove("Swift / iOS");
        return found;
    }

    private static Regex SentenceSplit() => s_sentenceSplit;
    private static readonly Regex s_sentenceSplit = new(@"(?<=[.!?])\s+|\n", RegexOptions.Compiled);

    private static Regex HonestyCue() => s_honestyCue;
    private static readonly Regex s_honestyCue = new(
        @"\b(haven't|have not|hasn't|don't|do not|didn't|never|no (?:direct|professional|hands-on)|not (?:yet|directly|professionally|specifically)|join|opportunity|keen to|eager to|excited to learn|willing to learn|want to learn|learn(?:ing)? more|would love to|looking forward)\b|\b(?:the|this) (?:role|job|position|bank|team)\b|\byour\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, Regex> Cache = new();

    private static Regex AliasRegex(string alias)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(alias, out var rx)) return rx;
            string pattern = string.Join(@"[\s/.\-]?", alias.Split(new[] { ' ', '/', '-', '.' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            rx = new Regex($@"(?<![a-z0-9]){pattern}(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
            Cache[alias] = rx;
            return rx;
        }
    }
}
