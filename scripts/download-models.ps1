<#
.SYNOPSIS
  Downloads the two local models WhisperCue needs into HelaO2WhisperCue\Models.

.EXAMPLE
  .\scripts\download-models.ps1          # Whisper small.en (466 MB) + Qwen2.5-3B Q4_K_M (1.93 GB)
  .\scripts\download-models.ps1 -Light   # Whisper base.en (142 MB) + Qwen2.5-1.5B Q4_K_M (1.1 GB) for 8 GB RAM / older CPUs
#>
param(
    [switch]$Light
)

$ErrorActionPreference = 'Stop'
$modelsDir = Join-Path $PSScriptRoot '..\HelaO2WhisperCue\Models'
New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null
$modelsDir = (Resolve-Path $modelsDir).Path

if ($Light) {
    $downloads = @(
        @{ Name = 'ggml-base.en.bin'; Url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin' },
        @{ Name = 'qwen2.5-1.5b-instruct-q4_k_m.gguf'; Url = 'https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf' }
    )
} else {
    $downloads = @(
        @{ Name = 'ggml-small.en.bin'; Url = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin' },
        @{ Name = 'qwen2.5-3b-instruct-q4_k_m.gguf'; Url = 'https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf' }
    )
}

foreach ($d in $downloads) {
    $target = Join-Path $modelsDir $d.Name
    if ((Test-Path $target) -and ((Get-Item $target).Length -gt 10MB)) {
        Write-Host "Already present: $($d.Name)" -ForegroundColor DarkGray
        continue
    }
    Write-Host "Downloading $($d.Name) ..." -ForegroundColor Cyan
    # curl.exe ships with Windows 10+ and resumes (-C -) if interrupted.
    & curl.exe -L --fail --retry 3 -C - -o "$target.part" $d.Url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $($d.Url)" }
    Move-Item -Force "$target.part" $target
}

Write-Host "`nModels are in $modelsDir" -ForegroundColor Green
if ($Light) {
    Write-Host "In the app's Setup drawer set:" -ForegroundColor Yellow
    Write-Host "  Whisper model: Models\ggml-base.en.bin"
    Write-Host "  LLM model:     Models\qwen2.5-1.5b-instruct-q4_k_m.gguf"
}
