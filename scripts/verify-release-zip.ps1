[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ZipPath,
    [Parameter(Mandatory = $true)]
    [string]$ExpectedVersion,
    [Parameter(Mandatory = $true)]
    [string]$RefsDir,
    [string]$ExpectedModId = "MonsterPathPredictor",
    [string]$ExpectedSdkVersion = "4.1.14",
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
$paths = $ExecutionContext.SessionState.Path
$ZipPath = $paths.GetUnresolvedProviderPathFromPSPath($ZipPath)
$RefsDir = $paths.GetUnresolvedProviderPathFromPSPath($RefsDir)
if (-not [string]::IsNullOrWhiteSpace($CsprojPath)) { $CsprojPath = $paths.GetUnresolvedProviderPathFromPSPath($CsprojPath) }
if (-not [string]::IsNullOrWhiteSpace($SourceManifestPath)) { $SourceManifestPath = $paths.GetUnresolvedProviderPathFromPSPath($SourceManifestPath) }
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
    $extractedBytesByName = @{}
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
            $extractedBytesByName[$exp] = [System.IO.File]::ReadAllBytes($outPath)
        }
    } finally {
        $zip.Dispose()
    }

    # 0. Explicitly verify IEEE 802.3 CRC-32 in BOTH central-directory and local-file headers (Astra R14 M4):
    # .NET Framework's ZipArchive (Windows PowerShell 5.1) does not verify stored entry CRC-32 on extraction.
    if (-not ('MppZipCrcVerifier' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Text;

public static class MppZipCrcVerifier
{
    private static readonly uint[] Table = BuildTable();
    private static uint[] BuildTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1u) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[i] = c;
        }
        return t;
    }

    public static uint ComputeCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = Table[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    // ZIP64 fields appear in this order, only for the corresponding 32-bit sentinels.
    private static bool ReadZip64Fields(byte[] bytes, int pos, int length,
        ref long uncompressed, ref long compressed, ref long offset)
    {
        int end = pos + length;
        while (end - pos >= 4)
        {
            int id = BitConverter.ToUInt16(bytes, pos);
            int size = BitConverter.ToUInt16(bytes, pos + 2);
            pos += 4;
            if (size > end - pos) return false;
            if (id == 1)
            {
                int limit = pos + size;
                return ReadZip64Value(bytes, ref pos, limit, ref uncompressed) &&
                    ReadZip64Value(bytes, ref pos, limit, ref compressed) &&
                    ReadZip64Value(bytes, ref pos, limit, ref offset);
            }
            pos += size;
        }
        return false;
    }

    private static bool ReadZip64Value(byte[] bytes, ref int pos, int limit, ref long value)
    {
        if (value != uint.MaxValue) return true;
        if (limit - pos < 8) return false;
        value = BitConverter.ToInt64(bytes, pos);
        pos += 8;
        return value >= 0;
    }

    public static string VerifyArchiveCrcs(byte[] zipBytes, IDictionary<string, byte[]> extractedByName)
    {
        int eocd = -1;
        int minOff = Math.Max(0, zipBytes.Length - 65557);
        for (int i = zipBytes.Length - 22; i >= minOff; i--)
        {
            if (BitConverter.ToUInt32(zipBytes, i) == 0x06054B50u)
            {
                int commentLen = BitConverter.ToUInt16(zipBytes, i + 20);
                if (i + 22 + commentLen == zipBytes.Length) { eocd = i; break; }
            }
        }
        if (eocd < 0) return "Missing ZIP End-of-Central-Directory record";
        long cdCount = BitConverter.ToUInt16(zipBytes, eocd + 10);
        long cdSize = BitConverter.ToUInt32(zipBytes, eocd + 12);
        long cdOff = BitConverter.ToUInt32(zipBytes, eocd + 16);
        // Support valid ZIP64 end-of-central-directory records when classic EOCD holds sentinel values (Astra R15 L3).
        if (cdCount == 0xFFFF || cdSize == 0xFFFFFFFFL || cdOff == 0xFFFFFFFFL)
        {
            int locOff = eocd - 20;
            if (locOff < 0 || BitConverter.ToUInt32(zipBytes, locOff) != 0x07064B50u)
                return "Missing ZIP64 End-of-Central-Directory locator";
            ulong z64OffU = BitConverter.ToUInt64(zipBytes, locOff + 8);
            if (z64OffU > (ulong)(zipBytes.Length - 56))
                return "Invalid ZIP64 End-of-Central-Directory offset";
            int z64Off = (int)z64OffU;
            if (BitConverter.ToUInt32(zipBytes, z64Off) != 0x06064B50u)
                return "Malformed ZIP64 End-of-Central-Directory record";
            ulong z64CountU = BitConverter.ToUInt64(zipBytes, z64Off + 32);
            ulong z64SizeU = BitConverter.ToUInt64(zipBytes, z64Off + 40);
            ulong z64CdOffU = BitConverter.ToUInt64(zipBytes, z64Off + 48);
            if (z64CountU > (ulong)int.MaxValue || z64SizeU > (ulong)zipBytes.Length || z64CdOffU > (ulong)zipBytes.Length)
                return "Invalid ZIP64 central directory bounds";
            if (cdCount == 0xFFFF) cdCount = (long)z64CountU;
            if (cdSize == 0xFFFFFFFFL) cdSize = (long)z64SizeU;
            if (cdOff == 0xFFFFFFFFL) cdOff = (long)z64CdOffU;
        }
        if (cdOff < 0 || cdSize < 0 || cdOff + cdSize > eocd) return "Invalid ZIP central directory bounds";
        int pos = (int)cdOff;
        int end = (int)(cdOff + cdSize);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (long idx = 0; idx < cdCount; idx++)
        {
            if (end - pos < 46 || BitConverter.ToUInt32(zipBytes, pos) != 0x02014B50u)
                return "Malformed ZIP central directory header at index " + idx;
            ushort flags = BitConverter.ToUInt16(zipBytes, pos + 8);
            uint cdCrc = BitConverter.ToUInt32(zipBytes, pos + 16);
            long cdCompSize = BitConverter.ToUInt32(zipBytes, pos + 20);
            long cdUncompSize = BitConverter.ToUInt32(zipBytes, pos + 24);
            int nameLen = BitConverter.ToUInt16(zipBytes, pos + 28);
            int extraLen = BitConverter.ToUInt16(zipBytes, pos + 30);
            int cmtLen = BitConverter.ToUInt16(zipBytes, pos + 32);
            long lfhOff = BitConverter.ToUInt32(zipBytes, pos + 42);
            if (46 + nameLen + extraLen + cmtLen > end - pos)
                return "Truncated ZIP central directory entry at index " + idx;
            bool zip64Sizes = cdUncompSize == uint.MaxValue || cdCompSize == uint.MaxValue;
            if ((zip64Sizes || lfhOff == uint.MaxValue) &&
                !ReadZip64Fields(zipBytes, pos + 46 + nameLen, extraLen, ref cdUncompSize, ref cdCompSize, ref lfhOff))
                return "Missing or invalid ZIP64 central directory fields at index " + idx;
            var enc = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.ASCII;
            string name = enc.GetString(zipBytes, pos + 46, nameLen);
            if (!seen.Add(name)) return "Duplicate ZIP central directory entry: " + name;
            byte[] payload;
            if (!extractedByName.TryGetValue(name, out payload))
                return "Unexpected ZIP central directory entry: " + name;
            if (payload.LongLength != cdUncompSize)
                return "Uncompressed size mismatch for " + name;
            uint actualCrc = ComputeCrc32(payload);
            if (actualCrc != cdCrc)
                return string.Format("Central directory CRC-32 mismatch for {0} (header=0x{1:X8}, actual=0x{2:X8})", name, cdCrc, actualCrc);
            if (lfhOff < 0 || lfhOff > cdOff - 30 || BitConverter.ToUInt32(zipBytes, (int)lfhOff) != 0x04034B50u)
                return "Malformed local file header for " + name;
            ushort lfhFlags = BitConverter.ToUInt16(zipBytes, (int)lfhOff + 6);
            int lfhNameLen = BitConverter.ToUInt16(zipBytes, (int)lfhOff + 26);
            int lfhExtraLen = BitConverter.ToUInt16(zipBytes, (int)lfhOff + 28);
            long dataStart = lfhOff + 30 + lfhNameLen + lfhExtraLen;
            if (dataStart > cdOff || cdCompSize < 0 || cdCompSize > cdOff - dataStart)
                return "Truncated ZIP local entry for " + name;
            if (lfhFlags != flags)
                return "Local file header flags mismatch for " + name;
            if (BitConverter.ToUInt16(zipBytes, (int)lfhOff + 8) != BitConverter.ToUInt16(zipBytes, pos + 10))
                return "Local file header compression method mismatch for " + name;
            if (lfhNameLen != nameLen) return "Local file header name length mismatch for " + name;
            for (int j = 0; j < nameLen; j++)
                if (zipBytes[(int)lfhOff + 30 + j] != zipBytes[pos + 46 + j])
                    return "Local file header name mismatch for " + name;
            long localComp = BitConverter.ToUInt32(zipBytes, (int)lfhOff + 18);
            long localUncomp = BitConverter.ToUInt32(zipBytes, (int)lfhOff + 22);
            bool localZip64 = localComp == uint.MaxValue || localUncomp == uint.MaxValue;
            if ((lfhFlags & 0x0008) == 0)
            {
                long unusedOffset = 0;
                if (localZip64 && !ReadZip64Fields(zipBytes, (int)dataStart - lfhExtraLen, lfhExtraLen,
                    ref localUncomp, ref localComp, ref unusedOffset))
                    return "Missing or invalid ZIP64 local sizes for " + name;
                if (localComp != cdCompSize || localUncomp != cdUncompSize)
                    return "Local file header size mismatch for " + name;
                uint lfhCrc = BitConverter.ToUInt32(zipBytes, (int)lfhOff + 14);
                if (actualCrc != lfhCrc)
                    return string.Format("Local file header CRC-32 mismatch for {0} (header=0x{1:X8}, actual=0x{2:X8})", name, lfhCrc, actualCrc);
            }
            else
            {
                long ddPos = dataStart + cdCompSize;
                // A streaming writer may reserve ZIP64 sizes locally yet emit a classic central directory.
                int width = zip64Sizes || localZip64 ? 8 : 4;
                int ddMinLen = 4 + 2 * width;
                if (ddPos + ddMinLen > cdOff) return "Truncated data descriptor for " + name;
                int sigOff = BitConverter.ToUInt32(zipBytes, (int)ddPos) == 0x08074B50u ? 4 : 0;
                if (ddPos + sigOff + ddMinLen > cdOff) return "Truncated data descriptor for " + name;
                uint ddCrc = BitConverter.ToUInt32(zipBytes, (int)ddPos + sigOff);
                if (actualCrc != ddCrc)
                    return string.Format("Data descriptor CRC-32 mismatch for {0} (header=0x{1:X8}, actual=0x{2:X8})", name, ddCrc, actualCrc);
                int sizes = (int)ddPos + sigOff + 4;
                long ddComp = width == 8 ? BitConverter.ToInt64(zipBytes, sizes) : BitConverter.ToUInt32(zipBytes, sizes);
                long ddUncomp = width == 8 ? BitConverter.ToInt64(zipBytes, sizes + width) : BitConverter.ToUInt32(zipBytes, sizes + width);
                if (ddComp != cdCompSize || ddUncomp != cdUncompSize)
                    return "Data descriptor size mismatch for " + name;
            }
            pos += 46 + nameLen + extraLen + cmtLen;
        }
        if (seen.Count != extractedByName.Count)
            return "Central directory entry count mismatch";
        return null;
    }
}
'@
    }
    $rawZipBytes = [System.IO.File]::ReadAllBytes($ZipPath)
    $crcMap = New-Object 'System.Collections.Generic.Dictionary[string,byte[]]' ([System.StringComparer]::Ordinal)
    foreach ($kv in $extractedBytesByName.GetEnumerator()) {
        $crcMap[$kv.Key] = [byte[]]$kv.Value
    }
    $crcErr = [MppZipCrcVerifier]::VerifyArchiveCrcs($rawZipBytes, $crcMap)
    Assert-GateTrue ([string]::IsNullOrEmpty($crcErr)) "ZIP CRC-32 integrity check failed: $crcErr"

    $extDll = Join-Path $extractDir "$ExpectedModId\$ExpectedModId.dll"
    $extManifest = Join-Path $extractDir "$ExpectedModId\$ExpectedModId.json"
    $configBytes = $extractedBytesByName["$ExpectedModId/config.json"]

    # 1. Verify packaged JSON manifest and config
    $manifestObj = [System.IO.File]::ReadAllText($extManifest, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    Assert-GateEqual $ExpectedModId ([string]$manifestObj.id) "Packaged JSON id"
    $pkgJsonVer = [string]$manifestObj.version
    $pkgJsonSdkVer = [string]$manifestObj.sdkVersion
    Assert-ThreePartVersion $pkgJsonVer "Packaged JSON version"
    Assert-GateEqual $ExpectedVersion $pkgJsonVer "Packaged JSON version"
    Assert-ThreePartVersion $pkgJsonSdkVer "Packaged JSON sdkVersion"
    Assert-GateEqual $ExpectedSdkVersion $pkgJsonSdkVer "Packaged JSON sdkVersion"

    # Inspect the original token before PowerShell can enumerate a one-element array.
    $configText = [System.Text.UTF8Encoding]::new($false, $true).GetString($configBytes)
    Assert-GateTrue ($configText -cmatch '\A\uFEFF?[ \t\r\n]*\{') "Packaged config.json must have a JSON object root"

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
    $asmName = [System.Reflection.AssemblyName]::GetAssemblyName($extDll)
    Assert-GateEqual $ExpectedModId $asmName.Name "Packaged DLL assembly name"
    $asmVersion = $asmName.Version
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
    $resolvedRefsDir = $RefsDir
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

    # Run both the strict grammar check and the SDK deserializer used for live settings.
    $configType = $extModAsm.GetType("MonsterPathPredictor.Config.PredictorConfig", $true)
    $validator = $configType.GetMethod("TryDeserializeStrictJsonObject", [System.Reflection.BindingFlags]'Static, NonPublic')
    $validConfig = $validator.Invoke($null, [object[]]@($configText, $null, $false, $false, 0))
    Assert-GateTrue $validConfig "Packaged config.json must be a single strict JSON object"

    $modManifestAttrType = $sdkAsm.GetType("CesiumLoader.SDK.Manifests.ModManifestAttribute", $true)
    $sdkManifestType = $sdkAsm.GetType("CesiumLoader.SDK.Manifests.SdkManifest", $true)
    $modAttrs = $extModAsm.GetCustomAttributes($modManifestAttrType, $false)
    Assert-GateTrue ($null -ne $modAttrs -and $modAttrs.Length -eq 1) "Packaged DLL must carry exactly one [ModManifest] attribute"

    $sdkSerializedJson = [string]$sdkManifestType.GetMethod("Serialize").Invoke($null, [object[]]@($modAttrs[0], $asmName.Name))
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
    Assert-GateEqual ([string]$manifestObj.description) ([string]$sdkManifestObj.description) "SDK-serialized ModManifest description vs packaged JSON"
    Assert-GateEqual ([string]$manifestObj.permissions) ([string]$sdkManifestObj.permissions) "SDK-serialized ModManifest permissions vs packaged JSON"
    $pkgDeps = $manifestObj.PSObject.Properties['dependencies']
    $sdkDeps = $sdkManifestObj.dependencies
    Assert-GateTrue ($null -ne $pkgDeps -and $pkgDeps.Value -is [array]) "Packaged JSON dependencies must be an array"
    Assert-GateTrue ($sdkDeps -is [array] -and $pkgDeps.Value.Length -eq $sdkDeps.Length) "Packaged JSON dependencies count mismatch"
    for ($di = 0; $di -lt $sdkDeps.Length; $di++) {
        $dep = $pkgDeps.Value[$di]
        Assert-GateTrue ($dep -is [PSCustomObject] -and $dep.id -is [string] -and $dep.minVersion -is [string]) "Invalid packaged JSON dependency at index $di"
        Assert-GateEqual $sdkDeps[$di].id $dep.id "Packaged JSON dependencies[$di].id"
        Assert-GateEqual $sdkDeps[$di].minVersion $dep.minVersion "Packaged JSON dependencies[$di].minVersion"
    }
    $pkgPlatformsProp = $manifestObj.PSObject.Properties['platforms']
    $sdkPlatformsProp = $sdkManifestObj.PSObject.Properties['platforms']
    $pkgPlatformsRaw = $null
    if ($null -ne $pkgPlatformsProp) { $pkgPlatformsRaw = $pkgPlatformsProp.Value }
    $sdkPlatformsRaw = $null
    if ($null -ne $sdkPlatformsProp) { $sdkPlatformsRaw = $sdkPlatformsProp.Value }
    Assert-GateTrue ($pkgPlatformsRaw -is [System.Array]) "Packaged JSON platforms must be a JSON array (not a scalar or null)"
    Assert-GateTrue ($sdkPlatformsRaw -is [System.Array]) "SDK-serialized ModManifest platforms must be a JSON array"
    Assert-GateTrue ($pkgPlatformsRaw.Length -gt 0) "Packaged JSON platforms must be a non-empty array"
    Assert-GateEqual ([string]$sdkPlatformsRaw.Length) ([string]$pkgPlatformsRaw.Length) "SDK-serialized ModManifest platforms length vs packaged JSON"
    for ($pi = 0; $pi -lt $sdkPlatformsRaw.Length; $pi++) {
        $pElem = $pkgPlatformsRaw[$pi]
        $sElem = $sdkPlatformsRaw[$pi]
        Assert-GateTrue (($pElem -is [string]) -and -not [string]::IsNullOrWhiteSpace($pElem)) "Packaged JSON platforms[$pi] must be a non-empty string"
        Assert-GateTrue (($sElem -is [string]) -and -not [string]::IsNullOrWhiteSpace($sElem)) "SDK-serialized ModManifest platforms[$pi] must be a non-empty string"
        Assert-GateEqual $sElem $pElem "SDK-serialized ModManifest platforms[$pi] vs packaged JSON"
    }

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

    # 4. Optional source consistency checks (fail loudly if caller explicitly supplied a missing path, Astra R14 L2)
    $hasCsprojParam = $PSBoundParameters.ContainsKey('CsprojPath') -or -not [string]::IsNullOrWhiteSpace($CsprojPath)
    if ($hasCsprojParam) {
        Assert-GateTrue (-not [string]::IsNullOrWhiteSpace($CsprojPath) -and (Test-Path -LiteralPath $CsprojPath -PathType Leaf)) "Explicit -CsprojPath not found: '$CsprojPath'"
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
    $hasSourceManifestParam = $PSBoundParameters.ContainsKey('SourceManifestPath') -or -not [string]::IsNullOrWhiteSpace($SourceManifestPath)
    if ($hasSourceManifestParam) {
        Assert-GateTrue (-not [string]::IsNullOrWhiteSpace($SourceManifestPath) -and (Test-Path -LiteralPath $SourceManifestPath -PathType Leaf)) "Explicit -SourceManifestPath not found: '$SourceManifestPath'"
        $srcManifestObj = [System.IO.File]::ReadAllText($SourceManifestPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
        Assert-ThreePartVersion ([string]$srcManifestObj.version) "Source MonsterPathPredictor.json version"
        Assert-GateEqual $ExpectedVersion ([string]$srcManifestObj.version) "Source MonsterPathPredictor.json version"
        Assert-GateEqual $ExpectedSdkVersion ([string]$srcManifestObj.sdkVersion) "Source MonsterPathPredictor.json sdkVersion"
        $sourceConfig = Join-Path (Split-Path -Parent $SourceManifestPath) 'config.json'
        Assert-GateTrue (Test-Path -LiteralPath $sourceConfig -PathType Leaf) "Source config.json not found: '$sourceConfig'"
        $canonical = [System.IO.File]::ReadAllBytes($sourceConfig)
        Assert-GateTrue ([System.Linq.Enumerable]::SequenceEqual($canonical, $configBytes)) "Packaged config.json differs from source config.json"
    }

    $refSdkInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($sdkDllPath)
    $refSdkVer = (([string]$refSdkInfo.ProductVersion) -split '\+', 2)[0]
    if ([string]::IsNullOrWhiteSpace($refSdkVer)) {
        $refSdkVer = "$($refSdkInfo.FileMajorPart).$($refSdkInfo.FileMinorPart).$($refSdkInfo.FileBuildPart)"
    }
    $zipSha256 = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash
    Write-Host ("VERIFIED_RELEASE_ZIP: version={0} modManifest={1} controllerVersion={2} packageJson={3} productVersion={4} sdkVersion={5} refSdkVersion={6} sha256={7}" -f `
        $ExpectedVersion, $sdkVer, $ctrlVersion, $pkgJsonVer, $productVerFull, $sdkCompatVer, $refSdkVer, $zipSha256)
    exit 0
} finally {
    if ($null -ne $resolveHandler) {
        [System.AppDomain]::CurrentDomain.remove_AssemblyResolve($resolveHandler)
    }
    if (Test-Path -LiteralPath $extractDir) {
        Remove-Item -LiteralPath $extractDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
