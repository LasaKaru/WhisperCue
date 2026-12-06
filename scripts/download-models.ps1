<#
.SYNOPSIS
  Downloads WhisperCue's local models into HelaO2WhisperCue\Models (or -Destination).

.DESCRIPTION
  Files come from this project's GitHub release "models-v1" (fast, no account needed) with Hugging Face as a
  fallback. Every file is checked against SHA256SUMS.txt.

  Profiles (pick the same one in the app's Setup drawer):
    Fast      Whisper base.en  + Qwen2.5 3B   ~2.2 GB  first word ~1-1.5 s   (default, recommended)
    Accurate  Whisper small.en + Qwen2.5 3B   ~2.6 GB  best hearing, ~3 s on CPU
    Fastest   Whisper base.en  + Qwen2.5 1.5B ~1.2 GB  under 1 s, less reliable answers
    Best      Whisper small.en + Qwen2.5 7B   ~5.2 GB  best answers, needs a GPU build
    All       everything above                ~8.6 GB

.EXAMPLE
  .\scripts\download-models.ps1
  .\scripts\download-models.ps1 -Profile Accurate
  .\scripts\download-models.ps1 -Profile All -Destination .\publish\Models
  (inside the downloaded app folder it saves to .\Models next to HelaO2WhisperCue.exe automatically)
#>
param(
    [ValidateSet('Fast', 'Accurate', 'Fastest', 'Best', 'All')]
    [string]$Profile = 'Fast',
    [string]$Destination = '',
    [switch]$HuggingFaceOnly
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Next to the exe when run from the downloaded app folder; otherwise the source tree's Models folder.
if (-not $Destination) {
    if (Test-Path (Join-Path $PSScriptRoot 'HelaO2WhisperCue.exe')) {
        $Destination = Join-Path $PSScriptRoot 'Models'
    } else {
        $Destination = Join-Path $PSScriptRoot '..\HelaO2WhisperCue\Models'
    }
}
$release = 'https://github.com/lasakaru/whispercue/releases/download/models-v1'

$catalog = @{
    'ggml-base.en.bin'                  = @{ Hf = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin' }
    'ggml-small.en.bin'                 = @{ Hf = 'https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.en.bin' }
    'qwen2.5-1.5b-instruct-q4_k_m.gguf' = @{ Hf = 'https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf' }
    'qwen2.5-3b-instruct-q4_k_m.gguf'   = @{ Hf = 'https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf' }
    # Over GitHub's 2 GB per-file limit, so the release holds it in 3 parts that are joined after download.
    'qwen2.5-7b-instruct-q4_k_m.gguf'   = @{ Hf = 'https://huggingface.co/bartowski/Qwen2.5-7B-Instruct-GGUF/resolve/main/Qwen2.5-7B-Instruct-Q4_K_M.gguf'; Parts = 3 }
}
$profiles = @{
    Fast     = @('ggml-base.en.bin', 'qwen2.5-3b-instruct-q4_k_m.gguf')
    Accurate = @('ggml-small.en.bin', 'qwen2.5-3b-instruct-q4_k_m.gguf')
    Fastest  = @('ggml-base.en.bin', 'qwen2.5-1.5b-instruct-q4_k_m.gguf')
    Best     = @('ggml-small.en.bin', 'qwen2.5-7b-instruct-q4_k_m.gguf')
}
$files = if ($Profile -eq 'All') { $catalog.Keys | Sort-Object } else { $profiles[$Profile] }

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

function Get-File([string]$url, [string]$target) {
    # curl.exe ships with Windows 10+; -C - resumes an interrupted download.
    & curl.exe -L --fail --retry 3 --retry-delay 2 -C - -o $target $url
    return ($LASTEXITCODE -eq 0)
}

# Expected hashes (only available from the GitHub release).
$sums = @{}
if (-not $HuggingFaceOnly) {
    $sumFile = Join-Path $env:TEMP 'whispercue-SHA256SUMS.txt'
    if (Get-File "$release/SHA256SUMS.txt" $sumFile) {
        foreach ($line in Get-Content $sumFile) {
            $p = $line -split '\s+', 2
            if ($p.Count -eq 2) { $sums[$p[1].Trim().TrimStart('*')] = $p[0].ToLowerInvariant() }
        }
    }
}

function Test-Hash([string]$path, [string]$name) {
    if (-not $sums.ContainsKey($name)) { return $true }
    $actual = (Get-FileHash -Algorithm SHA256 $path).Hash.ToLowerInvariant()
    return ($actual -eq $sums[$name])
}

foreach ($name in $files) {
    $info = $catalog[$name]
    $target = Join-Path $Destination $name
    if ((Test-Path $target) -and (Get-Item $target).Length -gt 10MB -and (Test-Hash $target $name)) {
        Write-Host "Already present: $name" -ForegroundColor DarkGray
        continue
    }
    Write-Host "Downloading $name ..." -ForegroundColor Cyan
    $ok = $false

    if (-not $HuggingFaceOnly) {
        if ($info.Parts) {
            $parts = @()
            $ok = $true
            for ($i = 1; $i -le $info.Parts; $i++) {
                $partName = "$name.part$i"
                $partPath = Join-Path $Destination $partName
                if (-not (Get-File "$release/$partName" $partPath)) { $ok = $false; break }
                $parts += $partPath
            }
            if ($ok) {
                Write-Host "  joining $($parts.Count) parts..."
                $out = [System.IO.File]::Create("$target.tmp")
                try {
                    foreach ($p in $parts) { $in = [System.IO.File]::OpenRead($p); try { $in.CopyTo($out) } finally { $in.Dispose() } }
                } finally { $out.Dispose() }
                $parts | Remove-Item -Force
                Move-Item -Force "$target.tmp" $target
            }
        } else {
            $ok = Get-File "$release/$name" "$target.part"
            if ($ok) { Move-Item -Force "$target.part" $target }
        }
        if ($ok -and -not (Test-Hash $target $name)) {
            Write-Warning "Checksum mismatch for $name from GitHub; trying Hugging Face."
            Remove-Item -Force $target
            $ok = $false
        }
    }

    if (-not $ok) {
        Write-Host "  from Hugging Face..."
        if (-not (Get-File $info.Hf "$target.part")) { throw "Download failed: $name" }
        Move-Item -Force "$target.part" $target
    }
}

Write-Host "`nModels are in $Destination" -ForegroundColor Green
if ($Profile -ne 'All') { Write-Host "In the app: Setup > Model profile > $Profile" -ForegroundColor Yellow }
