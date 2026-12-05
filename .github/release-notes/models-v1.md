Local models for **HelaO2 WhisperCue**: unmodified copies, SHA-256 verified against the original Hugging Face files (see `SHA256SUMS.txt`).

The easy way: run `scripts/download-models.ps1` (or `download-models.ps1` inside the app zip). It picks the right files for a profile, checks the hashes, and joins the 7B parts.

| Profile | Files | Size |
|---|---|---|
| **Fast** (default) | `ggml-base.en.bin` + `qwen2.5-3b-instruct-q4_k_m.gguf` | 2.2 GB |
| Accurate | `ggml-small.en.bin` + `qwen2.5-3b-instruct-q4_k_m.gguf` | 2.6 GB |
| Fastest | `ggml-base.en.bin` + `qwen2.5-1.5b-instruct-q4_k_m.gguf` | 1.2 GB |
| Best (GPU) | `ggml-small.en.bin` + `qwen2.5-7b-instruct-q4_k_m.gguf.part1-3` | 5.2 GB |

The 7B model is split into 3 parts only because of GitHub's 2 GB per-file limit. To join them by hand on Windows:
`copy /b qwen2.5-7b-instruct-q4_k_m.gguf.part1+qwen2.5-7b-instruct-q4_k_m.gguf.part2+qwen2.5-7b-instruct-q4_k_m.gguf.part3 qwen2.5-7b-instruct-q4_k_m.gguf`

Put the files in the `Models` folder next to `HelaO2WhisperCue.exe`.

**Licenses:** Whisper models are MIT (OpenAI, converted by whisper.cpp). Qwen2.5 1.5B and 7B are Apache-2.0. **Qwen2.5 3B is under the Qwen Research License (non-commercial use only).** Qwen is licensed under the Qwen RESEARCH LICENSE AGREEMENT, Copyright (c) Alibaba Cloud. All Rights Reserved. See `NOTICE.txt`, `QWEN-RESEARCH-LICENSE.txt` and `APACHE-2.0-LICENSE.txt`.
