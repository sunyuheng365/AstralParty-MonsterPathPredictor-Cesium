[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ZipPath,
    [Parameter(Mandatory = $true)]
    [string]$ExpectedVersion,
    [Parameter(Mandatory = $true)]
    [string]$RefsDir,
    [string]$ExpectedModId = "MonsterPathPredictor",
    [string]$ExpectedSdkVersion = "3.8.3",
    [string]$CsprojPath,
    [string]$SourceManifestPath,
    [string[]]$ForbiddenPathSubstrings = @(),
    [string]$ExpectedCommitSha
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-GateTrue {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw "RELEASE GATE FAILED: $Message" }
}

function Assert-GateEqual {
    param([string]$Expected, [string]$Actual, [string]$Label)
    if (-not [string]::Equals($Expected, $Actual, [System.StringComparison]::Ordinal)) {
        throw "RELEASE GATE FAILED: $Label mismatch (Expected: '$Expected', Actual: '$Actual')"
    }
}

function Assert-ThreePartVersion {
    param([string]$Value, [string]$Label)
    Assert-GateTrue (-not [string]::IsNullOrWhiteSpace($Value)) "$Label must be non-empty"
    Assert-GateTrue ($Value -cmatch '\A\d+\.\d+\.\d+\z') "$Label must be a strict 3-part X.Y.Z version (got '$Value')"
}

Assert-ThreePartVersion $ExpectedVersion "ExpectedVersion"
Assert-ThreePartVersion $ExpectedSdkVersion "ExpectedSdkVersion"
$hasExpectedCommitSha = $PSBoundParameters.ContainsKey('ExpectedCommitSha')
$expectedCommitShaNormalized = ""
if ($hasExpectedCommitSha) {
    Assert-GateTrue ($null -ne $ExpectedCommitSha -and $ExpectedCommitSha -cmatch '\A[0-9a-fA-F]{40}\z') "ExpectedCommitSha must be a strict 40-character hexadecimal git commit SHA with no whitespace or trailing newline (got '$ExpectedCommitSha')"
    $expectedCommitShaNormalized = $ExpectedCommitSha.ToLowerInvariant()
}
Assert-GateTrue (Test-Path -LiteralPath $ZipPath -PathType Leaf) "Package ZIP not found: $ZipPath"
Assert-GateTrue (Test-Path -LiteralPath $RefsDir -PathType Container) "Refs directory not found: $RefsDir"

$sdkDllPath = Join-Path $RefsDir "CesiumLoader.SDK.dll"
Assert-GateTrue (Test-Path -LiteralPath $sdkDllPath -PathType Leaf) "CesiumLoader.SDK.dll missing in RefsDir: $sdkDllPath"

$extractDir = Join-Path ([System.IO.Path]::GetTempPath()) ("mpp-verify-zip-" + [Guid]::NewGuid().ToString("N").Substring(0, 12))
$resolveHandler = $null
try {
    [System.IO.Directory]::CreateDirectory($extractDir) | Out-Null

    $expectedEntries = @(
        "$ExpectedModId/$ExpectedModId.dll",
        "$ExpectedModId/$ExpectedModId.json",
        "$ExpectedModId/config.json"
    )
    $zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $actualEntries = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object)
        Assert-GateTrue ($actualEntries.Count -eq $expectedEntries.Count) "ZIP must contain exactly $($expectedEntries.Count) entries (got: $($actualEntries -join ', '))"
        foreach ($en in $actualEntries) {
            Assert-GateTrue (-not $en.Contains('\')) "ZIP entry must use forward slashes only: $en"
        }
        foreach ($exp in $expectedEntries) {
            Assert-GateTrue ($actualEntries -contains $exp) "Missing required ZIP entry: $exp"
            $entry = $zip.GetEntry($exp)
            Assert-GateTrue ($entry.Length -gt 0) "ZIP entry must be non-empty: $exp"
            $outPath = Join-Path $extractDir ($exp -replace '/', '\')
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $outPath)) | Out-Null
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $outPath, $true)
        }
    } finally {
        $zip.Dispose()
    }

    $extDll = Join-Path $extractDir "$ExpectedModId\$ExpectedModId.dll"
    $extManifest = Join-Path $extractDir "$ExpectedModId\$ExpectedModId.json"
    $extConfig = Join-Path $extractDir "$ExpectedModId\config.json"

    # 1. Verify packaged JSON manifest and config
    $manifestObj = [System.IO.File]::ReadAllText($extManifest, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-GateEqual $ExpectedModId ([string]$manifestObj.id) "Packaged JSON id"
    $pkgJsonVer = [string]$manifestObj.version
    $pkgJsonSdkVer = [string]$manifestObj.sdkVersion
    Assert-ThreePartVersion $pkgJsonVer "Packaged JSON version"
    Assert-GateEqual $ExpectedVersion $pkgJsonVer "Packaged JSON version"
    Assert-ThreePartVersion $pkgJsonSdkVer "Packaged JSON sdkVersion"
    Assert-GateEqual $ExpectedSdkVersion $pkgJsonSdkVer "Packaged JSON sdkVersion"

    $configObj = [System.IO.File]::ReadAllText($extConfig, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-GateTrue ($null -ne $configObj) "Packaged config.json must parse as valid JSON"

    # 2. Verify packaged DLL PE header, AssemblyVersion, FileVersion, and ProductVersion
    $dllBytes = [System.IO.File]::ReadAllBytes($extDll)
    Assert-GateTrue ($dllBytes.Length -gt 1024 -and $dllBytes[0] -eq 0x4D -and $dllBytes[1] -eq 0x5A) "Packaged DLL must have valid PE (MZ) header"
    if ($ForbiddenPathSubstrings -and $ForbiddenPathSubstrings.Count -gt 0) {
        $dllAscii = [System.Text.Encoding]::ASCII.GetString($dllBytes)
        foreach ($badPath in $ForbiddenPathSubstrings) {
            if ([string]::IsNullOrWhiteSpace($badPath)) { continue }
            Assert-GateTrue ($dllAscii.IndexOf($badPath, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) "Packaged DLL must not leak builder path '$badPath'"
        }
    }

    $expectedAsmVersion = [version]"$ExpectedVersion.0"
    $asmVersion = [System.Reflection.AssemblyName]::GetAssemblyName($extDll).Version
    Assert-GateEqual ($expectedAsmVersion.ToString()) ($asmVersion.ToString()) "Packaged DLL AssemblyVersion"

    $dllFileVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($extDll)
    $fileVerStr = "$($dllFileVer.FileMajorPart).$($dllFileVer.FileMinorPart).$($dllFileVer.FileBuildPart).$($dllFileVer.FilePrivatePart)"
    Assert-GateEqual ($expectedAsmVersion.ToString()) $fileVerStr "Packaged DLL FileVersion"

    $productVerFull = [string]$dllFileVer.ProductVersion
    $productVerParts = $productVerFull -split '\+', 2
    $productVerBase = $productVerParts[0]
    Assert-ThreePartVersion $productVerBase "Packaged DLL ProductVersion base"
    Assert-GateEqual $ExpectedVersion $productVerBase "Packaged DLL ProductVersion base (from '$productVerFull')"
    if ($hasExpectedCommitSha) {
        Assert-GateTrue ($productVerParts.Count -eq 2 -and $productVerParts[1] -cmatch '\A[0-9a-fA-F]{40}\z') "Packaged DLL ProductVersion must be '<X.Y.Z>+<exact-40-hex-commit-sha>' with no whitespace or trailing newline when -ExpectedCommitSha is specified (got '$productVerFull')"
        $actualCommitSha = $productVerParts[1].ToLowerInvariant()
        Assert-GateEqual "$ExpectedVersion+$expectedCommitShaNormalized" "$productVerBase+$actualCommitSha" "Packaged DLL ProductVersion exact version+commit"
    }

    # 3. Load packaged DLL & SDK from memory (no file locks) and inspect actual [ModManifest] + MonsterPathController.Version
    $resolvedRefsDir = [System.IO.Path]::GetFullPath($RefsDir)
    $loadedByName = @{}
    $resolveScript = {
        param($resolveSender, $resolveArgs)
        $simple = ($resolveArgs.Name -split ',')[0].Trim()
        if ($loadedByName.ContainsKey($simple)) { return $loadedByName[$simple] }
        $candidate = Join-Path $resolvedRefsDir ($simple + ".dll")
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $loaded = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($candidate))
            $loadedByName[$simple] = $loaded
            return $loaded
        }
        return $null
    }.GetNewClosure()
    $resolveHandler = [System.ResolveEventHandler]$resolveScript
    [System.AppDomain]::CurrentDomain.add_AssemblyResolve($resolveHandler)

    $sdkAsm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($sdkDllPath))
    $loadedByName["CesiumLoader.SDK"] = $sdkAsm
    $extModAsm = [System.Reflection.Assembly]::Load($dllBytes)

    $modManifestAttrType = $sdkAsm.GetType("CesiumLoader.SDK.Manifests.ModManifestAttribute", $true)
    $sdkManifestType = $sdkAsm.GetType("CesiumLoader.SDK.Manifests.SdkManifest", $true)
    $modAttrs = $extModAsm.GetCustomAttributes($modManifestAttrType, $false)
    Assert-GateTrue ($null -ne $modAttrs -and $modAttrs.Length -eq 1) "Packaged DLL must carry exactly one [ModManifest] attribute"

    $sdkSerializedJson = [string]$sdkManifestType.GetMethod("Serialize").Invoke($null, [object[]]@($modAttrs[0], $ExpectedModId))
    $sdkManifestObj = $sdkSerializedJson | ConvertFrom-Json
    $sdkVer = [string]$sdkManifestObj.version
    $sdkCompatVer = [string]$sdkManifestObj.sdkVersion
    Assert-ThreePartVersion $sdkVer "SDK-serialized ModManifest version"
    Assert-GateEqual $ExpectedVersion $sdkVer "SDK-serialized ModManifest version"
    Assert-ThreePartVersion $sdkCompatVer "SDK-serialized ModManifest sdkVersion"
    Assert-GateEqual $ExpectedSdkVersion $sdkCompatVer "SDK-serialized ModManifest sdkVersion"
    Assert-GateEqual ([string]$manifestObj.id) ([string]$sdkManifestObj.id) "SDK-serialized ModManifest id vs packaged JSON"
    Assert-GateEqual ([string]$manifestObj.name) ([string]$sdkManifestObj.name) "SDK-serialized ModManifest name vs packaged JSON"
    Assert-GateEqual ([string]$manifestObj.author) ([string]$sdkManifestObj.author) "SDK-serialized ModManifest author vs packaged JSON"
    Assert-GateEqual ([string]$manifestObj.permissions) ([string]$sdkManifestObj.permissions) "SDK-serialized ModManifest permissions vs packaged JSON"

    # Invoke actual compiled MonsterPathController.Version getter from the packaged DLL
    $ctrlType = $extModAsm.GetType("MonsterPathPredictor.Runtime.MonsterPathController", $true)
    $ctrlInst = [System.Runtime.Serialization.FormatterServices]::GetUninitializedObject($ctrlType)
    $ctrlVersionProp = $ctrlType.GetProperty("Version")
    Assert-GateTrue ($null -ne $ctrlVersionProp) "MonsterPathController.Version property missing in packaged DLL"
    $ctrlVersion = [string]$ctrlVersionProp.GetValue($ctrlInst, $null)
    Assert-ThreePartVersion $ctrlVersion "In-game MonsterPathController.Version"
    Assert-GateEqual $ExpectedVersion $ctrlVersion "In-game MonsterPathController.Version"
    Assert-GateEqual $sdkVer $ctrlVersion "In-game MonsterPathController.Version vs SDK ModManifest version"
    Assert-GateEqual $pkgJsonVer $ctrlVersion "In-game MonsterPathController.Version vs packaged JSON version"

    # 4. Optional source consistency checks (blocks residual stale source drift when invoked from package.ps1)
    if (-not [string]::IsNullOrWhiteSpace($CsprojPath) -and (Test-Path -LiteralPath $CsprojPath -PathType Leaf)) {
        [xml]$csprojXml = Get-Content -LiteralPath $CsprojPath -Raw -Encoding UTF8
        $pgNodes = @($csprojXml.Project.PropertyGroup)
        $csprojVer = ""
        $csprojSdkVer = ""
        foreach ($pg in $pgNodes) {
            if ($null -eq $pg) { continue }
            if ($pg.PSObject.Properties["Version"] -and -not [string]::IsNullOrWhiteSpace([string]$pg.Version)) {
                $csprojVer = ([string]$pg.Version).Trim()
            }
            if ($pg.PSObject.Properties["ModSdkVersion"] -and -not [string]::IsNullOrWhiteSpace([string]$pg.ModSdkVersion)) {
                $csprojSdkVer = ([string]$pg.ModSdkVersion).Trim()
            }
        }
        if (-not [string]::IsNullOrWhiteSpace($csprojVer)) {
            Assert-ThreePartVersion $csprojVer "Csproj <Version>"
            Assert-GateEqual $ExpectedVersion $csprojVer "Csproj <Version>"
        }
        if (-not [string]::IsNullOrWhiteSpace($csprojSdkVer)) {
            Assert-GateEqual $ExpectedSdkVersion $csprojSdkVer "Csproj <ModSdkVersion>"
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($SourceManifestPath) -and (Test-Path -LiteralPath $SourceManifestPath -PathType Leaf)) {
        $srcManifestObj = [System.IO.File]::ReadAllText($SourceManifestPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
        Assert-ThreePartVersion ([string]$srcManifestObj.version) "Source MonsterPathPredictor.json version"
        Assert-GateEqual $ExpectedVersion ([string]$srcManifestObj.version) "Source MonsterPathPredictor.json version"
        Assert-GateEqual $ExpectedSdkVersion ([string]$srcManifestObj.sdkVersion) "Source MonsterPathPredictor.json sdkVersion"
    }

    $zipSha256 = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash
    Write-Host ("VERIFIED_RELEASE_ZIP: version={0} modManifest={1} controllerVersion={2} packageJson={3} productVersion={4} sdkVersion={5} sha256={6}" -f `
        $ExpectedVersion, $sdkVer, $ctrlVersion, $pkgJsonVer, $productVerFull, $sdkCompatVer, $zipSha256)
    exit 0
} finally {
    if ($null -ne $resolveHandler) {
        [System.AppDomain]::CurrentDomain.remove_AssemblyResolve($resolveHandler)
    }
    if (Test-Path -LiteralPath $extractDir) {
        Remove-Item -LiteralPath $extractDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
