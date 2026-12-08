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
        // Only first-person sentences are claims ("I used Kafka", "- Built the Kafka consumer..."): explaining a
        // technology ("Kafka is a distributed log") is general knowledge. Sentences that deny the skill or talk
        // about learning it are honest, not claims.
        var claimSentences = SentenceSplit().Split(answer).Where(s => FirstPersonCue().IsMatch(s) && !HonestyCue().IsMatch(s)).ToList();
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

    /// <summary>"I", "my", "we", "our", or a bullet that starts with a past-tense action ("Built", "Led", "Used").</summary>
    private static Regex FirstPersonCue() => s_firstPersonCue;
    private static readonly Regex s_firstPersonCue = new(
        @"\b(?:I|I'm|I've|I'd|I'll|me|my|we|we've|our|us)\b|^\W*(?:built|led|used|designed|developed|implemented|created|managed|deployed|migrated|integrated|wrote|configured|automated|maintained|delivered|optimi[sz]ed|reduced|improved|worked|architected|introduced|launched|ran|set up|owned|handled|supported|tuned)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Words the answer may not use after an honest "I haven't used X" opening: the one-word names of the
    /// missing items ("Kafka", "bank", "banking"). Multi-word aliases are left alone: their first word is often an
    /// ordinary word.
    /// </summary>
    public static IReadOnlyList<string> WordsToAvoid(IReadOnlyList<string> missingNames, string cv = "") =>
        Catalog.Where(c => missingNames.Contains(c.Name))
            .SelectMany(c => c.Aliases.Append(c.Name).Concat(CloseWords(c.Name)))
            .Where(a => a.Length >= 3 && a.All(char.IsLetterOrDigit))
            .Select(a => a.ToLowerInvariant())
            .Where(a => a is not ("container" or "containers" or "mobile" or "test" or "spring" or "rails" or "pci"))
            // A close word the CV itself uses ("finance" module, "payments") is real experience: keep it allowed.
            .Where(a => !Mentions(cv, new[] { a }))
            .Distinct()
            .ToList();

    /// <summary>
    /// Words a small model reaches for to claim an industry anyway once its name is blocked. Measured: with
    /// "bank" blocked, "Have you worked in a bank?" got "...experience with financial institutions at (a rubber
    /// manufacturer)".
    /// </summary>
    private static IEnumerable<string> CloseWords(string name) => name switch
    {
        "banking / financial-institution experience" => new[] { "financial", "finance", "fintech", "banker", "lending", "loans" },
        "insurance-industry experience" => new[] { "insurer", "insurers", "underwriting", "claims" },
        "healthcare-industry experience" => new[] { "medical", "patient", "patients", "clinic" },
        "telecom-industry experience" => new[] { "telco", "telecoms", "carrier" },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// Words for the nearest experience a CV might have instead ("Kafka" → messaging, events, integration), used to
    /// find the CV facts for an honest "I haven't used X, but the closest thing I've done is..." answer.
    /// </summary>
    public static string RelatedTerms(IEnumerable<string> missingNames) => string.Join(" ", missingNames.Select(name => name switch
    {
        "Kafka" or "RabbitMQ" => "messaging queue events event-driven streaming integration microservices service bus signalr background jobs",
        "Oracle database" or "PL/SQL" => "sql server mssql database stored procedures queries t-sql performance",
        "Java" or "Kotlin" or "Scala" or "Go" or "Ruby" or "PHP" => "c# .net backend api object-oriented services",
        "Python" => "scripting automation c# backend data",
        "React" or "Angular" or "Vue" or "TypeScript" or "Blazor" => "frontend javascript ui web razor html css mvc",
        "AWS" or "Google Cloud" or "Azure" => "cloud hosting deployment server iis infrastructure",
        "Kubernetes" or "Docker" or "Terraform" or "Jenkins" => "deployment ci/cd pipeline server iis devops microservices automation",
        "Swift / iOS" or "Android" or "mobile app development" or "Flutter" => "maui xamarin mobile app cross-platform",
        "MongoDB" or "Redis" or "Elasticsearch" or "Spark / Hadoop" => "database sql caching performance queries data",
        "GraphQL" or "WCF" => "rest api web api integration services",
        "unit testing" or "automated UI testing" => "testing debugging quality code review",
        "banking / financial-institution experience" or "insurance-industry experience" => "finance payments transactions erp accounting secure compliance audit enterprise",
        "core banking systems" or "SWIFT payments" or "PCI DSS" => "payments transactions integration secure compliance enterprise",
        _ => "",
    }));

    /// <summary>Industry entries ("banking / financial-institution experience") as opposed to tools.</summary>
    public static bool IsIndustry(string name) => name.EndsWith(" experience", StringComparison.Ordinal);

    /// <summary>The name as it is said out loud: "Spark or Hadoop", "banking or financial institutions".</summary>
    public static string SpokenName(string name) => name switch
    {
        "banking / financial-institution experience" => "banking or financial services",
        _ when IsIndustry(name) => name.Replace("-industry experience", string.Empty).Replace(" experience", string.Empty),
        _ => name.Replace(" / ", " or "),
    };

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
