[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ProtocolDir,
    [Parameter(Mandatory = $true)]
    [string[]]$Maps,
    [string]$CorpusFile,
    [string]$CacheDir,
    [string]$JsonOut = "dist/replay-certification.json",
    [string]$MdOut = "dist/replay-certification.md",
    [ValidateRange(1, 64)]
    [int]$Concurrency = 24,
    [ValidateRange(0, [int]::MaxValue)]
    [int]$Limit = 0,
    [switch]$SaveCache,
    [switch]$Offline,
    [string]$CertifierExe
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Proj = Join-Path $RepoRoot "tools\ReplayCertifier\ReplayCertifier.csproj"

if ([string]::IsNullOrWhiteSpace($CertifierExe)) {
    Write-Host "=== Building ReplayCertifier (Release) ===" -ForegroundColor Cyan
    dotnet build $Proj -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "ReplayCertifier build failed." }
    $Exe = Join-Path $RepoRoot "tools\ReplayCertifier\bin\Release\net8.0\ReplayCertifier.exe"
} else {
    $Exe = [System.IO.Path]::GetFullPath($CertifierExe)
    if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) {
        throw "Specified -CertifierExe not found: $Exe"
    }
}

function Normalize-NativePathArg {
    param([string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return $Value }
    $trimmed = $Value.Trim()
    if ($trimmed -match '^[A-Za-z]:[\\/]+$') { return $trimmed.Substring(0, 2) + '\' }
    if ($trimmed -match '^[\\/]+$') { return $trimmed }
    return $trimmed.TrimEnd('\', '/')
}

$cliArgs = @("--protocol-dir", (Normalize-NativePathArg $ProtocolDir), "--concurrency", $Concurrency.ToString())
if (-not [string]::IsNullOrWhiteSpace($JsonOut)) { $cliArgs += @("--json-out", (Normalize-NativePathArg $JsonOut)) }
if (-not [string]::IsNullOrWhiteSpace($MdOut)) { $cliArgs += @("--md-out", (Normalize-NativePathArg $MdOut)) }
foreach ($entry in $Maps) {
    $literal = $entry.Trim()
    if (-not $literal) { continue }
    if (Test-Path -LiteralPath $literal -PathType Leaf) {
        $cliArgs += @("--maps", (Normalize-NativePathArg $literal))
    } else {
        foreach ($m in ($entry -split ',')) {
            $trimmed = $m.Trim()
            if ($trimmed) { $cliArgs += @("--maps", (Normalize-NativePathArg $trimmed)) }
        }
    }
}
if (-not [string]::IsNullOrWhiteSpace($CorpusFile)) { $cliArgs += @("--corpus", (Normalize-NativePathArg $CorpusFile)) }
if (-not [string]::IsNullOrWhiteSpace($CacheDir)) { $cliArgs += @("--cache-dir", (Normalize-NativePathArg $CacheDir)) }
if ($PSBoundParameters.ContainsKey('Limit') -or $Limit -gt 0) { $cliArgs += @("--limit", $Limit.ToString()) }
if ($SaveCache) { $cliArgs += "--save-cache" }
if ($Offline) { $cliArgs += "--offline" }

Write-Host "=== Running Automated Replay Certification ===" -ForegroundColor Cyan
& $Exe @cliArgs
exit $LASTEXITCODE
