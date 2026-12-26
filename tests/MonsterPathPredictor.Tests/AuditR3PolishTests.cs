using MonsterPathPredictor.Core;
using Xunit;
#if HAS_GAME_REFS
using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using CesiumLoader.SDK.Configuration;
using MonsterPathPredictor.Config;
#endif

namespace MonsterPathPredictor.Tests
{
    public sealed class AuditR3PolishTests
    {
        [Theory]
        [InlineData("[1]", "true")]
        [InlineData("{}", "\"last\"")]
        [InlineData("123", "null")]
        public void R3_4_LastOccurrenceClearsObsoleteRawToken(string first, string last)
        {
            var tokens = ConfigMigrationLogic.ExtractTopLevelRawNumberTokens(
                $$"""{"keep":1.00,"future":{{first}},"f\u0075ture":{{last}}}""");
            Assert.Equal("1.00", tokens["keep"]);
            Assert.False(tokens.ContainsKey("future"));
        }
    }

#if HAS_GAME_REFS
    [Collection("PlatformProfileState")]
    public sealed class AuditR3RuntimeTests : IDisposable
    {
        private const string Id = "MonsterPathPredictor";
        private readonly string _dir = Directory.CreateTempSubdirectory("mpp-r3-").FullName;
        private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

        public void Dispose() => Directory.Delete(_dir, true);

        [Fact]
        public void R3_4_FontEditKeepsEffectiveDuplicateValue()
        {
            string path = Path.Combine(_dir, "config.json");
            File.WriteAllText(path, """{"configVersion":3,"future":[1],"future":true}""");
            var config = ModConfig.ForModId("R3_" + Guid.NewGuid().ToString("N"), _dir);
            var result = PredictorConfig.ApplyStyleMutationAndPersist(config, PredictorConfig.Load(config, false),
                new StylePendingPatch(), s => s.FontSize = 22, false);
            Assert.True(result.SaveOk);
            using var saved = JsonDocument.Parse(File.ReadAllBytes(path));
            Assert.True(saved.RootElement.GetProperty("future").GetBoolean());
            Assert.Equal(22, saved.RootElement.GetProperty("fontSize").GetInt32());
        }

        private byte[] Package(string config)
        {
            using var stream = new MemoryStream();
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
            {
                using (var entry = archive.CreateEntry(Id + "/config.json").Open())
                    entry.Write(Encoding.UTF8.GetBytes(config));
                archive.CreateEntryFromFile(Path.Combine(Root, "src", Id, Id + ".json"), Id + "/" + Id + ".json");
                archive.CreateEntryFromFile(typeof(PredictorConfig).Assembly.Location, Id + "/" + Id + ".dll");
            }
            return stream.ToArray();
        }

        private async Task<string> Verify(string command)
        {
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("MPP_W1_POWERSHELL") ??
                (OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh"))
            {
                WorkingDirectory = _dir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["R3_ROOT"] = Root;
            start.Environment["R3_VERSION"] = typeof(PredictorConfig).Assembly.GetName().Version.ToString(3);
            string script = """
                $ErrorActionPreference = 'Stop'
                $verify = Join-Path $env:R3_ROOT 'scripts/verify-release-zip.ps1'
                $gate = @{ RefsDir = Join-Path $env:R3_ROOT 'refs'; ExpectedVersion = $env:R3_VERSION }
                function Assert-Rejected($file, $reason) {
                    try { & $verify @gate -ZipPath $file }
                    catch {
                        if ($_.Exception.Message.Contains($reason)) { return }
                        throw
                    }
                    throw "Unexpected acceptance of $file"
                }
                """ + "\n" + command;
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string log = await output + await errors;
            Assert.True(process.ExitCode == 0, log);
            return log;
        }

        [Fact]
        public void R3_5_RuntimeRejectsOverflowingNumber()
        {
            File.WriteAllText(Path.Combine(_dir, "config.json"), """{"x":1e9999}""");
            var config = ModConfig.ForModId("R3_" + Guid.NewGuid().ToString("N"), _dir);
            PredictorConfig.Load(config, false, out bool ok);
            Assert.False(ok);
        }

        [Fact]
        public async Task R3_5_ReleaseRejectsOverflowingNumber()
        {
            File.WriteAllBytes(Path.Combine(_dir, "overflow.zip"), Package("""{"x":1e9999}"""));
            string output = await Verify("Assert-Rejected overflow.zip 'strict JSON object'\nWrite-Output 'Overflow rejected'");
            Assert.Contains("Overflow rejected", output);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task R3_9_ReleaseChecksBothEntrySizes(bool descriptor, bool zip64)
        {
            // The DLL is last in both directories. Insert optional ZIP64 fields and a
            // descriptor without moving any local header or touching compressed data.
            byte[] original = Package("{}");
            int end = original.Length - 22;
            int cd = BitConverter.ToInt32(original, end + 16);
            int central = end - 46 - Encoding.UTF8.GetByteCount(Id + "/" + Id + ".dll");
            int local = BitConverter.ToInt32(original, central + 42);
            int data = local + 30 + BitConverter.ToUInt16(original, local + 26);
            int compressed = BitConverter.ToInt32(original, central + 20);
            int uncompressed = BitConverter.ToInt32(original, central + 24);
            Assert.Equal(cd, data + compressed);
            int extra = zip64 ? 20 : 0;
            int width = zip64 ? 8 : 4;
            int signature = zip64 ? 0 : 4; // Exercise both descriptor encodings.
            int trailer = descriptor ? signature + 4 + 2 * width : 0;
            int shift = extra + trailer;
            byte[] bytes = new byte[original.Length + shift + extra];
            original.AsSpan(0, data).CopyTo(bytes);
            original.AsSpan(data, compressed).CopyTo(bytes.AsSpan(data + extra));
            original.AsSpan(cd, end - cd).CopyTo(bytes.AsSpan(cd + shift));
            original.AsSpan(end).CopyTo(bytes.AsSpan(end + shift + extra));
            central += shift;
            end += shift + extra;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(end + 16), cd + shift);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(end + 12), end - cd - shift);
            int compField = local + 18, uncompField = local + 22;
            if (zip64)
            {
                bytes[local + 4] = bytes[central + 6] = 45;
                bytes[local + 28] = bytes[central + 30] = (byte)extra;
                bytes.AsSpan(local + 18, 8).Fill(0xff);
                bytes.AsSpan(central + 20, 8).Fill(0xff);
                foreach (int pos in new[] { data, end - extra })
                {
                    bytes[pos] = 1;
                    bytes[pos + 2] = 16;
                    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(pos + 4), uncompressed);
                    BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(pos + 12), compressed);
                }
                compField = data + 12;
                uncompField = data + 4;
            }
            if (descriptor)
            {
                bytes[local + 6] |= 8;
                bytes[central + 8] |= 8;
                bytes.AsSpan(local + 14, 4).Clear();
                if (!zip64) bytes.AsSpan(local + 18, 8).Clear();
                int pos = cd + extra;
                if (signature != 0) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(pos), 0x08074b50);
                bytes.AsSpan(central + 16, 4).CopyTo(bytes.AsSpan(pos + signature));
                compField = pos + signature + 4;
                uncompField = compField + width;
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(compField), compressed);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(uncompField), uncompressed);
            }
            File.WriteAllBytes(Path.Combine(_dir, "valid.zip"), bytes);
            foreach (var (file, field) in new[] { ("compressed.zip", compField), ("uncompressed.zip", uncompField) })
            {
                bytes[field + width - 1] ^= 1;
                File.WriteAllBytes(Path.Combine(_dir, file), bytes);
                bytes[field + width - 1] ^= 1;
            }
            string reason = descriptor ? "Data descriptor size mismatch" : "Local file header size mismatch";
            string output = await Verify($"""
                Assert-Rejected compressed.zip '{reason}'
                Assert-Rejected uncompressed.zip '{reason}'
                & $verify @gate -ZipPath valid.zip
                """);
            Assert.Contains("VERIFIED_RELEASE_ZIP", output);
        }
    }
#endif
}
