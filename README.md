# HelaO2 WhisperCue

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

## Requirements

- Windows 10 version 2004 or later, or Windows 11 (64-bit). Version 2004 is needed for *hide from screen share*.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- 8 GB RAM minimum (16 GB recommended) and a CPU with AVX2 (most CPUs from 2015 on)
- About 2.5 GB of disk space for the models

## 1. Build

```powershell
git clone <this repo>
cd WhisperCue
.\scripts\download-models.ps1          # ~2.4 GB: Whisper small.en + Qwen2.5-3B
#   or: .\scripts\download-models.ps1 -Light   (~1.2 GB, for 8 GB RAM / older CPUs)
dotnet build -c Release
.\HelaO2WhisperCue\bin\Release\net8.0-windows\HelaO2WhisperCue.exe
```

To get a folder you can copy to another PC:

```powershell
dotnet publish HelaO2WhisperCue -c Release -r win-x64 --self-contained true -o publish
```

## 2. Before the call (2 minutes)

1. Click **⚙ Setup (CV & JD)**. Paste your CV or load a `.txt`, `.md` or `.docx` file, then paste the job description. In **Extra notes** add your name, notice period, salary range, or anything you want stressed.
2. Under **Audio output**, pick the headphones or speakers that Meet or Teams plays through. The default device is fine in most cases.
3. Click **Save & Warmup Cache**. This loads both models and pre-computes your CV + JD once, so each answer starts in well under a second instead of re-reading the CV every time.
4. Leave **Invisible** on. Start a test screen share in Meet or Teams and check that the overlay doesn't appear for viewers. The footer should say `● hidden from screen share`.

## 3. During the call

- Click **● Start Listening** or press `Ctrl+Shift+L`.
- When the interviewer finishes a question and pauses (1.2 s by default), both cards start streaming.
- **⚡ Trigger Now** (`Ctrl+Shift+Space`) answers straight away, without waiting for the pause. If nothing is buffered, it re-answers the last question.
- If the interviewer keeps talking while an answer is streaming, the new speech is merged into the question and the answer restarts.
- **Smart filter** skips small talk ("okay, great", "mm-hm") so it doesn't replace the answer you are reading. Trigger Now always answers.
- Type a question in the box under the transcript and press Enter to ask it silently.
- `Ctrl+Shift+H` hides or shows the overlay instantly.
- **Clear** resets the screen and the conversation history at the start of a new interview.

Only the *other* side is captured (the loopback of your speakers), so your own voice from the microphone is never sent for an answer.

## Settings (Setup drawer)

| Setting | Default | Notes |
|---|---|---|
| Silence threshold | 0.015 | Raise it if background noise keeps the voice detector "talking". Watch the level meter. |
| Pause trigger | 1200 ms | Lower is faster but may cut in when the speaker pauses mid-sentence. |
| Min speech | 900 ms | Shorter utterances are ignored. |
| Max tokens | 280 | Upper limit on answer length. |
| Temperature | 0.20 | Lower gives answers that stick closer to the CV. In testing, 0.4 sometimes invented details. |
| History turns | 1 | The previous Q&A, included only when the question is a follow-up ("can you go deeper on that?"). |
| CPU threads | cores ÷ 2 | Shared by Whisper and the LLM. |
| GPU layers | 0 | See **GPU acceleration**. |
| Context size | 4096 | Raise to 8192 for very long CVs or JDs (uses ~300 MB more RAM). |
| Live partial transcript | on | Shows words while the interviewer is still talking. Turn it off on slow CPUs. |
| Hide from taskbar & Alt+Tab | off | Makes the overlay a tool window. |

Settings, including your CV and JD, are saved locally to `%LocalAppData%\HelaO2WhisperCue\settings.json`. Unexpected errors are logged to `error.log` in the same folder.

## Speed and accuracy (measured)

End-to-end test: a 151-second simulated interview, 9 interviewer lines (synthetic voice, light background noise, 48 kHz stereo like Windows loopback). It ran through the app's real audio pipeline, voice detection, Whisper and LLM code on a **4-vCPU cloud machine, CPU only**, with the default models (Whisper small.en + Qwen2.5-3B Q4_K_M):

| Measure | Result |
|---|---|
| Transcription word accuracy | **100%** (every question word-perfect, including *CI/CD*, *Kafka*, *microservices*) |
| Small talk ("Okay, great.") | ignored, so the answer on screen was not replaced |
| Speech → text | 2.3–4.2 s per question |
| First word on screen, after the interviewer stops talking | **3.6–6.9 s** (includes the 1.2 s pause wait) |
| Quick answer complete | 7.7–11 s |
| Generation speed | ~8.5 tokens/s |
| Numbers or companies not in the CV | none in the final run |
| "Have you used Kafka?" (not in the CV) | answered honestly: "I haven't used Kafka in production, but…" |

A typical 8-core laptop is roughly 2× faster than this test machine, and a GPU (below) much faster again. If it feels slow, use the `-Light` models or enable the GPU.

**Accuracy notes.** With the 3B model, the QUICK answers were reliably accurate. The DEEP bullets are always real CV facts, but on some questions they cite a loosely related CV line instead of the best one. A 7B model fixes most of this if your PC can run it (see *GPU acceleration*).

What the app does to keep latency and accuracy good:

- **KV-cache prefix reuse.** The instructions, CV and JD are decoded once. For each new question only the question itself is processed.
- **Short Whisper window.** Utterances under 15 s use a 768-frame audio context instead of 30 s, which halved transcription time with no accuracy loss in testing.
- **Single-pass dual answer.** One generation produces `[QUICK]` first, then `[DEEP]`. The quick card fills first, and generation stops after the third bullet.
- **Whisper vocabulary prompt.** Technical terms from your CV and JD (for example *Kubernetes*, *C#*, *.NET*, *PostgreSQL*) are passed to Whisper so it spells them correctly.
- **Grounding rules.** The model must use only CV facts, keep each fact with the company it belongs to, and say honestly when a skill isn't in the CV.
- **Follow-ups.** If a new question arrives while an answer is still streaming, what was already shown is kept as context, so "can you go deeper on that?" works.

### GPU acceleration (optional, faster)

1. In `HelaO2WhisperCue.csproj`, uncomment the `LLamaSharp.Backend.Vulkan` line. It works on NVIDIA, AMD and Intel GPUs.
2. Rebuild, then set **GPU layers** to `99` in Setup and click **Save & Warmup**.

You can also use a bigger or better model: any instruct GGUF with a chat template works, for example Qwen2.5-7B-Instruct Q4_K_M or Llama-3.1-8B-Instruct. Point **LLM model** at the file.

## Limits on "invisible" mode

- It uses `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`, which Windows applies to screenshots, recordings and screen sharing in Teams, Meet (Chrome and Edge), Zoom and OBS. Always check it with a test share first.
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
  Services/AudioCaptureService.cs WASAPI loopback, downmix and resample to 16 kHz, voice detection with 250 ms pre-roll
  Services/WhisperTranscriptionService.cs   Whisper.net, cleanup, vocabulary prompt
  Services/LocalLlmService.cs     LLamaSharp, cached CV+JD prefix, streamed sampling
  Services/DualResponseParser.cs  splits the [QUICK]/[DEEP] stream
  Services/PromptBuilder.cs       system prompt (CV + JD + rules + output format)
  Services/DocumentTextLoader.cs  .txt / .md / .docx import
  ViewModels/MainViewModel.cs     MVVM state, commands, pipeline orchestration
scripts/download-models.ps1
```

## A note on use

Many companies don't allow live assistance during interviews or assessments. Check the rules for your situation. The app also works as a meeting and prep tool: practise with mock interview recordings, or use it in team meetings to recall project details from your own CV.
