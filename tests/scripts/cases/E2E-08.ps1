param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$tmp = New-E2ETempDir -Prefix 'e2e08'
$distDir = Join-Path $Ctx.RepoRoot 'dist'
$distZip = Join-Path $distDir 'MonsterPathPredictor-1.0.0.zip'
$zipBackup = Join-Path $tmp 'backup-dist.zip'
$hadDistZip = Test-Path -LiteralPath $distZip -PathType Leaf
if ($hadDistZip) { Copy-Item -LiteralPath $distZip -Destination $zipBackup -Force }

try {
    $res = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release')
    Assert-Equal 0 $res.ExitCode "E2E-08 package.ps1 should exit 0. Output:`n$($res.Combined)"
    Assert-Contains $res.StdOut '=== Running unit tests ===' "E2E-08 package.ps1 ran unit tests"
    Assert-Contains $res.StdOut '=== Building MonsterPathPredictor v1.0.0 (Release) ===' "E2E-08 package.ps1 built Release mod"
    Assert-Contains $res.StdOut '=== Package created ===' "E2E-08 package.ps1 banner"
    Assert-True (Test-Path -LiteralPath $distZip -PathType Leaf) "E2E-08 dist ZIP missing"
    Assert-NoMatchingFiles -Directory $distDir -Patterns @('stage-*', '*.tmp', '*.bak') -Message "E2E-08 no staging/temp leftovers in dist"

    $expectedEntries = @(
        'MonsterPathPredictor/MonsterPathPredictor.dll',
        'MonsterPathPredictor/MonsterPathPredictor.json',
        'MonsterPathPredictor/config.json'
    )
    $extractDir = Join-Path $tmp 'extracted'
    [System.IO.Directory]::CreateDirectory($extractDir) | Out-Null

    $zip = [System.IO.Compression.ZipFile]::OpenRead($distZip)
    try {
        $actualEntries = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object)
        Assert-Equal $expectedEntries.Count $actualEntries.Count "ZIP must contain exactly 3 entries (got: $($actualEntries -join ', '))"
        foreach ($en in $actualEntries) {
            Assert-True (-not $en.Contains('\')) "ZIP entry must use forward slashes only: $en"
        }
        foreach ($exp in $expectedEntries) {
            Assert-True ($actualEntries -contains $exp) "Missing expected ZIP entry: $exp"
            $entry = $zip.GetEntry($exp)
            Assert-True ($entry.Length -gt 0) "ZIP entry must be non-empty: $exp"
            $outPath = Join-Path $extractDir ($exp -replace '/', '\')
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $outPath)) | Out-Null
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $outPath, $true)
        }
    } finally {
        $zip.Dispose()
    }

    $binDir = Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\bin\Release\netstandard2.0'
    $extDll = Join-Path $extractDir 'MonsterPathPredictor\MonsterPathPredictor.dll'
    $extManifest = Join-Path $extractDir 'MonsterPathPredictor\MonsterPathPredictor.json'
    $extConfig = Join-Path $extractDir 'MonsterPathPredictor\config.json'

    $dllBytes = [System.IO.File]::ReadAllBytes($extDll)
    Assert-True ($dllBytes.Length -gt 1024 -and $dllBytes[0] -eq 0x4D -and $dllBytes[1] -eq 0x5A) "Packaged DLL must have valid PE (MZ) header"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.dll')) (Get-FileSha256 $extDll) "Packaged DLL SHA-256 matches Release build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.json')) (Get-FileSha256 $extManifest) "Packaged manifest SHA-256 matches build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'config.json')) (Get-FileSha256 $extConfig) "Packaged config.json SHA-256 matches build output"

    $manifestObj = [System.IO.File]::ReadAllText($extManifest, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-Equal 'MonsterPathPredictor' $manifestObj.id "Manifest id"
    Assert-Equal '1.0.0' $manifestObj.version "Manifest version"
    $configObj = [System.IO.File]::ReadAllText($extConfig, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-True ($null -ne $configObj) "config.json parses as valid JSON"

    return "ZIP verified: 3 forward-slash entries, MZ DLL & manifest/config SHA-256 match Release output, clean dist/"
} finally {
    if ($hadDistZip -and (Test-Path -LiteralPath $zipBackup -PathType Leaf)) {
        Copy-Item -LiteralPath $zipBackup -Destination $distZip -Force
    } elseif (-not $hadDistZip -and (Test-Path -LiteralPath $distZip)) {
        Remove-Item -LiteralPath $distZip -Force -ErrorAction SilentlyContinue
    }
    Remove-E2ETempDir -Path $tmp
}
