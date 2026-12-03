param([Parameter(Mandatory = $true)]$Ctx)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$tmp = New-E2ETempDir -Prefix 'e2e08'
$distDir = Join-Path $tmp 'dist-8'
$distZip = Join-Path $distDir $Ctx.DistZipName

try {
    $res = Invoke-PsScriptFile -ScriptPath $Ctx.PackageScript -WorkingDirectory $Ctx.RepoRoot -ScriptArgs @('-Configuration', 'Release', '-OutputDir', $distDir)
    Assert-Equal 0 $res.ExitCode "E2E-08 package.ps1 should exit 0. Output:`n$($res.Combined)"
    Assert-Contains $res.StdOut '=== Running unit tests ===' "E2E-08 package.ps1 ran unit tests"
    Assert-Contains $res.StdOut "=== Building $($Ctx.ModId) v$($Ctx.ModVersion) (Release) ===" "E2E-08 package.ps1 built Release mod"
    Assert-Contains $res.StdOut '=== Package created ===' "E2E-08 package.ps1 banner"
    Assert-True (Test-Path -LiteralPath $distZip -PathType Leaf) "E2E-08 isolated dist ZIP missing"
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
    # R7-L4: Packaged Release DLL must not leak absolute builder checkout path in its CodeView PDB record!
    $dllAscii = [System.Text.Encoding]::ASCII.GetString($dllBytes)
    Assert-True ($dllAscii.IndexOf($Ctx.RepoRoot, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "Packaged DLL must not contain builder RepoRoot checkout path"
    Assert-True ($dllAscii.IndexOf('astral-party-plugin-dev', [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "Packaged DLL must not contain local dev directory name"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.dll')) (Get-FileSha256 $extDll) "Packaged DLL SHA-256 matches Release build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'MonsterPathPredictor.json')) (Get-FileSha256 $extManifest) "Packaged manifest SHA-256 matches build output"
    Assert-Equal (Get-FileSha256 (Join-Path $binDir 'config.json')) (Get-FileSha256 $extConfig) "Packaged config.json SHA-256 matches build output"

    $manifestObj = [System.IO.File]::ReadAllText($extManifest, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-Equal $Ctx.ModId $manifestObj.id "Manifest id"
    Assert-Equal $Ctx.ExpectedVersion ([string]$manifestObj.version) "Manifest version must equal ExpectedVersion"
    [xml]$csprojXml = Get-Content -LiteralPath (Join-Path $Ctx.RepoRoot 'src\MonsterPathPredictor\MonsterPathPredictor.csproj') -Raw -Encoding UTF8
    $csprojVersion = ([string]$csprojXml.Project.PropertyGroup.Version).Trim()
    Assert-Equal $Ctx.ExpectedVersion $csprojVersion "Csproj <Version> must equal ExpectedVersion"
    # R2-L2: Compare parsed AssemblyName.Version and exact ProductVersion (minus +gitsha metadata) against independent ExpectedVersion!
    $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($extDll).Version
    $expectedAsmVersion = [version]"$($Ctx.ExpectedVersion).0"
    Assert-Equal $expectedAsmVersion $asmVersion "Packaged DLL AssemblyVersion ($asmVersion) must equal $expectedAsmVersion"
    $dllFileVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($extDll)
    $productBase = ([string]$dllFileVer.ProductVersion -split '\+', 2)[0]
    Assert-Equal $Ctx.ExpectedVersion $productBase "Packaged DLL ProductVersion base ($productBase from '$($dllFileVer.ProductVersion)') must exactly equal $($Ctx.ExpectedVersion)"
    Assert-Equal $expectedAsmVersion ([version]"$($dllFileVer.FileMajorPart).$($dllFileVer.FileMinorPart).$($dllFileVer.FileBuildPart).$($dllFileVer.FilePrivatePart)") "Packaged DLL FileVersion must equal $expectedAsmVersion"
    # R3-M8: Verify the DLL's [ModManifest] attribute serialized via CesiumLoader.SDK.Manifests.SdkManifest matches the sidecar JSON and ExpectedVersion!
    $sdkDllPath = Join-Path $Ctx.RepoRoot 'refs\CesiumLoader.SDK.dll'
    Assert-True (Test-Path -LiteralPath $sdkDllPath -PathType Leaf) "CesiumLoader.SDK.dll missing for SDK manifest verification"
    $sdkAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($sdkDllPath))
    $extModAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($extDll))
    $modManifestAttrType = $sdkAsm.GetType('CesiumLoader.SDK.Manifests.ModManifestAttribute')
    $sdkManifestType = $sdkAsm.GetType('CesiumLoader.SDK.Manifests.SdkManifest')
    $modAttrs = $extModAsm.GetCustomAttributes($modManifestAttrType, $false)
    Assert-True ($null -ne $modAttrs -and $modAttrs.Length -eq 1) "Packaged DLL must carry exactly one [ModManifest] attribute"
    $sdkSerializedJson = [string]$sdkManifestType.GetMethod('Serialize').Invoke($null, [object[]]@($modAttrs[0], $Ctx.ModId))
    $sdkManifestObj = $sdkSerializedJson | ConvertFrom-Json
    Assert-Equal $Ctx.ExpectedVersion ([string]$sdkManifestObj.version) "SDK-serialized ModManifest version must equal ExpectedVersion"
    Assert-Equal ([string]$manifestObj.id) ([string]$sdkManifestObj.id) "SDK-serialized ModManifest id must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.name) ([string]$sdkManifestObj.name) "SDK-serialized ModManifest name must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.author) ([string]$sdkManifestObj.author) "SDK-serialized ModManifest author must match sidecar JSON"
    Assert-Equal ([string]$manifestObj.sdkVersion) ([string]$sdkManifestObj.sdkVersion) "SDK-serialized ModManifest sdkVersion must match sidecar JSON"
    Assert-Equal ([int]$manifestObj.permissions) ([int]$sdkManifestObj.permissions) "SDK-serialized ModManifest permissions must match sidecar JSON"
    $configObj = [System.IO.File]::ReadAllText($extConfig, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-True ($null -ne $configObj) "config.json parses as valid JSON"

    return "ZIP verified (v$($Ctx.ExpectedVersion)): 3 forward-slash entries, exact Assembly/File/Product/Manifest/Csproj versions, MZ DLL (0 builder path leaks), clean isolated dist/"
} finally {
    Remove-E2ETempDir -Path $tmp
}
