**HelaO2 WhisperCue**: offline real-time interview and meeting copilot for Windows 10/11 (x64).

Download **one** zip:

| Zip | For |
|---|---|
| `HelaO2WhisperCue-win-x64-Cpu.zip` | every PC |
| `HelaO2WhisperCue-win-x64-Vulkan.zip` | any NVIDIA / AMD / Intel GPU (much faster) |
| `HelaO2WhisperCue-win-x64-Cuda.zip` | NVIDIA GPUs with a current driver (fastest) |

1. Unzip it, right-click `download-models.ps1` and choose **Run with PowerShell**. This downloads the Fast profile (~2.2 GB) from the [`models-v1`](../models-v1) release into `Models`.
2. Run `HelaO2WhisperCue.exe`, open **Setup**, paste your CV and the job description, then click **Save & Warmup Cache**.
3. Do a test screen share to confirm the overlay is hidden, then click **Start Listening**.

Self-contained: no .NET install needed. Measured speed and accuracy are in the README.
