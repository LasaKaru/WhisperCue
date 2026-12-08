using System.Text.RegularExpressions;

namespace HelaO2WhisperCue.Services;

/// <summary>One expert-written answer to a textbook technical question.</summary>
public sealed record TechAnswer(string Topic, string Category, string Question, string Quick, string Deep, Regex Pattern);

/// <summary>
/// Expert answers to the technical questions interviewers ask most, whatever the CV says: concepts, coding and
/// system design. They are general knowledge, never claims about the candidate's experience.
///
/// Used two ways: a plain textbook question ("What is a deadlock?") is answered instantly from here; any other
/// question about one of these topics gets the reference text as correct background, so a small local model
/// explains it accurately instead of guessing.
/// </summary>
public static class TechAnswerLibrary
{
    public static IReadOnlyList<TechAnswer> All { get; } = Build();

    /// <summary>Every entry whose topic the question mentions, most specific (longest match) first.</summary>
    public static IReadOnlyList<TechAnswer> Find(string question)
    {
        if (string.IsNullOrWhiteSpace(question)) return Array.Empty<TechAnswer>();
        string q = question.ToLowerInvariant();
        return All.Select(a => (a, m: a.Pattern.Match(q)))
            .Where(x => x.m.Success)
            .OrderByDescending(x => x.m.Length)
            .Select(x => x.a)
            .ToList();
    }

    /// <summary>
    /// The entry to show instantly, or null. Only for a plain knowledge question about exactly one topic: "What is
    /// Kafka and how have you used it?" or "Compare Docker and Kubernetes" go to the model (with the references).
    /// </summary>
    public static TechAnswer? FindInstant(string question, QuestionType type)
    {
        if (!QuestionClassifier.IsKnowledgeQuestion(type) || QuestionClassifier.AsksAboutMyExperience(question)) return null;
        if (question.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 24) return null; // multi-part question
        var found = Find(question);
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Background for the prompt: the spoken answers of up to two matching topics.</summary>
    public static string ReferenceFor(string question, int max = 2) =>
        string.Join("\n", Find(question).Take(max).Select(a => $"[{a.Topic}] {FirstSentences(a.Quick, max == 1 || Find(question).Count == 1 ? 2 : 1)}"));

    /// <summary>Every prompt token delays the first word, so the background is the answer's key sentence(s).</summary>
    private static string FirstSentences(string text, int count)
    {
        var parts = Regex.Split(text, @"(?<=[.!?])\s+(?=[A-Z])");
        return string.Join(" ", parts.Take(count));
    }

    private static TechAnswer E(string topic, string category, string pattern, string question, string quick, params string[] deep) =>
        new(topic, category, question, quick, string.Join("\n", deep.Select(d => "• " + d)),
            new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled));

    private const string Vs = @"\s*(?:and|vs\.?|versus|or|&)\s*(?:an?\s+|the\s+)?";

    private static IReadOnlyList<TechAnswer> Build() => new[]
    {
        // ---------- Concurrency and operating systems ----------
        E("Process vs thread", "Concurrency", $@"\bprocess(?:es)?{Vs}threads?\b|\bthreads?{Vs}process(?:es)?\b",
            "What's the difference between a process and a thread?",
            "A process is a running program with its own memory space and resources, so processes are isolated from each other. A thread is a path of execution inside a process: threads share the process's memory, which makes them cheap to create and quick to communicate, but means shared data needs synchronisation.",
            "Processes talk through IPC such as pipes, sockets or shared memory; threads read the same heap, guarded by locks or concurrent collections.",
            "A crash in one process doesn't take down another, but an unhandled exception in one thread usually kills the whole process.",
            "Switching between threads is cheaper than between processes, which is why web servers use a thread pool rather than a process per request."),

        E("Deadlock", "Concurrency", @"\bdead ?locks?\b",
            "What is a deadlock and how do you prevent it?",
            "A deadlock is when two or more threads or transactions each hold a resource and wait for one the other holds, so none of them can ever continue. The main ways to prevent it are to always take locks in the same order, keep locks and transactions short, and use timeouts so nothing waits forever.",
            "It needs four conditions together: mutual exclusion, hold and wait, no preemption and a circular wait; breaking any one of them prevents it.",
            "In a database, touch tables in a consistent order and keep transactions short; the engine kills one transaction as the victim, so that one should be retried.",
            "In .NET code, avoid nested locks, use Monitor.TryEnter with a timeout, and never block on async code with .Result or .Wait()."),

        E("Race condition", "Concurrency", @"\brace conditions?\b|\bthread[- ]?safe(?:ty)?\b",
            "What is a race condition?",
            "A race condition is a bug where the result depends on the timing of threads. For example, two threads both read a counter, add one and write it back, so one update is lost. The fix is to make the read-modify-write atomic, with a lock or an atomic operation, or to avoid sharing the state at all.",
            "Typical tools: the lock statement, Interlocked.Increment for counters, concurrent collections, or immutable data.",
            "In databases the same problem is a lost update; use transactions with the right isolation level, or optimistic concurrency with a row version.",
            "Race conditions are hard to reproduce, so look for shared mutable state in code review and test under concurrent load."),

        E("async / await", ".NET", @"\basync\b|\bawait\b|\basynchronous programming\b",
            "How does async and await work in C#?",
            "async and await let a method wait for slow I/O, like a database or HTTP call, without blocking the thread. At the await, the thread goes back to the pool to serve other work, and the method continues when the task completes, which is why async web APIs handle far more requests with the same threads.",
            "The compiler turns the method into a state machine; awaiting a Task registers a continuation instead of blocking.",
            "Async is for I/O-bound work; CPU-bound work needs Task.Run or Parallel instead.",
            "Avoid .Result and .Wait(), which waste threads and can deadlock; go async all the way, pass a CancellationToken, and use Task.WhenAll for parallel calls."),

        E("Garbage collection", ".NET / Java", @"\bgarbage collect(?:ion|or)?\b|\bgc\b|\bmemory leaks?\b",
            "How does garbage collection work?",
            "The garbage collector frees memory for objects that nothing references any more, so we don't release memory by hand. In .NET and Java it is generational: new objects go into a young generation that is collected often and cheaply, and objects that survive are promoted to older generations that are collected less often.",
            "It finds live objects by tracing from roots such as stack variables and static fields; everything unreachable is reclaimed and the heap is compacted.",
            "Large objects go to a separate heap, the LOH in .NET; in Java the common collectors are G1 and ZGC, tuned mainly through heap size.",
            "The GC only handles memory: files and connections still need Dispose with using, and leaks usually come from static lists or event handlers that keep objects alive."),

        // ---------- Databases ----------
        E("ACID", "Databases", @"\bacid\b",
            "What does ACID mean?",
            "ACID is the set of guarantees a database transaction gives. Atomicity: all of it happens or none of it. Consistency: constraints always hold. Isolation: concurrent transactions don't see each other's half-done work. Durability: once committed, it survives a crash.",
            "Atomicity and durability come from the write-ahead log: changes are logged before they are applied, so after a crash they can be redone or undone.",
            "Isolation levels, from read committed to serializable, trade correctness against concurrency; snapshot isolation stops readers blocking writers.",
            "The classic example is a money transfer: the debit and the credit go in one transaction, so money is never lost or created."),

        E("Database indexes", "Databases", @"\bindex(?:es|ing)?\b|\bindices\b|\bclustered\b",
            "How does a database index work?",
            "An index is a separate sorted structure, usually a B-tree, that maps column values to rows, so the database can find matching rows in a few page reads instead of scanning the whole table. It speeds up reads but costs storage and slows down inserts and updates, so index the columns used in WHERE, JOIN and ORDER BY.",
            "A clustered index stores the table's rows in key order, so there is one per table; a non-clustered index stores the key plus a pointer to the row.",
            "A covering index includes every column a query needs, so the query never has to touch the table.",
            "Check the execution plan for scans and key lookups, and don't wrap an indexed column in a function in the WHERE clause, which stops the index being used."),

        E("SQL joins", "Databases", @"\b(?:inner|left|right|outer|full|cross|self)?\s*joins?\b",
            "What's the difference between an inner join and a left join?",
            "An INNER JOIN returns only the rows that match in both tables. A LEFT JOIN returns every row from the left table, with NULLs where the right table has no match. RIGHT JOIN is the mirror image, and FULL OUTER JOIN keeps unmatched rows from both sides.",
            "LEFT JOIN plus WHERE right.Id IS NULL finds rows with no match, for example customers with no orders.",
            "A CROSS JOIN returns every combination of rows; a self join joins a table to itself, for example employees to their managers.",
            "Filters on the right-hand table belong in the ON clause of a LEFT JOIN; in WHERE they silently turn it into an inner join."),

        E("Normalization", "Databases", @"\b(?:de)?normali[sz]ation\b|\bnormal forms?\b|\b[123]nf\b",
            "What is database normalization?",
            "Normalization means organising tables so each fact is stored only once, which avoids inconsistent data when something changes. In practice we aim for third normal form: atomic columns, every column depends on the whole key, and no column depends on another non-key column.",
            "1NF: no lists or repeating groups in a column. 2NF: no dependency on only part of a composite key. 3NF: no transitive dependencies.",
            "Example: the customer's address lives in the Customers table, not copied onto every order row.",
            "For reporting and read-heavy screens we sometimes denormalize on purpose, trading duplicate data for fewer joins."),

        E("SQL vs NoSQL", "Databases", $@"\bno ?sql\b|\brelational{Vs}(?:non[- ]?relational|document)",
            "What's the difference between SQL and NoSQL databases?",
            "Relational SQL databases store data in tables with a fixed schema, joins and strong ACID transactions, which suits structured data like orders and payments. NoSQL databases, which can be document, key-value, wide-column or graph stores, trade some of that for flexible schemas and easy horizontal scaling.",
            "SQL Server, PostgreSQL or Oracle for transactional systems where consistency and complex queries matter.",
            "MongoDB for flexible documents, Redis for key-value caching, Cassandra for very high write volumes, Neo4j for relationships.",
            "Many systems use both: SQL as the source of truth, NoSQL for caching, search or high-volume events."),

        E("PL/SQL", "Databases", @"\bpl[ /.\-]?sql\b",
            "What is PL/SQL and how is it different from SQL?",
            "PL/SQL is Oracle's procedural extension to SQL. Plain SQL is declarative, one statement at a time, while PL/SQL adds variables, IF statements, loops and exception handling, and lets you package that logic as procedures, functions, packages and triggers that run inside the database.",
            "A PL/SQL block has DECLARE, BEGIN, EXCEPTION and END sections, and runs several SQL statements in one round trip to the server.",
            "For set-based work use BULK COLLECT and FORALL instead of row-by-row loops, which are much slower.",
            "It is close to T-SQL in SQL Server: the same ideas of procedures, cursors and error handling, with different syntax."),

        E("Stored procedures", "Databases", @"\bstored proc(?:edure)?s?\b",
            "What is a stored procedure and when would you use one?",
            "A stored procedure is SQL logic saved in the database and called by name with parameters. It cuts network round trips, gives applications a stable interface to the data, and with parameters it also protects against SQL injection. The downside is that logic in the database is harder to version, test and scale than application code.",
            "A procedure can change data and return several result sets; a function returns a value or a table and can be used inside a SELECT.",
            "Execution plans are cached and reused; watch for parameter sniffing when the data is very skewed.",
            "Keep procedures focused on data work, and keep them in source control with migrations."),

        E("Entity Framework", ".NET", @"\bentity framework\b|\bef core\b|\borm\b|\bn ?\+ ?1\b|\blazy loading\b",
            "How does Entity Framework Core work?",
            "Entity Framework Core is .NET's ORM: it maps C# classes to database tables, so you query with LINQ and save with SaveChanges instead of writing most SQL by hand. It tracks changes to the entities it loads and generates the INSERT, UPDATE and DELETE statements, and migrations keep the schema in step with the model.",
            "For speed: AsNoTracking for read-only queries, Select into DTOs, and Include related data to avoid the N+1 query problem.",
            "A DbContext is a unit of work and isn't thread-safe, so it is registered as scoped: one per request.",
            "For heavy reporting queries, raw SQL or Dapper is often the better tool."),

        // ---------- APIs and security ----------
        E("REST APIs", "APIs", @"\brest(?:ful)?\b",
            "What is a REST API?",
            "REST is a style for web APIs where everything is a resource with a URL, and you act on it with standard HTTP methods: GET to read, POST to create, PUT or PATCH to update, and DELETE to remove. It is stateless, so each request carries everything it needs, including the auth token, which makes it easy to scale and cache.",
            "Use proper status codes: 200 OK, 201 Created, 204 No Content, 400 for bad input, 401 and 403 for auth, 404, 409 for conflicts, 500 for server errors.",
            "GET, PUT and DELETE should be idempotent; POST usually isn't, so payment APIs accept an idempotency key.",
            "Version the API, page large lists, and document it with OpenAPI (Swagger)."),

        E("Idempotency", "APIs", @"\bidempoten(?:t|cy)\b",
            "What is idempotency and why does it matter?",
            "An operation is idempotent if doing it twice has the same effect as doing it once. It matters because networks fail and clients retry, and a retried payment request must never charge the customer twice.",
            "GET, PUT and DELETE are idempotent by design; for POST, the client sends an idempotency key, and the server stores the result and returns it again for a repeat.",
            "Message consumers get at-least-once delivery, so they record processed message IDs or use upserts.",
            "A unique constraint in the database is the final safety net against duplicates."),

        E("Authentication vs authorization", "Security", $@"\bauthenticat\w*{Vs}authori[sz]\w*|\bauthori[sz]\w*{Vs}authenticat\w*",
            "What's the difference between authentication and authorization?",
            "Authentication is proving who you are, with a password, MFA or a certificate. Authorization is deciding what you are allowed to do once we know who you are, through roles, permissions or policies. Authentication always comes first.",
            "In ASP.NET Core the authentication middleware reads the cookie or JWT and builds the user; [Authorize] attributes and policies then decide access.",
            "HTTP 401 actually means not authenticated; 403 means authenticated but not allowed.",
            "Follow least privilege: roles for simple cases, claims or policy-based rules for finer control."),

        E("OAuth 2.0", "Security", @"\boauth\s*2?(?:\.0)?\b|\bopen ?id( connect)?\b",
            "How does OAuth 2.0 work?",
            "OAuth 2.0 lets an app call an API on a user's behalf without ever seeing their password. The user signs in at the authorization server, which gives the app a short-lived access token with specific scopes, and the API checks that token on every call.",
            "Web and mobile apps use the authorization code flow with PKCE; service-to-service calls use client credentials.",
            "Access tokens are short-lived; a refresh token gets a new one without asking the user to sign in again.",
            "OAuth is about authorization; OpenID Connect adds an ID token on top for authentication, that is, who the user is."),

        E("JWT", "Security", @"\bjwts?\b|\bjson web tokens?\b|\bbearer tokens?\b",
            "What is a JWT?",
            "A JWT, or JSON Web Token, is a compact signed token in three parts: a header, a payload of claims such as the user ID, roles and expiry, and a signature. The API checks the signature with the issuer's key, so it can trust the claims without a database lookup.",
            "It is signed, not encrypted: anyone can read the payload, so never put secrets in it.",
            "Validate the issuer, audience, expiry and signature; keep access tokens short-lived and use refresh tokens for longer sessions.",
            "Revoking a JWT is the weak spot; it is handled with short lifetimes or a deny-list."),

        E("SQL injection", "Security", @"\bsql injections?\b|\binjection attacks?\b",
            "What is SQL injection and how do you prevent it?",
            "SQL injection is when user input is pasted straight into a SQL string, so an attacker can change the query, for example adding OR 1=1 to bypass a login or dropping a table. The fix is parameterized queries, so input is always treated as data and never as SQL.",
            "Use parameters with ADO.NET or Dapper, or an ORM like Entity Framework that parameterizes for you; never build SQL by concatenating input, even inside stored procedures.",
            "Defence in depth: least-privilege database accounts, input validation, and no raw database errors shown to users.",
            "Static analysis and security scans in the CI pipeline catch most mistakes early."),

        E("OWASP / web security", "Security", @"\bowasp\b|\bxss\b|\bcross[- ]site\b|\bcsrf\b",
            "What is the OWASP Top 10?",
            "The OWASP Top 10 is the standard list of the most critical web application risks, such as broken access control, injection, cryptographic failures and security misconfiguration. It works well as a checklist when building and reviewing APIs.",
            "XSS: encode output and set a Content Security Policy. CSRF: anti-forgery tokens and SameSite cookies.",
            "Broken access control: check authorization on the server for every request, never only in the UI.",
            "Keep secrets in a vault, use HTTPS everywhere, patch dependencies and log security events."),

        E("Hashing vs encryption", "Security", $@"\bhash(?:ing)?{Vs}encrypt\w*|\bencrypt\w*{Vs}hash(?:ing)?\b|\b(?:store|storing|stored) passwords?\b|\bpassword (?:hashing|storage)\b",
            "What's the difference between hashing and encryption?",
            "Encryption is two-way: data is scrambled with a key and can be decrypted with the right key, which protects data in transit and at rest. Hashing is one-way: it turns data into a fixed-size fingerprint that can't be reversed, used to check integrity and to store passwords.",
            "Passwords need a slow, salted hash such as bcrypt, PBKDF2 or Argon2; never plain SHA-256 and never reversible encryption.",
            "Symmetric encryption like AES uses one shared key and is fast; asymmetric like RSA uses a public and private key pair for key exchange and signatures, as TLS does.",
            "Keys belong in a key vault or HSM, rotated regularly, never in source code."),

        // ---------- Architecture and cloud ----------
        E("Microservices vs monolith", "Architecture", @"\bmicro ?services?\b|\bmonoliths?\b|\bmonolithic\b",
            "What are microservices, and how do they compare with a monolith?",
            "A monolith is one deployable application: simple to build, test and run, but harder to change and scale as it grows. Microservices split the system into small services, each owning its own data and deployed independently, so teams can release and scale separately, at the cost of network calls, distributed data and much more operational work.",
            "Split by business capability, give each service its own database, and communicate with REST or gRPC for queries and events for changes.",
            "You need an API gateway, centralised logging and tracing, health checks, and retries with circuit breakers.",
            "A sensible path is a well-structured modular monolith first, extracting services only where scaling or team boundaries need it."),

        E("Kafka", "Messaging", @"\bkafka\b",
            "What is Kafka and how does it work?",
            "Kafka is a distributed event-streaming platform. Producers append messages to topics, which are split into partitions and stored as an ordered, replicated log on brokers. Consumers read at their own pace by tracking an offset, so many systems can read the same events, and messages are kept for a retention period instead of disappearing once read.",
            "Partitions give parallelism and ordering per key; a consumer group shares the partitions, so each message is processed once per group.",
            "Replication with in-sync replicas and acks=all makes it durable; committing offsets after processing gives at-least-once delivery.",
            "Compared with RabbitMQ, which routes messages to queues and deletes them once consumed, Kafka suits high-volume streams, event sourcing and replaying history."),

        E("Message queues", "Messaging", @"\bmessage (?:queue|broker|bus)s?\b|\brabbit ?mq\b|\bpub ?/? ?sub\b|\bservice bus\b|\bevent[- ]driven\b",
            "What is a message queue and why would you use one?",
            "A message queue lets one service hand work to another without waiting for it: the producer puts a message on the queue and a consumer processes it when it can. That decouples the services, absorbs traffic spikes, and if the consumer is down the messages simply wait.",
            "Point-to-point queues give each message to one consumer; publish-subscribe topics give a copy to every subscriber.",
            "Delivery is usually at-least-once, so consumers must be idempotent; messages that keep failing go to a dead-letter queue.",
            "Examples: RabbitMQ, Azure Service Bus and Amazon SQS for queues; Kafka for high-volume event streams."),

        E("Docker", "Cloud", @"\bdocker\b|\bcontaineri[sz](?:e|ed|ation)\b|\bcontainers?\b",
            "What is Docker and how is a container different from a virtual machine?",
            "Docker packages an application with its runtime, libraries and configuration into an image, and runs it as an isolated container. Containers share the host's kernel, so unlike virtual machines they start in seconds and use far less memory, and the same image runs the same way on a laptop, in testing and in production.",
            "A Dockerfile builds the image in layers; multi-stage builds keep it small, for example building with the .NET SDK image and running on the ASP.NET runtime image.",
            "Containers are disposable: keep state in volumes or databases and pass configuration through environment variables.",
            "Docker Compose runs several containers together locally; Kubernetes runs them at scale in production."),

        E("Kubernetes", "Cloud", @"\bkubernetes\b|\bk8s\b|\bpods?\b|\bhorizontal pod autoscal\w*|\bhpa\b",
            "How does Kubernetes work, and how does it scale an application?",
            "Kubernetes runs containers across a cluster of machines and keeps them in the state you declare. You describe a Deployment, for example three replicas of an image, and it schedules the pods, restarts failed ones, does rolling updates, and puts a Service in front to load-balance between them.",
            "Scaling: the Horizontal Pod Autoscaler adds or removes pods based on CPU, memory or custom metrics, and the cluster autoscaler adds nodes when pods don't fit.",
            "Liveness and readiness probes tell it when to restart a pod and when to send it traffic.",
            "Configuration comes from ConfigMaps and Secrets, and an Ingress exposes HTTP routes to the outside world."),

        E("CI/CD", "DevOps", @"\bci ?/? ?cd\b|\bcontinuous (?:integration|delivery|deployment)\b|\b(?:build|deployment|release|ci) pipelines?\b",
            "What is CI/CD?",
            "Continuous integration means every push is built and tested automatically, so problems show up within minutes. Continuous delivery goes further: every build that passes is packaged and ready to release at the push of a button, and continuous deployment releases it to production automatically.",
            "A typical pipeline: restore, build, unit tests, static analysis and security scans, package an artifact or image, deploy to staging, smoke test, then production.",
            "Common tools are GitHub Actions, Azure DevOps, Jenkins and GitLab CI, with the pipeline kept as YAML in the repository.",
            "Safe releases use blue-green or canary deployments, feature flags and automatic rollback when health checks fail."),

        E("Caching", "Architecture", @"\bcach(?:e|es|ing)\b|\bredis\b|\bmemcached?\b",
            "What is caching and how does it improve performance?",
            "Caching keeps a copy of frequently read data in fast storage, usually memory, so we don't hit the database or a slow service every time. The usual pattern is cache-aside: read from the cache, and on a miss load from the database and store it with an expiry time.",
            "Layers: an in-process memory cache, a distributed cache like Redis shared by all servers, and HTTP or CDN caching at the edge.",
            "The hard part is invalidation: use expiry times, remove entries when the data changes, and be careful caching anything that must be exact, like balances.",
            "When a popular key expires, many requests can hit the database at once; prevent it with a lock or staggered expiry times."),

        E("Load balancing", "Architecture", @"\bload[- ]?balanc\w*",
            "What is load balancing?",
            "A load balancer spreads incoming requests across several servers so none is overloaded, and it stops sending traffic to servers that fail their health checks. That gives both scale and high availability.",
            "Algorithms: round robin, least connections, or hashing the client IP when requests must stick to one server.",
            "Layer 4 balancers route by IP and port; layer 7 balancers understand HTTP, so they can route by path and terminate TLS.",
            "Keep servers stateless, with sessions in Redis or in a token, so any server can handle any request."),

        E("CAP theorem", "Distributed systems", @"\bcap theorem\b|\bcap\b",
            "What is the CAP theorem?",
            "The CAP theorem says that when a distributed system has a network partition, it must choose between consistency, where every read sees the latest write, and availability, where every request still gets an answer. Partitions can't be avoided in practice, so the real choice is CP or AP for each part of the system.",
            "CP systems, like a bank ledger, refuse or delay requests during a partition rather than return stale data.",
            "AP systems, like Cassandra or DynamoDB by default, stay available and reconcile later: eventual consistency.",
            "PACELC extends it: even without a partition, you trade latency against consistency."),

        // ---------- Design and object-oriented programming ----------
        E("SOLID principles", "Design", @"\bsolid\b",
            "What are the SOLID principles?",
            "SOLID is five design principles for maintainable object-oriented code: Single responsibility, Open-closed, Liskov substitution, Interface segregation and Dependency inversion. Together they keep classes small, focused, and easy to change and test.",
            "S: a class has one reason to change. O: extend behaviour with new classes rather than editing working code. L: a subclass must work wherever its base class does.",
            "I: prefer small, specific interfaces over one large one. D: depend on abstractions, with concrete classes injected from outside.",
            "In .NET this shows up as interfaces plus dependency injection, which also makes unit testing with mocks easy."),

        E("Dependency injection", "Design", @"\bdependency injection\b|\binversion of control\b|\bioc\b|\bdi container\b",
            "What is dependency injection?",
            "Dependency injection means a class receives the things it depends on, usually through its constructor, instead of creating them itself. That keeps classes loosely coupled, lets you swap implementations, and makes unit testing easy because you can pass in mocks.",
            "In ASP.NET Core you register services in the built-in container and it builds the object graph for you.",
            "Lifetimes: transient is new every time, scoped is one per request, singleton is one for the app; never inject a scoped service such as a DbContext into a singleton.",
            "Prefer constructor injection, and depend on interfaces rather than concrete classes."),

        E("Design patterns", "Design", @"\bdesign patterns?\b|\bsingleton\b|\b(?:factory|repository|strategy|observer|adapter|decorator) pattern\b",
            "What are design patterns? Which ones are most useful?",
            "Design patterns are proven solutions to common design problems. Useful ones are Singleton, one shared instance; Factory, which hides how objects are created; Strategy, which swaps algorithms behind an interface; Observer, for event notifications; and Repository, which hides data access behind a collection-like interface.",
            "In .NET, register a singleton in the DI container instead of writing a static Instance property, so it stays testable.",
            "Strategy example: a different fee calculation per account type, chosen at run time instead of a long if-else chain.",
            "Use a pattern to solve a real problem, not for its own sake; too many layers make simple code hard to follow."),

        E("OOP principles", "Design", @"\boop\b|\bobject[- ]oriented\b|\bfour pillars\b|\bpolymorphism\b|\bencapsulation\b|\binheritance\b|\babstraction\b",
            "What are the four pillars of object-oriented programming?",
            "Object-oriented programming models a system as objects that keep data and behaviour together. Its four pillars are encapsulation, hiding internal state behind methods; abstraction, exposing only what matters; inheritance, reusing a base class; and polymorphism, one interface with many implementations chosen at run time.",
            "Polymorphism example: an IPaymentProcessor interface with card and wallet implementations; the caller just calls Process.",
            "Encapsulation protects rules, for example an Account whose balance only changes through Deposit and Withdraw.",
            "Prefer composition and interfaces over deep inheritance trees, which become fragile."),

        E("Abstract class vs interface", "Design", $@"\babstract class(?:es)?{Vs}interfaces?\b|\binterfaces?{Vs}abstract class(?:es)?\b|\babstract class(?:es)?\b",
            "What's the difference between an abstract class and an interface?",
            "An interface is a contract: it says what a class can do, and a class can implement many interfaces. An abstract class is a partial base class: it can hold fields, constructors and shared code, but a class can inherit from only one.",
            "Use an interface for a capability shared by unrelated types, like IComparable or IRepository; use an abstract class for a family with shared state and behaviour.",
            "Since C# 8 and Java 8, interfaces can have default methods, but they still can't hold instance state.",
            "Interfaces are easier to mock in unit tests, which is why code built on dependency injection uses them."),

        E("Value vs reference types", ".NET", $@"\bvalue types?\b|\breference types?\b|\bstructs?{Vs}class(?:es)?\b|\bclass(?:es)?{Vs}structs?\b|\bstack{Vs}heap\b",
            "What's the difference between value types and reference types?",
            "In C#, value types such as int, bool and structs hold their data directly, so assigning one copies the value. Reference types such as classes, strings and arrays hold a reference to an object on the heap, so two variables can point to the same object.",
            "Local value types usually live on the stack, but inside a class or an array they live on the heap; the real difference is copy versus share.",
            "Boxing wraps a value type in an object on the heap, which costs an allocation, so avoid it in hot loops.",
            "Use small immutable structs for simple values like a point or an amount, and classes for everything else."),

        E(".NET vs .NET Framework", ".NET", @"\.?net core\b|\.?net framework\b",
            "What's the difference between .NET Framework and .NET Core?",
            ".NET Framework is the original Windows-only platform, now in maintenance at version 4.8. Modern .NET, which began as .NET Core and continues as .NET 8 and later, is open source, cross-platform and much faster, and it supports containers and side-by-side versions.",
            "New projects should target modern .NET, ideally an LTS release such as .NET 8 or .NET 10; .NET Framework stays for legacy apps like Web Forms or WCF services.",
            "ASP.NET Core unifies MVC and Web API, with dependency injection, configuration and logging built in.",
            "Migration is usually done project by project, starting with class libraries, helped by the .NET Upgrade Assistant."),

        E("Unit testing", "Testing", @"\bunit tests?\b|\bunit testing\b|\btdd\b|\btest[- ]driven\b|\bmock(?:s|ing)?\b",
            "What is unit testing, and how do you write a good unit test?",
            "A unit test checks one small piece of code, like a method, in isolation, quickly and repeatably, with its dependencies replaced by mocks or fakes. It follows Arrange, Act, Assert, and the tests run on every build to catch regressions early.",
            "In .NET: xUnit or NUnit with Moq or NSubstitute; integration tests then check real pieces together, such as the API with a test database.",
            "Test behaviour rather than implementation details, and cover edge cases and error paths, not only the happy path.",
            "TDD means writing a failing test first, then the code that passes it, then refactoring."),

        E("Git merge vs rebase", "DevOps", @"\brebas(?:e|ing)\b|\bbranching strateg\w*|\bgit ?flow\b",
            "What's the difference between git merge and git rebase?",
            "Both bring work from one branch into another. Merge keeps the history exactly as it happened and adds a merge commit; rebase replays your commits on top of the target branch, giving a clean, straight history but rewriting those commits.",
            "A common habit: rebase your own feature branch onto main before the pull request, then merge or squash-merge it into main.",
            "Never rebase commits that others have already pulled, because it rewrites shared history.",
            "Branching: short-lived feature branches with pull requests and CI checks; Git Flow adds develop and release branches for scheduled releases."),

        E("Agile and Scrum", "Process", @"\bagile\b|\bscrum\b|\bkanban\b",
            "What is Agile and how does Scrum work?",
            "Agile means delivering software in small, frequent increments with constant feedback, instead of one big release at the end. Scrum is the most common framework: fixed sprints of one to four weeks, with sprint planning, a daily stand-up, a sprint review with stakeholders, and a retrospective.",
            "Roles: the Product Owner orders the backlog, the Scrum Master removes blockers, and the team commits to the sprint's work.",
            "Work is written as user stories with acceptance criteria, estimated in story points, with a shared definition of done.",
            "Kanban is the flow-based alternative: no sprints, limits on work in progress; it is common for support and operations."),

        // ---------- Data structures, algorithms and coding ----------
        E("Big O notation", "Algorithms", @"\bbig[- ]?o\b|\b(?:time|space) complexity\b",
            "What is Big O notation?",
            "Big O describes how an algorithm's time or memory grows as the input grows, ignoring constants. A hash lookup is O(1), binary search is O(log n), a single loop is O(n), a good sort is O(n log n), and nested loops over the same data are O(n squared).",
            "We usually quote the worst case, but the average matters too: a hash table is O(1) on average and O(n) with many collisions.",
            "Space complexity counts extra memory; for example, a recursive function uses stack space in proportion to its depth.",
            "The biggest wins usually come from the right data structure, like a HashSet instead of searching a list inside a loop."),

        E("Hash table", "Data structures", @"\bhash ?(?:table|map|set)s?\b|\bdictionar(?:y|ies)\b",
            "How does a hash table work?",
            "A hash table stores key-value pairs in an array of buckets: a hash function turns the key into a bucket index, so insert, lookup and delete take constant time on average. In C# that is Dictionary and HashSet; in Java, HashMap.",
            "Collisions, two keys in one bucket, are handled by chaining or open addressing, and the table resizes and rehashes when it gets too full.",
            "Keys need consistent GetHashCode and Equals, and must not change while they are in the table.",
            "The worst case is O(n) when many keys collide, and there is no ordering, so use a sorted dictionary or a tree when order matters."),

        E("Stack vs queue", "Data structures", $@"\bstacks?{Vs}queues?\b|\bqueues?{Vs}stacks?\b|\blifo\b|\bfifo\b",
            "What's the difference between a stack and a queue?",
            "A stack is last in, first out: you push and pop at the same end, like a stack of plates. A queue is first in, first out: you add at the back and remove from the front, like a line at a counter. Both operations are O(1).",
            "Stacks power function calls, undo, expression parsing and depth-first search.",
            "Queues handle tasks in arrival order, breadth-first search, and buffering between producers and consumers.",
            "In C# they are Stack<T> and Queue<T>; a PriorityQueue serves items by priority instead of arrival order."),

        E("Reverse a linked list", "Coding", @"\brevers\w* (?:a |the |an? )?(?:singly |doubly )?linked ?list\b|\blinked ?list\b.{0,40}\brevers",
            "How would you reverse a linked list?",
            "I'd reverse it in place, iteratively, with three pointers: previous, current and next. Walk the list once, and for each node save its next node, point it back to previous, then move both forward; at the end, previous is the new head. That's O(n) time and O(1) extra space.",
            "Code: prev = null; cur = head; while (cur != null) { next = cur.Next; cur.Next = prev; prev = cur; cur = next; } return prev;",
            "Edge cases: an empty list or a single node simply returns the head unchanged.",
            "A recursive version is shorter but uses O(n) stack space, so it can overflow on a very long list."),

        E("Binary search", "Coding", @"\bbinary search\b",
            "How does binary search work?",
            "Binary search finds a value in a sorted array by repeatedly halving the range: compare with the middle element, then keep only the left or the right half. It takes O(log n) time, so a million items need about 20 comparisons.",
            "Code: lo = 0, hi = n - 1; while lo <= hi: mid = lo + (hi - lo) / 2; if equal return mid; if a[mid] < target lo = mid + 1, else hi = mid - 1.",
            "Writing mid as lo + (hi - lo) / 2 avoids integer overflow; the loop condition is the usual off-by-one trap.",
            "The data must be sorted; the same idea finds the first or last match, or the smallest value that satisfies a condition."),

        // ---------- System design ----------
        E("URL shortener design", "System design", @"\burl shorten\w*|\btiny ?url\b|\bshort(?:en(?:ed|ing)?)? (?:urls?|links?)\b",
            "How would you design a URL shortener?",
            "I'd have a write API that stores each long URL under a short unique code, and a read path that looks up the code and returns a 301 or 302 redirect. Reads far outnumber writes, so the design centres on a fast key-value lookup with heavy caching.",
            "Codes: base62-encode a unique ID from a sequence or a range allocator; seven characters give about 3.5 trillion codes.",
            "Storage: a table or key-value store keyed by code, with Redis in front for popular links and a CDN at the edge.",
            "Extras: expiry dates, custom aliases, rate limiting against abuse, and click analytics sent asynchronously through a queue."),
    };
}
