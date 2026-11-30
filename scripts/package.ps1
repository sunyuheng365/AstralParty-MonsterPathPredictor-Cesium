[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputDir
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$modProj = Join-Path $root "src\MonsterPathPredictor\MonsterPathPredictor.csproj"
$testProj = Join-Path $root "tests\MonsterPathPredictor.Tests\MonsterPathPredictor.Tests.csproj"
$manifestPath = Join-Path $root "src\MonsterPathPredictor\MonsterPathPredictor.json"

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$modId = $manifest.id
$version = $manifest.version

Write-Host "=== Running unit tests ==="
dotnet test $testProj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

Write-Host "=== Building $modId v$version ($Configuration) ==="
dotnet build $modProj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Mod build failed." }

$binDir = Join-Path $root "src\MonsterPathPredictor\bin\$Configuration\netstandard2.0"
$distDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path $root "dist"
} else {
    [System.IO.Path]::GetFullPath($OutputDir)
}
[System.IO.Directory]::CreateDirectory($distDir) | Out-Null

$stageRoot = Join-Path $distDir ("stage-" + [Guid]::NewGuid().ToString("N").Substring(0, 12))
$stageModDir = Join-Path $stageRoot $modId
$zipPath = Join-Path $distDir "$modId-$version.zip"
$tmpZipPath = Join-Path $distDir ("$modId-$version.zip." + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".tmp")
$bakZipPath = Join-Path $distDir ("$modId-$version.zip." + [Guid]::NewGuid().ToString("N").Substring(0, 8) + ".bak")

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$publishSucceeded = $false
try {
    [System.IO.Directory]::CreateDirectory($stageModDir) | Out-Null

    $requiredFiles = @("$modId.dll", "$modId.json", "config.json")
    foreach ($rf in $requiredFiles) {
        $src = Join-Path $binDir $rf
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "Required package file missing: $src" }
        Copy-Item -LiteralPath $src -Destination (Join-Path $stageModDir $rf) -Force
    }

    # R8-L4: Deterministic ZIP packaging: sort entries ordinally and assign a fixed UTC timestamp
    # so identical payloads produce identical archive SHA-256 digests across checkouts and timestamps.
    $fixedZipTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    $archive = [System.IO.Compression.ZipFile]::Open($tmpZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $orderedFiles = [System.IO.FileInfo[]]@(Get-ChildItem -LiteralPath $stageModDir -File)
        [Array]::Sort($orderedFiles, [Comparison[System.IO.FileInfo]]{
            param($a, $b)
            [System.StringComparer]::Ordinal.Compare($a.Name, $b.Name)
        })
        foreach ($file in $orderedFiles) {
            $entryName = "$modId/$($file.Name)"
            $entry = $archive.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $fixedZipTime
            $srcStream = [System.IO.File]::OpenRead($file.FullName)
            try {
                $dstStream = $entry.Open()
                try { $srcStream.CopyTo($dstStream) } finally { $dstStream.Dispose() }
            } finally {
                $srcStream.Dispose()
            }
        }
    } finally {
        $archive.Dispose()
    }

    # Verify archive integrity and all 3 required entries before replacing final ZIP
    $verify = [System.IO.Compression.ZipFile]::OpenRead($tmpZipPath)
    try {
        $entryNames = $verify.Entries | ForEach-Object { $_.FullName }
        foreach ($rf in $requiredFiles) {
            $expected = "$modId/$rf"
            if ($entryNames -notcontains $expected) { throw "Package verification failed: missing $expected" }
        }
    } finally {
        $verify.Dispose()
    }

    # Atomic same-volume publish with documented Windows ReplaceFileW error-1177 recovery:
    # if Replace fails leaving $zipPath missing while $bakZipPath holds the prior release, restore $bakZipPath!
    try {
        if ([System.IO.File]::Exists($zipPath)) {
            [System.IO.File]::Replace($tmpZipPath, $zipPath, $bakZipPath, $true)
        } else {
            try {
                [System.IO.File]::Move($tmpZipPath, $zipPath)
            } catch [System.IO.IOException] {
                if ([System.IO.File]::Exists($zipPath)) {
                    [System.IO.File]::Replace($tmpZipPath, $zipPath, $bakZipPath, $true)
                } else {
                    throw
                }
            }
        }
        $publishSucceeded = $true
    } catch {
        if (-not [System.IO.File]::Exists($zipPath) -and [System.IO.File]::Exists($bakZipPath)) {
            try {
                [System.IO.File]::Move($bakZipPath, $zipPath)
            } catch {
                Write-Warning "Failed to restore backup archive '$bakZipPath' to '$zipPath'; preserving recovery files."
            }
        }
        throw
    }
} finally {
    $destPresent = [System.IO.File]::Exists($zipPath)
    # Never delete surviving backup or staged ZIP when final destination is missing (error-1177 recovery safety).
    if (($publishSucceeded -or $destPresent) -and (Test-Path -LiteralPath $tmpZipPath)) {
        Remove-Item -LiteralPath $tmpZipPath -Force -ErrorAction SilentlyContinue
    }
    if (($publishSucceeded -or $destPresent) -and (Test-Path -LiteralPath $bakZipPath)) {
        Remove-Item -LiteralPath $bakZipPath -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $stageRoot) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "=== Package created ==="
Write-Host $zipPath
Get-Item -LiteralPath $zipPath | Select-Object Name, Length
