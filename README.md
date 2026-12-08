<p align="center"><img src="HelaO2WhisperCue/Assets/helao2-logo.png" alt="HelaO2" width="300"></p>

# WhisperCue

**A product by [HelaO2](https://helao2.com/)** · support: [support@helao2.com](mailto:support@helao2.com) · custom development and freelancing: [helao2.com](https://helao2.com/)

An offline Windows overlay for live interviews and meetings. It listens to the other people on a Google Meet or Microsoft Teams call, transcribes what they say, and streams **two answers** written from **your CV** and tailored to the **job description**:

| Card | What it shows |
|---|---|
| **QUICK SPOKEN ANSWER** | 2–3 natural first-person sentences you can say straight away |
| **DEEP TECHNICAL / CV PROOF** | 3 bullets: CV projects and tools mapped to the JD, plus a metric, trade-off or follow-up point |

Everything runs on your PC: no API key, no cloud, no per-minute cost.

```
Meet/Teams audio ─► WASAPI loopback ─► 16 kHz mono ─► voice detector (pause = end of question)
                                                          │
                                               Whisper (whisper.cpp, offline)
                                                          │ transcript
                                     Qwen2.5 3B GGUF (llama.cpp), CV+JD prefix cached in KV
                                                          │ one streamed pass: [QUICK] … [DEEP] …
                                               WPF overlay: two cards fill word by word
```

<p align="center"><img src="docs/screenshots/02-main.png" alt="WhisperCue answering a behavioural question" width="720"></p>

<sub>Real screenshots of the app, rendered on Windows by the CI build with fictional demo data.</sub>

| Prep pack | Practice mode | About / support |
|---|---|---|
| <img src="docs/screenshots/05-setup-prep.png" width="280"> | <img src="docs/screenshots/06-setup-practice.png" width="280"> | <img src="docs/screenshots/11-setup-about.png" width="280"> |

## What's in version 1.1

| | Feature |
|---|---|
| 🎯 | **Fact cards**: your CV is split into one card per job, project and section. Facts stay under their company, and the most relevant card is placed next to each question. Tested with a real CV, this stopped the model claiming experience at the very employer it was interviewing for. Each DEEP bullet shows **"↳ from: …"** so you can check it at a glance. |
| ⭐ | **Story bank**: save your best STAR stories with tags. A matching question is answered with your story. |
| 🏷 | **Question types**: intro, behavioural (STAR), technical, motivation, strengths, salary, and "do you have questions for us?", each answered in the right shape. |
| ⚡ | **Prep pack**: generates the 10 most likely questions with ready answers before the call. When one is asked, the answer appears instantly. Export a Markdown prep report. |
| 👍 | **Ratings**: 👍 saves an answer so it's shown instantly next time. 👎 or ↻ writes a fresh one. |
| 🎤 | **Practice mode**: the app reads a likely question aloud, listens to your spoken answer, then scores it with tips and a stronger version. |
| 🕘 | **History**: every question and answer of the session. Export an interview summary or draft a thank-you email. |
| 🗂 | **Profiles**: one per job application (CV version, job description, stories, prepared answers). |
| ✍ | **Answer style**: Short, Normal or Detailed; Professional, Friendly, or Simple for non-technical interviewers. |
| 🖥 | **Display**: text size, compact QUICK-only mode, teleprompter scrolling, and click-through (`Ctrl+Shift+K`) so the overlay never steals a click. |
| 🔒 | **Privacy**: settings (your CV) are encrypted for your Windows user (DPAPI). Everything runs offline. |
| 🧰 | **Installer** with Start-menu and desktop shortcuts and an optional model download. **Copy diagnostics** for support emails. |
| ✨ | HelaO2 branding: app icon, splash screen, animated status, About and credits. |

## Requirements

- Windows 10 version 2004 or later, or Windows 11 (64-bit). Version 2004 is needed for *hide from screen share*.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 8 GB RAM minimum (16 GB recommended) and a CPU with AVX2 (most CPUs from 2015 on)
- About 2.5 GB of disk space for the models

## 1. Install

### Option A: installer (easiest)

Download `WhisperCue-Setup-Cpu-1.1.0.exe` (or `-Vulkan` / `-Cuda` for a graphics card) from [Releases](https://github.com/lasakaru/whispercue/releases) and run it. It installs for your user only (no admin needed) and adds Start-menu and desktop shortcuts. Tick **Download the AI models now** to get the Fast profile during setup. Windows may show "Windows protected your PC" because the app isn't code-signed: click **More info → Run anyway**.

### Option B: download the ready-made app as a zip (no .NET SDK needed)

1. Open the [Releases page](https://github.com/lasakaru/whispercue/releases) and download the zip that fits your PC:
   - `HelaO2WhisperCue-win-x64-Cpu.zip` works on every PC
   - `HelaO2WhisperCue-win-x64-Vulkan.zip` is faster on any NVIDIA, AMD or Intel GPU
   - `HelaO2WhisperCue-win-x64-Cuda.zip` is fastest on NVIDIA GPUs (needs a current NVIDIA driver)
2. Unzip it, then right-click `download-models.ps1` and choose **Run with PowerShell**. It downloads the **Fast** profile (~2.2 GB) into `Models`.
3. Run `HelaO2WhisperCue.exe`.

The models are also in the [`models-v1` release](https://github.com/lasakaru/whispercue/releases/tag/models-v1) if you'd rather download them by hand. Put them in the `Models` folder next to the exe. The script falls back to Hugging Face if a file isn't on GitHub.

> **Publishing the releases (repo owner, one time):** go to **Actions → Windows build → Run workflow**, tick **Publish GitHub releases**, and run it. GitHub's servers download the five models from Hugging Face, check each against `scripts/models.sha256`, and upload them to `models-v1` (the 7B model in 3 parts). They then build the CPU, Vulkan and CUDA zips and publish them as release `v1.0.0`. Without this, each push still builds the three zips, which you can download from that run's **Artifacts**.

### Option C: build from source

```powershell
git clone https://github.com/lasakaru/whispercue.git
cd whispercue
.\scripts\download-models.ps1                 # Fast profile; add -Profile Accurate|Fastest|Best|All
dotnet build -c Release                       # or -p:Gpu=Vulkan / -p:Gpu=Cuda for a GPU build
.\HelaO2WhisperCue\bin\Release\net8.0-windows\HelaO2WhisperCue.exe
```

### Model profiles

Pick one in **Setup → Model profile**. All were measured end to end on a 4-vCPU cloud machine with no GPU; a normal 8-core laptop is roughly 2× faster.

| Profile | Models | Download | First word after the question* | Hearing accuracy | Answer quality |
|---|---|---|---|---|---|
| **Fast** (default) | Whisper base.en + Qwen2.5 3B | 2.2 GB | **1.0–3.3 s** (typically ~1.3 s) | 97.9% | good, honest about skills you don't have |
| Accurate | Whisper small.en + Qwen2.5 3B | 2.6 GB | 2.7–4.8 s (typically ~3 s) | 100% | same as Fast |
| Fastest | Whisper base.en + Qwen2.5 1.5B | 1.2 GB | 0.9–1.9 s | 97.9% | weaker: once claimed a skill not in the CV |
| Best (GPU) | Whisper small.en + Qwen2.5 7B | 5.2 GB | slow on CPU (~2.5× the 3B); use a GPU build | 100% | most relevant DEEP points, but also embellishes |

\* Time from when the interviewer stops talking until the first word shows, including the 0.7 s used to decide they have finished.

## 2. Before the call (2 minutes)

1. Click **⚙ Setup (CV & JD)**. Paste your CV or load a `.txt`, `.md` or `.docx` file, then paste the job description. In **Extra notes** add your name, notice period, salary range, or anything you want stressed.
2. Under **Audio output**, pick the headphones or speakers that Meet or Teams plays through. The default device is fine in most cases.
3. Click **Save & Warmup Cache**. This loads both models and pre-computes your CV + JD once, so each answer starts in well under a second instead of re-reading the CV every time.
4. Leave **Invisible** on. Start a test screen share in Meet or Teams and check that the overlay doesn't appear for viewers. The footer should say `● hidden from screen share`.
5. Optional, once per computer: **Setup → About → Run system check**. In about a minute it checks Windows, CPU and memory, both model files, your speakers and microphone, transcribes a recorded question, writes an answer from a sample CV, and tests the saved warm cache and settings encryption. Each line shows ✔, ⚠ or ✖ with what to fix. Copy the results with the copy button if you need support.

The same check runs on GitHub's Windows machines on every build (`HelaO2WhisperCue.exe --selftest report.md`), with the real Fast models. The report is on each run's summary page.

## 3. During the call

- Click **● Start Listening** or press `Ctrl+Shift+L`.
- When the interviewer finishes a question (a 0.7 s pause), both cards start streaming.
- **If the question sounds unfinished**, for example "Tell me about a time when you…", the status shows **WAITING** and the app waits up to 1.5 s more for the rest instead of answering half a question. If the interviewer continues, both parts are answered as one question. If *you* start speaking, the question was clearly finished, so it's answered at once.
- **⚡ Trigger Now** (`Ctrl+Shift+Space`) answers straight away, including a question that is waiting. If nothing is buffered, it re-answers the last question.
- If the interviewer keeps talking while an answer is streaming, the new speech is merged into the question and the answer updates. The old answer stays on screen until the new one starts.
- **Smart filter** skips small talk ("okay, great", "mm-hm") so it doesn't replace the answer you are reading. A statement just before a question ("We use Kafka heavily here.") is kept and answered together with the question.
- Type a question in the box under the transcript and press Enter to ask it silently.
- `Ctrl+Shift+H` hides or shows the overlay instantly.
- **Clear** resets the screen and the conversation history at the start of a new interview.

### "Me" vs "them"

The interviewer is what your speakers or headset **play**. You are your **microphone**. With **Detect my voice** on (the default), WhisperCue also watches your mic, but only for *when* you're speaking. Your voice is never recorded or transcribed. The **🎙 YOU** badge lights up while you talk. This lets it:

- **ignore your own voice** if it comes back through the call audio (an echo from the other side, or an app's side-tone);
- **ignore the interviewer's "mm-hm", "right", "OK, I see"** while you're answering, but still answer a real question if they interrupt you;
- **answer a waiting question immediately** when you start speaking;
- **not mistake the interviewer for you** on laptop speakers, where their voice also reaches your mic. That leak is much quieter than the call audio, so it isn't counted as you.

### While you answer, the answer stays

Once an answer is on screen, it stays there while you speak, **including your thinking pauses**. You count as "answering" from your first words after the answer appears until you've been quiet for 4 seconds (**Setup → Audio & Voice → I'm done answering after**, 1.5–10 s). While you're answering:

| The interviewer says | What happens |
|---|---|
| "Mm-hm", "Right, okay", "Makes sense" | Ignored. The question, the answer, and what 👍 / ↻ act on all stay. The status line shows what they said. |
| A long remark with no question in it ("That makes sense, we had a similar problem with our batch jobs…") | Ignored, and kept as context: if a question follows, both are answered together. |
| A real question ("And how did you monitor it?") | Answered. The new answer replaces the old one. |

Once you've been quiet for 4 seconds you're done, and normal rules apply again. For example, a long remark then counts as expecting a reply.

If a new question did replace the answer you were reading, the **◀ ▶** buttons on the QUICK card step back through earlier answers (shown as `2 / 5`). 👍 and ↻ then act on the answer you're looking at. The next question brings you back to the live answer.

### "Them only" mode

The interviewer is always taken from what your speakers or headset **play**. Your microphone is never transcribed in an interview. With **Them only** on (the switch next to Smart filter), the microphone is not opened at all.

| | Them only **off** (default) | Them only **on** |
|---|---|---|
| What is transcribed | Only the interviewer (speaker output) | Only the interviewer (speaker output) |
| Microphone | Opened only to know *when* you speak (never recorded) | Not opened |
| Answer stays while you talk and pause | Yes, follows your actual speech | Yes, for 45 s after each answer, only a clear question replaces it |
| Your own voice coming back through the call is ignored | Yes | No (rare: Teams, Meet and Zoom don't play your own voice back to you) |
| A waiting question is answered as soon as you start speaking | Yes | No: after the extra wait instead |

Use **Them only** if another app has exclusive use of your mic, if you'd rather WhisperCue never touch the mic, or on a very noisy mic. Otherwise leave it off: knowing when you speak is what makes the other protections work.

Background noise (music, a fan, an echoey room) is measured continuously and the speech threshold rises above it, so the app doesn't get stuck thinking someone is still talking.

### Technical questions outside your CV

Interviewers often ask things your CV doesn't cover: "What is Kafka?", "How does garbage collection work?", "Reverse a linked list", "Design a URL shortener". WhisperCue sorts each technical question into one of four kinds and answers each its own way:

| They ask | Kind | How WhisperCue answers |
|---|---|---|
| "What is Kafka and how does it work?" · "Explain the CAP theorem" · "Difference between a process and a thread?" | **Concept** | Like a senior engineer: what it is, how it works, the key parts and functions, a trade-off, when to use it. General knowledge is fine here, but it **never says you used it** unless your CV does. |
| "How would you reverse a linked list?" · "Write a query for the second highest salary" | **Coding** | The approach in plain words with its time and space complexity, then the key lines of code, an edge case, and an alternative. |
| "How would you design a URL shortener?" | **System design** | The high-level design, then the components and data flow, the storage and scaling choices, and the main trade-off. |
| "Have you worked with Kafka?" · "Have you worked in a bank?" | **Skill check** | If your CV has it: yes, with where and how. If not: the answer **always starts** "I haven't used Kafka directly, but…" and goes on to your nearest real experience. The model is blocked from using the word "Kafka" after that opening, so it can't drift into claiming it. |

**Built-in expert answers.** The **Tech answers** tab holds 46 expert-written answers to the questions interviewers ask most, covering databases, concurrency, APIs and security, architecture and cloud, .NET, data structures, coding and system design. They're used in two ways:

- A plain textbook question ("What is a deadlock?") is answered **instantly** from the library, marked 📘. Press ↻ for a version in your own words that links it to your CV.
- Any other question on one of those topics ("What is Kafka and how have you used it?", "Compare Docker and Kubernetes") goes to the model with the library's key facts as background, so even the small Fast model explains it correctly.

You can browse and search the answers, preview one on the cards (**Show on cards**), or copy it into **Prep** to edit it in your own words. Turn the library off in the same tab if you prefer generated answers only.

When an answer explains something your CV doesn't have, the card shows a reminder: `ℹ Kafka isn't in your CV: explain it, but don't say you've used it.` If an answer ever claims it in the first person ("I used Kafka at…"), the orange `⚠ Not in your CV` warning appears instead.

Example answers from the library:

> **Q: What is a deadlock and how do you prevent it?**
> **QUICK:** A deadlock is when two or more threads or transactions each hold a resource and wait for one the other holds, so none of them can ever continue. The main ways to prevent it are to always take locks in the same order, keep locks and transactions short, and use timeouts so nothing waits forever.
> **DEEP:**
> • It needs four conditions together: mutual exclusion, hold and wait, no preemption and a circular wait; breaking any one of them prevents it.
> • In a database, touch tables in a consistent order and keep transactions short; the engine kills one transaction as the victim, so that one should be retried.
> • In .NET code, avoid nested locks, use Monitor.TryEnter with a timeout, and never block on async code with .Result or .Wait().

> **Q: How would you reverse a linked list?**
> **QUICK:** I'd reverse it in place, iteratively, with three pointers: previous, current and next. Walk the list once, and for each node save its next node, point it back to previous, then move both forward; at the end, previous is the new head. That's O(n) time and O(1) extra space.
> **DEEP:**
> • Code: `prev = null; cur = head; while (cur != null) { next = cur.Next; cur.Next = prev; prev = cur; cur = next; } return prev;`
> • Edge cases: an empty list or a single node simply returns the head unchanged.
> • A recursive version is shorter but uses O(n) stack space, so it can overflow on a very long list.

> **Q: How would you design a URL shortener?**
> **QUICK:** I'd have a write API that stores each long URL under a short unique code, and a read path that looks up the code and returns a 301 or 302 redirect. Reads far outnumber writes, so the design centres on a fast key-value lookup with heavy caching.
> **DEEP:**
> • Codes: base62-encode a unique ID from a sequence or a range allocator; seven characters give about 3.5 trillion codes.
> • Storage: a table or key-value store keyed by code, with Redis in front for popular links and a CDN at the edge.
> • Extras: expiry dates, custom aliases, rate limiting against abuse, and click analytics sent asynchronously through a queue.

**Measured** with a real software engineer's CV, a job description, the Fast model (Qwen2.5 3B) on a 4-core CPU, and 10 technical questions outside the CV:

| | Before | After |
|---|---|---|
| Answers that invented experience ("I used PL/SQL at…", "used the Banker's algorithm at…", "yes, I have experience with Kafka") | 5 of 10 | 1 of 15 in the first new run (a bank answer said "working with financial data"); after blocking close words, **0 of 6** in the final skill-check run |
| Concept questions actually explained (Kafka, Kubernetes, CAP, GC…) | 6 of 8 | **all** |
| DEEP bullets on a concept question | unrelated CV lines | how it works, key functions, trade-off |
| "Have you worked with Kafka / in a bank / with Oracle / Kubernetes?" | could start "Yes" | always "I haven't … directly, but" + real CV work; "Python?" (on the CV) is still "Yes" |
| Textbook question in the library | 2–6 s, sometimes wrong (Java GC "reference counting", a broken SQL query) | **instant** and expert-written |
| First word, other technical questions | 2–6 s | 2–4 s; 5–6 s when library background is added (↻ or mixed questions) |
| First word, skill check | 2–3 s | the honest opening appears **instantly**; the rest from ~4.5–6 s |

On a GPU build all these times drop well below a second.

## Settings (Setup drawer)

| Setting | Default | Notes |
|---|---|---|
| Silence threshold | 0.015 | Raise it if background noise keeps the voice detector "talking". Watch the level meter. |
| Pause trigger | 700 ms | How long a silence ends the question. Transcription already starts at 300 ms, and if the speaker carries on, the two parts are merged into one question. |
| Min speech | 900 ms | Shorter utterances are ignored. |
| Max tokens | 280 | Upper limit on answer length. |
| Temperature | 0.20 | Lower gives answers that stick closer to the CV. In testing, 0.4 sometimes invented details. |
| History turns | 1 | The previous Q&A, included only when the question is a follow-up ("can you go deeper on that?"). |
| CPU threads | cores ÷ 2 | Shared by Whisper and the LLM. |
| GPU layers | 0 (99 in GPU builds) | How much of the model runs on the GPU. |
| Context size | 4096 | Raise to 8192 for very long CVs or JDs (uses ~300 MB more RAM). |
| Live partial transcript | on | Shows words while the interviewer is still talking. Turn it off on slow CPUs. |
| Detect my voice | on | Watches your mic to tell you apart from the interviewer (voice activity only; nothing recorded). |
| Mic sensitivity | 0.020 | Lower it if the 🎙 YOU badge doesn't light when you speak; raise it if it lights from background noise. |
| Wait when unfinished / Extra wait | on / 1500 ms | How long to wait for the rest of a question that sounds cut off. |
| I'm done answering after | 4000 ms | While you're answering, including pauses shorter than this, only a clear new question replaces the answer. |
| Them only | off | Never open the microphone. Only the interviewer is ever transcribed in either mode. |
| Hide from taskbar & Alt+Tab | off | Makes the overlay a tool window. |

Settings, including your CV and JD, are saved locally to `%LocalAppData%\HelaO2WhisperCue\settings.json`. Unexpected errors are logged to `error.log` in the same folder.

## Speed and accuracy (measured)

The test was a 151-second simulated interview with 9 interviewer lines (synthetic voice, light background noise, 48 kHz stereo like Windows loopback). It ran through the app's real audio, voice detection, Whisper and LLM code, CPU only, on a 4-vCPU cloud machine. The profile table above has the speed results for each model pair. Results for the **Accurate** profile:

| Measure | Result |
|---|---|
| Transcription word accuracy | **100%** (every question word-perfect, including *CI/CD*, *Kafka* and *microservices*) |
| Small talk ("Okay, great.") | ignored, so the answer on screen was not replaced |
| "Have you used Kafka?" (not in the CV) | answered honestly: "I haven't used Kafka in production, but…" |
| Follow-up "Can you go deeper on that?" | answered with the right context (Redis caching at Acme) |
| Numbers or companies not in the CV | none in the final runs. The 3B model can still add a plausible-sounding detail that isn't in your CV, usually in the third DEEP bullet (for example "ARM templates"), so skim DEEP before quoting it. QUICK answers were reliable. |

How the delay was reduced (first word was 3.6–6.9 s in the first version):

- **Early transcription.** Whisper starts at 300 ms of silence. If the pause is confirmed at 700 ms, that result is used; if the speaker carries on, it is discarded.
- **Short Whisper window.** Utterances under 15 s use a 768-frame audio context instead of 30 s, which halves transcription time with no accuracy loss.
- **Whisper gets the CPU.** While a question is transcribed, a previous answer that is still streaming is paused, and live previews run on their own Whisper instance so they never hold up the final transcript.
- **Cached CV + JD.** The instructions, CV and JD are processed once at warm-up. Each question only processes the question itself, plus the previous answer for follow-ups.

To go faster still: use the **Fast** profile, then a **GPU build**, which speeds up both Whisper and the LLM several times over.

Honesty safeguards (added after testing with a real 2,900-token CV and a bank job description, where the 3B model at first claimed banking, Oracle and Java experience the CV didn't have):

- The job description is treated as *the employer's needs, not your experience*. It only decides which CV facts to highlight.
- When a question asks about something your CV doesn't have (for example "Have you worked with Oracle?", "Any banking experience?"), a note is added next to that question telling the model to say so honestly first. With the fix, all such questions were answered honestly ("I haven't worked with Oracle databases in production, but I have extensive experience with MS SQL Server…").
- **"⚠ Not in your CV" warning.** If an answer still mentions a technology or industry your CV doesn't contain (for example "unit testing", "Selenium"), a warning appears under the answer, so you don't repeat a claim that isn't true. Honest mentions ("I haven't used Oracle…") are not flagged.
- After **Save & Warmup**, the status line lists what the job asks for that your CV doesn't show, so you can prepare honest answers.
- Repeated lines in the CV are removed before it's given to the model.

Limits: with a long CV, the 3B model sometimes credits a project to the wrong employer. The 7B (**Best**) profile does better but is about 3× slower on CPU. Shorter, non-repetitive CVs give better answers with any model. Use **Extra notes** to list the 3–5 stories you most want mentioned.

Accuracy features:

- **Whisper vocabulary prompt.** Technical terms from your CV and JD are passed to Whisper so it spells them correctly.
- **Grounding rules.** The model must use only CV facts, keep each fact with the right employer, say honestly when a skill isn't in the CV, and stop after three DEEP bullets. Temperature 0.2 keeps it factual.
- **Today's date** is in the prompt, so "2021 – present" becomes the right number of years.

## Which meeting apps work?

**All of them.** WhisperCue doesn't plug into or inject anything into Zoom, Google Meet, Teams or any other app. It records what your **speakers or headphones are playing** (Windows WASAPI loopback), the same way a screen recorder captures sound. Anything you can hear works: Zoom, Google Meet in any browser, Microsoft Teams (new and classic), Webex, Slack huddles, Discord, Skype, WhatsApp desktop, even a YouTube mock interview.

- **Only the other people are captured.** Your microphone isn't recorded, so your own answers don't trigger new ones.
- **Teams and a browser meeting at the same time.** The default audio setting, **All output devices**, listens to every speaker and headset in parallel, each with its own voice detector. This matters because Microsoft Teams usually plays through Windows' *communications* device (often a headset) while Google Meet or Zoom in Chrome or Edge plays through the *default* device (often the speakers). A question on any of them is transcribed and answered, and the transcript shows which device it came from (for example `INTERVIEWER · Headset`). If the same audio plays on two devices, it is answered once.
- **Devices that change mid-call** are handled. Plug in headphones, a Bluetooth headset switches to hands-free, or a device is added or removed, and WhisperCue reconnects automatically.
- **Not supported:** calls on your phone, and setups where call audio never reaches a Windows output device.

Tested turn-taking with real audio: a simulated interview with the interviewer on the call audio and "you" on a microphone. It covered a question with a 1.6 s pause in the middle (answered once, as a whole, 1.1 s after it ended), your answer echoing back through the call audio (ignored), the interviewer's voice leaking into your mic from the speakers (not mistaken for you), "OK, I see" while you talk (ignored), a statement followed by a question (answered together), and the interviewer interrupting you with a question (answered). The same decisions were checked again in unit tests with exact timings.

Tested: two simulated meetings playing on two devices at once. *Teams* on a 48 kHz float headset and *Google Meet in Chrome* on 44.1 kHz 16-bit speakers, with a Meet notification chime overlapping a Teams question. Every question was picked up from the right device, a mid-sentence pause was merged into one question, and small talk was ignored.

**Hiding from screen share** uses the Windows `WDA_EXCLUDEFROMCAPTURE` flag. Windows applies it to screen capture by Zoom, Teams, Google Meet (Chrome and Edge), OBS, the Snipping Tool and screenshot tools, so viewers see your desktop without the overlay. Always confirm with a test share before an interview. It cannot hide the window from a camera pointed at your screen, or from remote-control or proctoring software that reads the screen another way.

### Memory and cache (Setup → Models & Answers → Memory & cache)

Three things are cached, and each lives where it works best:

| What | Where | Default | Why |
|---|---|---|---|
| Model weights (~2 GB) | memory-mapped from disk into RAM; optionally **locked in RAM** | mapped, not locked | Fast start and shared with the OS file cache. Locking stops Windows from paging the model out mid-call (needs enough free RAM). |
| The warmed CV + job (KV cache) | **RAM** on CPU builds, **graphics-card memory** on GPU builds | **Q8_0** precision | Read for every answer, so it must be in fast memory. |
| The same warmed cache, between runs | a file in `%LocalAppData%\HelaO2WhisperCue\cache` | **on** | Next start restores it in ~0.1 s instead of re-processing the CV. |

Measured with a real 2,600-token CV and Qwen2.5 3B (4-vCPU CPU, 4096-token context):

| Cache precision | Cache memory | Saved file | Warm-up | First word | Speed | Answers |
|---|---|---|---|---|---|---|
| F16 | 144 MB | 91 MB | 53 s | 4.1 s | 7.5 tok/s | reference |
| **Q8_0 (default)** | **77 MB** | **48 MB** | 56 s | **4.1 s** | **8.8 tok/s** | practically identical to F16 |
| Q4_0 | 41 MB | 25 MB | 79 s | 6.3 s | 8.5 tok/s | less reliable (dropped an honest "Not directly") |
| **Restart with saved cache** | | | **0.1 s** | | | same answers |

Each CV + job version gets its own cache file, named by a hash of the model, the settings and the text. Editing the CV simply builds a new one, and the last 4 are kept. The saved cache is derived from your CV: it stays in your Windows profile, and **Clear saved cache** deletes it.

### GPU acceleration (optional, much faster)

Download the Vulkan or CUDA zip from Releases, or build with `dotnet build -c Release -p:Gpu=Vulkan` (any NVIDIA, AMD or Intel GPU) or `-p:Gpu=Cuda` (NVIDIA). GPU builds run both Whisper and the LLM on the GPU, default **GPU layers** to 99, and fall back to the CPU if no GPU is found. With a GPU, the **Best** profile (Qwen2.5 7B) becomes practical.

## Limits on "invisible" mode

- Drop-down lists and file dialogs open as separate windows and **are** visible while open. Set everything up before you share your screen.
- It can't hide anything from a camera pointed at your screen, or from remote-control or proctoring software that reads the screen in other ways.

## Project layout

```
HelaO2WhisperCue/
  HelaO2WhisperCue.csproj         .NET 8 WPF, x64, NuGet packages, copies Models\*.bin|*.gguf
  App.xaml(.cs)                   dark HUD theme, startup, crash logging
  MainWindow.xaml(.cs)            overlay UI, drag/resize, layout switch, hotkeys, stealth wiring
  Native/WindowStealthHelper.cs   SetWindowDisplayAffinity, WS_EX_TOOLWINDOW, RegisterHotKey
  Models/AppSettings.cs           settings.json persistence
  Models/ConversationTurn.cs      Q&A history for follow-up questions
  Models/ModelProfile.cs          Fast / Accurate / Fastest / Best model pairs
  Models/JobProfile.cs            per-job profile: CV, job description, stories, prepared answers
  Services/CvKnowledge.cs         CV fact cards, relevant-card retrieval, bullet sources, story matching
  Services/QuestionClassifier.cs  question types and answer-shape hints
  Services/SecureStore.cs         DPAPI encryption of settings
  ViewModels/MainViewModel.*.cs   Content (profiles, stories, ratings), Prep, Practice, Ui (About, diagnostics), Demo
  Assets/                         HelaO2 logo, mark and app icon
  Services/AudioCaptureService.cs WASAPI loopback, downmix and resample to 16 kHz, voice detection with 250 ms pre-roll and adaptive noise floor
  Services/AudioCaptureHub.cs     one capture per output device (Teams headset + browser speakers at once)
  Services/MicActivityMonitor.cs  when the user speaks (mic voice activity only), ignoring speaker leakage
  Services/TurnTracker.cs         turn-taking: unfinished questions, continuations, echoes, interjections, context
  Services/SkillGapFinder.cs      job requirements missing from the CV; "Not in your CV" warnings
  Services/WhisperTranscriptionService.cs   Whisper.net, cleanup, vocabulary prompt
  Services/LocalLlmService.cs     LLamaSharp, cached CV+JD prefix, streamed sampling
  Services/DualResponseParser.cs  splits the [QUICK]/[DEEP] stream
  Services/PromptBuilder.cs       system prompt (CV + JD + rules + output format)
  Services/DocumentTextLoader.cs  .txt / .md / .docx import
  ViewModels/MainViewModel.cs     MVVM state, commands, pipeline orchestration
scripts/download-models.ps1       downloads a model profile (GitHub release first, Hugging Face fallback), checks SHA-256
.github/workflows/windows-build.yml   builds zips + installers (CPU, Vulkan, CUDA) on Windows, renders real screenshots, publishes releases
installer/WhisperCue.iss          Inno Setup installer script
demo/whispercue-demo.mp4          replay of a real end-to-end test run
```

## Model licenses

The model files in the `models-v1` release are redistributed unmodified. The Qwen2.5 **3B** model is under the Qwen Research License (**non-commercial use only**). Qwen2.5 1.5B and 7B are Apache-2.0. The Whisper models are MIT. See [MODEL-LICENSES.md](MODEL-LICENSES.md).

## A note on use

Many companies don't allow live assistance during interviews or assessments. Check the rules for your situation. The app also works as a meeting and prep tool: practise with mock interview recordings, or use it in team meetings to recall project details from your own CV.

## Support and custom development

WhisperCue is made by **HelaO2**.

- 🌐 Website: [helao2.com](https://helao2.com/)
- ✉️ Support: [support@helao2.com](mailto:support@helao2.com). In the app, **Setup → About → Copy diagnostics** puts the useful details (never your CV) on the clipboard for your email.
- 🛠 Custom versions, AI assistants for your business, and web, desktop or mobile apps: email [support@helao2.com](mailto:support@helao2.com) with "Custom development" in the subject.

© HelaO2. All rights reserved.
