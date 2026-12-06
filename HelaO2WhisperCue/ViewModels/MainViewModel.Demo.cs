using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Services;

namespace HelaO2WhisperCue.ViewModels;

/// <summary>Fictional sample content, used only by --screenshot (docs and the Windows CI check).</summary>
public sealed partial class MainViewModel
{
    public void LoadDemoContent()
    {
        CvText = """
            Jane Perera - Senior Software Engineer
            Colombo, Sri Lanka | 7 years of backend engineering in C# and .NET

            EXPERIENCE
            Acme Payments - Senior Software Engineer (2021 - present)
            - Led the migration of the payments monolith to six .NET 8 microservices on Azure Kubernetes Service (AKS).
            - Introduced Azure Service Bus for asynchronous events and the outbox pattern for reliable messaging.
            - Reduced p95 API latency from 900 ms to 250 ms using Redis caching and PostgreSQL read replicas.
            - Built CI/CD pipelines in GitHub Actions with Terraform, cutting release time from two days to 30 minutes.

            BlueWave Logistics - Software Engineer (2018 - 2021)
            - Built a shipment tracking REST API in ASP.NET Core and SQL Server used by 40 partner companies.
            - Rewrote the nightly billing job, reducing runtime from 6 hours to 45 minutes.

            SKILLS
            C#, .NET 8, ASP.NET Core, Azure, Docker, Kubernetes, Redis, PostgreSQL, SQL Server, Terraform
            """;
        JobDescriptionText = """
            Senior Backend Engineer - FinTech Platform
            Design and scale distributed systems on Azure. 5+ years C#/.NET, microservices and messaging
            (Azure Service Bus or Kafka), SQL performance tuning, Terraform and CI/CD. Nice to have: Kafka, OpenTelemetry.
            """;
        ExtraNotes = "Name: Jane. Notice period one month.";
        ProfileName = "Acme → FinTech (demo)";
        RenameProfile();

        Stories.Clear();
        Stories.Add(new Story
        {
            Title = "Cutting API latency at Acme",
            Tags = "performance, latency, caching, Redis, heavy load",
            Situation = "Payments API p95 latency was 900 ms at ~3,000 requests per second.",
            Task = "Bring it under 300 ms without a rewrite.",
            Action = "Added Redis caching for hot reads and PostgreSQL read replicas; profiled the slowest queries.",
            Result = "p95 dropped to 250 ms.",
        });
        Stories.Add(new Story { Title = "Billing job 6 h → 45 min", Tags = "batch, SQL Server, optimisation" });
        SelectedStory = Stories[0];

        PreparedAnswers.Clear();
        PreparedAnswers.Add(new PreparedAnswer
        {
            Question = "Tell me about yourself.",
            QuickAnswer = "I'm a senior backend engineer with seven years in C# and .NET, currently at Acme Payments where I led our move to microservices on Azure.",
            DeepAnswer = "• Led the migration to six .NET 8 microservices on AKS at Acme Payments.\n• Cut p95 latency from 900 ms to 250 ms with Redis and read replicas.",
        });
        PreparedAnswers.Add(new PreparedAnswer { Question = "Have you worked with Kafka?", QuickAnswer = "Not in production, but I've built the same patterns with Azure Service Bus." });
        SelectedPreparedAnswer = PreparedAnswers[0];
        PracticeQuestion = "Tell me about a time you had to improve the performance of a system under heavy load.";
        PracticeTranscript = "At Acme our payments API was slow under load, so I added Redis caching and read replicas, and latency went from 900 to 250 milliseconds.";
        PracticeFeedback = "Score: 8/10\nGood: Clear result with real numbers.\nImprove: Say what you measured first; link it to the job's SQL tuning requirement.\nStronger answer: At Acme Payments our p95 latency hit 900 ms at 3,000 requests a second…";
        PrepStatus = "Ready: 10 answers prepared. Review them below, delete weak ones, or export the prep report.";

        LiveTranscript = "Tell me about a time you had to improve the performance of a system under heavy load.";
        TranscriptSource = "Headset (Microsoft Teams)";
        QuestionTypeLabel = QuestionClassifier.Label(QuestionType.Behavioural);
        AnswerBadge = string.Empty;
        LatencyText = "speech→text 0.5s · first word 0.9s · 14 tok/s";
        QuickResponse = "At Acme Payments our payments API hit 900 milliseconds at the 95th percentile under about 3,000 requests a second. " +
                        "I added Redis caching for the hot reads and PostgreSQL read replicas, and we brought it down to 250 milliseconds.";
        DeepResponse = "• Profiled the slowest endpoints first, then cached hot reads in Redis at Acme Payments.\n" +
                       "• Moved reporting queries to PostgreSQL read replicas to protect the primary database.\n" +
                       "• Trade-off: short cache TTLs kept balances fresh while still removing most database load.";
        var turn = new ConversationTurn(LiveTranscript, QuickResponse, DeepResponse, DateTime.Now);
        History.Insert(0, new ConversationTurn("Tell me about yourself.", PreparedAnswers[0].QuickAnswer, PreparedAnswers[0].DeepAnswer, DateTime.Now.AddMinutes(-4)));
        History.Insert(0, turn);
        ThankYouDraft = "Subject: Thank you for today's interview\n\nDear [Interviewer name],\nThank you for the conversation about scaling your payments platform…\n\nBest regards,\nJane";
        IsListening = true;
        IsUserSpeaking = false;
        SetStatus(AppStatus.Streaming, string.Empty);
        StatusDetail = string.Empty;
        CaptureProtectionText = "● hidden from screen share";
    }
}
