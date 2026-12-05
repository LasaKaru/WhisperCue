# Model licenses

The model files published in the [`models-v1` release](https://github.com/lasakaru/whispercue/releases/tag/models-v1) are unmodified copies of third-party models. The release also contains `NOTICE.txt`, `QWEN-RESEARCH-LICENSE.txt` and `APACHE-2.0-LICENSE.txt`.

| File | Source | License |
|---|---|---|
| `ggml-base.en.bin`, `ggml-small.en.bin` | [ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp), converted from OpenAI Whisper | MIT |
| `qwen2.5-1.5b-instruct-q4_k_m.gguf` | [Qwen/Qwen2.5-1.5B-Instruct-GGUF](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF) | Apache-2.0 |
| `qwen2.5-3b-instruct-q4_k_m.gguf` | [Qwen/Qwen2.5-3B-Instruct-GGUF](https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF) | **Qwen Research License: non-commercial use only** |
| `qwen2.5-7b-instruct-q4_k_m.gguf.part1-3` | [bartowski/Qwen2.5-7B-Instruct-GGUF](https://huggingface.co/bartowski/Qwen2.5-7B-Instruct-GGUF) | Apache-2.0 |

The 7B file is split into three parts only because GitHub releases allow at most 2 GB per file. `download-models.ps1` joins them byte for byte; to join them by hand, run `copy /b qwen2.5-7b-instruct-q4_k_m.gguf.part1+qwen2.5-7b-instruct-q4_k_m.gguf.part2+qwen2.5-7b-instruct-q4_k_m.gguf.part3 qwen2.5-7b-instruct-q4_k_m.gguf`.

Qwen is licensed under the Qwen RESEARCH LICENSE AGREEMENT, Copyright (c) Alibaba Cloud. All Rights Reserved.
