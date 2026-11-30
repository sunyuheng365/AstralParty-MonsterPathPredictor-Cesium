using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MonsterPathPredictor.ReplayCertifier
{
    /// <summary>
    /// TOCTOU-resistant atomic cache file writer and cross-process cache root lock.
    /// - On Unix (Linux/macOS): pins the verified parent directory via an open directory FD
    ///   (<c>openat(..., O_DIRECTORY | O_NOFOLLOW)</c>), creates the temp file in that exact FD
    ///   (<c>openat(..., O_CREAT | O_EXCL | O_NOFOLLOW)</c>), and atomically replaces the target
    ///   via <c>renameat(dirFd, tmpName, dirFd, leafName)</c>.
    /// - On Windows: pins the verified root and every intermediate directory handle without
    ///   <c>FILE_SHARE_DELETE</c> (kernel-locking the entire ancestor chain against rename/relink),
    ///   verifies non-reparse directory attributes and <c>GetFinalPathNameByHandleW</c>, and writes +
    ///   atomically moves inside the pinned directory before releasing handles.
    /// </summary>
    internal static class SafeCacheWriter
    {
        private const string LockFileName = ".certifier-publish.lock";
        private static readonly byte[] LockMagic = System.Text.Encoding.ASCII.GetBytes("MPPLOCK1");

        /// <summary>
        /// R8-H8: Holds BOTH the kernel-pinned cache root directory handle (preventing root rename/relink
        /// on Windows throughout publication) AND the validated non-reparse lock file stream!
        /// </summary>
        internal sealed class CacheRootLockHandle : IDisposable
        {
            public FileStream LockStream { get; }
            public string ConfiguredRootPath { get; }
            public string CanonicalRootPath { get; }
            internal int UnixRootFd => _unixRootFd;
            private SafeFileHandle _pinnedRootHandle;
            private readonly uint _winRootVolumeSerial;
            private readonly uint _winRootFileIndexHigh;
            private readonly uint _winRootFileIndexLow;
            private readonly bool _hasWinRootIdentity;
            private int _unixRootFd;
            private readonly ulong _unixRootDev;
            private readonly ulong _unixRootIno;
            private readonly ulong _unixLockDev;
            private readonly ulong _unixLockIno;
            private readonly bool _hasUnixRootIdentity;

            public CacheRootLockHandle(
                FileStream lockStream,
                SafeFileHandle pinnedRootHandle = null,
                int unixRootFd = -1,
                string configuredRootPath = null,
                string canonicalRootPath = null,
                uint winRootVolumeSerial = 0,
                uint winRootFileIndexHigh = 0,
                uint winRootFileIndexLow = 0,
                bool hasWinRootIdentity = false,
                ulong unixRootDev = 0,
                ulong unixRootIno = 0,
                ulong unixLockDev = 0,
                ulong unixLockIno = 0,
                bool hasUnixRootIdentity = false)
            {
                LockStream = lockStream;
                _pinnedRootHandle = pinnedRootHandle;
                _unixRootFd = unixRootFd;
                ConfiguredRootPath = configuredRootPath;
                CanonicalRootPath = canonicalRootPath;
                _winRootVolumeSerial = winRootVolumeSerial;
                _winRootFileIndexHigh = winRootFileIndexHigh;
                _winRootFileIndexLow = winRootFileIndexLow;
                _hasWinRootIdentity = hasWinRootIdentity;
                _unixRootDev = unixRootDev;
                _unixRootIno = unixRootIno;
                _unixLockDev = unixLockDev;
                _unixLockIno = unixLockIno;
                _hasUnixRootIdentity = hasUnixRootIdentity;
            }

            internal bool MatchesWindowsRoot(string baseRoot, uint volumeSerial, uint fileIndexHigh, uint fileIndexLow)
            {
                if (!_hasWinRootIdentity || string.IsNullOrEmpty(CanonicalRootPath)) return false;
                return string.Equals(CanonicalRootPath, baseRoot, StringComparison.OrdinalIgnoreCase) &&
                       volumeSerial == _winRootVolumeSerial &&
                       fileIndexHigh == _winRootFileIndexHigh &&
                       fileIndexLow == _winRootFileIndexLow;
            }

            internal bool VerifyPinnedRootUnchanged()
            {
                if (string.IsNullOrEmpty(CanonicalRootPath)) return false;

                // R10-H8: If the configured cache-root symlink/junction was retargeted from A to B while A still
                // exists, abort immediately so inventory/publication NEVER lock A while acting on B!
                if (!string.IsNullOrEmpty(ConfiguredRootPath))
                {
                    string currentCanon = ReportWriter.ResolveCanonicalPath(ConfiguredRootPath);
                    var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (string.IsNullOrEmpty(currentCanon) || !string.Equals(currentCanon, CanonicalRootPath, cmp))
                        return false;
                }

                if (OperatingSystem.IsWindows())
                {
                    if (!_hasWinRootIdentity || _pinnedRootHandle == null || _pinnedRootHandle.IsInvalid || _pinnedRootHandle.IsClosed)
                        return false;
                    using var probeHandle = CreateFileW(
                        CanonicalRootPath,
                        FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                        IntPtr.Zero);
                    if (probeHandle.IsInvalid) return false;
                    if (!GetFileInformationByHandle(probeHandle, out var probeInfo) ||
                        (probeInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ||
                        (probeInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    {
                        return false;
                    }
                    string probeFinal = GetFinalWinPath(probeHandle);
                    return !string.IsNullOrEmpty(probeFinal) &&
                           MatchesWindowsRoot(probeFinal, probeInfo.VolumeSerialNumber, probeInfo.FileIndexHigh, probeInfo.FileIndexLow);
                }

                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                {
                    if (_unixRootFd < 0 || !_hasUnixRootIdentity)
                        return false;
                    if (!TryGetUnixOpenFlags(out int oRdOnly, out _, out _, out _, out int oNoFollow, out int oDirectory, out int oCloExec, out int atSymlinkNoFollow))
                        return false;
                    int probeFd = UnixOpen(CanonicalRootPath, oRdOnly | oDirectory | oNoFollow | oCloExec);
                    if (probeFd < 0) return false;
                    try
                    {
                        if (!TryGetUnixStat(probeFd, out uint mode, out _, out ulong dev, out ulong ino) ||
                            (mode & 0xF000u) != 0x4000u ||
                            dev != _unixRootDev ||
                            ino != _unixRootIno)
                        {
                            return false;
                        }
                    }
                    finally
                    {
                        try { UnixClose(probeFd); } catch { }
                    }
                    // R10-M10: Verify the lock filename inside the pinned root FD STILL refers to the locked
                    // regular file inode with strictly nlink == 1!
                    if (!TryGetUnixStatAt(_unixRootFd, LockFileName, atSymlinkNoFollow, out uint lockMode, out ulong lockNlink, out ulong lockDev, out ulong lockIno) ||
                        (lockMode & 0xF000u) != 0x8000u ||
                        lockNlink != 1 ||
                        lockDev != _unixLockDev ||
                        lockIno != _unixLockIno)
                    {
                        return false;
                    }
                    return true;
                }
                return true;
            }

            public void Dispose()
            {
                try { LockStream?.Dispose(); } catch { }
                var rh = Interlocked.Exchange(ref _pinnedRootHandle, null);
                try { rh?.Dispose(); } catch { }
                int ufd = Interlocked.Exchange(ref _unixRootFd, -1);
                if (ufd >= 0) { try { UnixClose(ufd); } catch { } }
            }
        }

        public static long ReadLockGeneration(FileStream lockStream)
        {
            if (lockStream == null) return -1;
            try
            {
                long len = lockStream.Length;
                if (len == 0) return 0;
                // R9-L2: Strictly require the 16-byte MPPLOCK1 header + nonnegative 64-bit generation
                // (never accepting arbitrary 8-byte unrelated files as legacy lock files!).
                if (len == 16)
                {
                    lockStream.Position = 0;
                    Span<byte> buf = stackalloc byte[16];
                    int read = 0;
                    while (read < 16)
                    {
                        int n = lockStream.Read(buf.Slice(read));
                        if (n <= 0) return -1;
                        read += n;
                    }
                    if (!buf.Slice(0, 8).SequenceEqual(LockMagic)) return -1;
                    long gen = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(8, 8));
                    return gen >= 0 ? gen : -1;
                }
                return -1;
            }
            catch
            {
                return -1;
            }
        }

        public static long IncrementLockGeneration(FileStream lockStream)
        {
            if (lockStream == null) return -1;
            try
            {
                long cur = ReadLockGeneration(lockStream);
                if (cur < 0) return -1;
                // R10-L5: Roll over long.MaxValue to 1 (strictly positive, never overflowing negative!).
                long next = cur == long.MaxValue ? 1L : cur + 1;
                Span<byte> buf = stackalloc byte[16];
                LockMagic.CopyTo(buf.Slice(0, 8));
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(buf.Slice(8, 8), next);
                lockStream.Position = 0;
                lockStream.Write(buf);
                if (lockStream.Length != 16) lockStream.SetLength(16);
                lockStream.Flush();
                return next;
            }
            catch
            {
                return -1;
            }
        }

        public static CacheRootLockHandle AcquireCacheRootLock(string cacheRootDir, int timeoutMs = 15000)
        {
            if (string.IsNullOrWhiteSpace(cacheRootDir)) return null;
            string configuredRoot = Path.GetFullPath(cacheRootDir);
            string canonRoot = ReportWriter.ResolveCanonicalPath(configuredRoot);
            if (string.IsNullOrEmpty(canonRoot)) return null;
            if (File.Exists(canonRoot)) return null;
            Directory.CreateDirectory(canonRoot);

            if (OperatingSystem.IsWindows())
            {
                return AcquireWindowsPinnedRootLock(configuredRoot, canonRoot, timeoutMs);
            }
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                return AcquireUnixPinnedRootLock(configuredRoot, canonRoot, timeoutMs);
            }

            string lockPath = Path.Combine(canonRoot, LockFileName);
            var sw = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    var fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    if (!ValidateLockFileShape(fs))
                    {
                        fs.Dispose();
                        return null;
                    }
                    return new CacheRootLockHandle(fs, configuredRootPath: configuredRoot, canonicalRootPath: canonRoot);
                }
                catch (IOException) when (sw.ElapsedMilliseconds < timeoutMs)
                {
                    Thread.Sleep(15);
                }
            }
        }

        private static bool ValidateLockFileShape(FileStream fs)
        {
            try
            {
                long len = fs.Length;
                if (len == 0) return true;
                if (len == 16)
                {
                    return ReadLockGeneration(fs) >= 0;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static CacheRootLockHandle AcquireWindowsPinnedRootLock(string configuredRoot, string canonRoot, int timeoutMs)
        {
            // R8-H8: Keep the verified non-reparse root directory handle pinned (no FILE_SHARE_DELETE)
            // for the entire lock acquisition and publication lifetime, and open/validate the lock leaf
            // with FILE_FLAG_OPEN_REPARSE_POINT + exact GetFinalWinPath containment + link/shape checks!
            var rootHandle = CreateFileW(
                canonRoot,
                FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                IntPtr.Zero);
            if (rootHandle.IsInvalid)
            {
                rootHandle.Dispose();
                return null;
            }

            try
            {
                if (!GetFileInformationByHandle(rootHandle, out var rootInfo) ||
                    (rootInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ||
                    (rootInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    rootHandle.Dispose();
                    return null;
                }
                string finalRoot = GetFinalWinPath(rootHandle);
                if (string.IsNullOrEmpty(finalRoot) || !string.Equals(finalRoot, canonRoot, StringComparison.OrdinalIgnoreCase))
                {
                    rootHandle.Dispose();
                    return null;
                }

                string expectedLockFinalPath = Path.Combine(finalRoot, LockFileName);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    var lockHandle = CreateFileW(
                        expectedLockFinalPath,
                        GENERIC_READ | GENERIC_WRITE,
                        0, // Exclusive lock
                        IntPtr.Zero,
                        OPEN_ALWAYS,
                        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OPEN_REPARSE_POINT,
                        IntPtr.Zero);
                    if (lockHandle.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        lockHandle.Dispose();
                        if ((err == ERROR_SHARING_VIOLATION || err == ERROR_LOCK_VIOLATION) && sw.ElapsedMilliseconds < timeoutMs)
                        {
                            Thread.Sleep(15);
                            continue;
                        }
                        rootHandle.Dispose();
                        return null;
                    }

                    if (!GetFileInformationByHandle(lockHandle, out var lockInfo) ||
                        (lockInfo.FileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) != 0 ||
                        lockInfo.NumberOfLinks > 1)
                    {
                        lockHandle.Dispose();
                        rootHandle.Dispose();
                        return null;
                    }
                    string finalLock = GetFinalWinPath(lockHandle);
                    if (string.IsNullOrEmpty(finalLock) ||
                        !string.Equals(finalLock, expectedLockFinalPath, StringComparison.OrdinalIgnoreCase))
                    {
                        lockHandle.Dispose();
                        rootHandle.Dispose();
                        return null;
                    }

                    FileStream fs = null;
                    try
                    {
                        fs = new FileStream(lockHandle, FileAccess.ReadWrite);
                        if (!ValidateLockFileShape(fs))
                        {
                            fs.Dispose();
                            rootHandle.Dispose();
                            return null;
                        }
                        var result = new CacheRootLockHandle(
                            fs,
                            rootHandle,
                            configuredRootPath: configuredRoot,
                            canonicalRootPath: finalRoot,
                            winRootVolumeSerial: rootInfo.VolumeSerialNumber,
                            winRootFileIndexHigh: rootInfo.FileIndexHigh,
                            winRootFileIndexLow: rootInfo.FileIndexLow,
                            hasWinRootIdentity: true);
                        rootHandle = null; // Ownership transferred to CacheRootLockHandle
                        if (!result.VerifyPinnedRootUnchanged())
                        {
                            result.Dispose();
                            return null;
                        }
                        return result;
                    }
                    catch
                    {
                        try { fs?.Dispose(); } catch { }
                        try { if (fs == null) lockHandle.Dispose(); } catch { }
                        rootHandle?.Dispose();
                        return null;
                    }
                }
            }
            catch
            {
                rootHandle?.Dispose();
                return null;
            }
        }

        private static CacheRootLockHandle AcquireUnixPinnedRootLock(string configuredRoot, string canonRoot, int timeoutMs)
        {
            // R10-M7: Explicitly verify supported process architecture before issuing any Unix open/stat flags.
            if (!TryGetUnixOpenFlags(out int oRdOnly, out _, out int oCreat, out _, out int oNoFollow, out int oDirectory, out int oCloExec, out int atSymlinkNoFollow))
                return null;
            const int oRdWr = 0x0002;
            const int LOCK_EX = 2;
            const int LOCK_NB = 4;
            int rootFd = UnixOpen(canonRoot, oRdOnly | oDirectory | oNoFollow | oCloExec);
            if (rootFd < 0) return null;

            int lockFd = -1;
            try
            {
                // R9-M5: Record verified (dev, ino) of the pinned root directory FD so publication can detect rotation.
                if (!TryGetUnixStat(rootFd, out uint rootMode, out _, out ulong rootDev, out ulong rootIno) ||
                    (rootMode & 0xF000u) != 0x4000u)
                {
                    UnixClose(rootFd);
                    return null;
                }

                // R10-M10: Serialize on the pinned root directory FD FIRST so mutual exclusion survives even if
                // an external cleanup task unlinks .certifier-publish.lock!
                var sw = Stopwatch.StartNew();
                while (UnixFlock(rootFd, LOCK_EX | LOCK_NB) != 0)
                {
                    if (sw.ElapsedMilliseconds >= timeoutMs)
                    {
                        UnixClose(rootFd);
                        return null;
                    }
                    Thread.Sleep(15);
                }

                int openFlags = oRdWr | oCreat | oNoFollow | oCloExec;
                lockFd = (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                    ? UnixOpenAtCreateMacArm64(rootFd, LockFileName, openFlags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x180u)
                    : UnixOpenAtCreate(rootFd, LockFileName, openFlags, 0x180u /* 0600 */);
                if (lockFd < 0)
                {
                    UnixClose(rootFd);
                    return null;
                }

                // R9-M5 + R10-M10: Require regular file with STRICTLY nlink == 1 (rejecting unlinked 0 and hard-linked > 1)!
                if (!TryGetUnixStat(lockFd, out uint lockMode, out ulong lockNlink, out ulong lockDev, out ulong lockIno) ||
                    (lockMode & 0xF000u) != 0x8000u ||
                    lockNlink != 1)
                {
                    UnixClose(lockFd);
                    UnixClose(rootFd);
                    return null;
                }

                while (UnixFlock(lockFd, LOCK_EX | LOCK_NB) != 0)
                {
                    if (sw.ElapsedMilliseconds >= timeoutMs)
                    {
                        UnixClose(lockFd);
                        UnixClose(rootFd);
                        return null;
                    }
                    Thread.Sleep(15);
                }

                // R10-M10: Verify LockFileName inside rootFd still names the exact locked inode!
                if (!TryGetUnixStatAt(rootFd, LockFileName, atSymlinkNoFollow, out uint atMode, out ulong atNlink, out ulong atDev, out ulong atIno) ||
                    (atMode & 0xF000u) != 0x8000u ||
                    atNlink != 1 ||
                    atDev != lockDev ||
                    atIno != lockIno)
                {
                    UnixClose(lockFd);
                    UnixClose(rootFd);
                    return null;
                }

                var sfh = new SafeFileHandle((IntPtr)lockFd, ownsHandle: true);
                lockFd = -1; // Owned by SafeFileHandle / FileStream
                var fs = new FileStream(sfh, FileAccess.ReadWrite);
                if (!ValidateLockFileShape(fs))
                {
                    fs.Dispose();
                    UnixClose(rootFd);
                    return null;
                }
                int ownedRootFd = rootFd;
                rootFd = -1;
                var result = new CacheRootLockHandle(
                    fs,
                    null,
                    ownedRootFd,
                    configuredRootPath: configuredRoot,
                    canonicalRootPath: canonRoot,
                    unixRootDev: rootDev,
                    unixRootIno: rootIno,
                    unixLockDev: lockDev,
                    unixLockIno: lockIno,
                    hasUnixRootIdentity: true);
                if (!result.VerifyPinnedRootUnchanged())
                {
                    result.Dispose();
                    return null;
                }
                return result;
            }
            catch
            {
                if (lockFd >= 0) { try { UnixClose(lockFd); } catch { } }
                if (rootFd >= 0) { try { UnixClose(rootFd); } catch { } }
                return null;
            }
        }

        public static bool TryWriteAtomicallyInsideRoot(
            string savePath,
            byte[] bytes,
            string cacheRootDir,
            CacheRootLockHandle pinnedLock = null)
        {
            if (string.IsNullOrWhiteSpace(savePath) || bytes == null) return false;

            // R10-H8: When caller supplies a pinned root lock, verify the configured root has NOT been
            // retargeted and bind publication strictly to pinnedLock.CanonicalRootPath!
            if (pinnedLock != null)
            {
                if (!pinnedLock.VerifyPinnedRootUnchanged())
                {
                    Console.Error.WriteLine($"WARN: Aborting cache write because pinned cache root changed: {savePath}");
                    return false;
                }
            }

            string baseRoot;
            string[] intermediateDirs;
            string leafName;

            if (!string.IsNullOrWhiteSpace(cacheRootDir))
            {
                string effectiveRoot = (pinnedLock != null && !string.IsNullOrEmpty(pinnedLock.CanonicalRootPath))
                    ? pinnedLock.CanonicalRootPath
                    : cacheRootDir;
                if (!Program.IsCacheTargetInsideCacheRoot(savePath, effectiveRoot))
                {
                    Console.Error.WriteLine($"WARN: Refusing to write cache file outside cache root: {savePath}");
                    return false;
                }

                string canonRoot = ReportWriter.ResolveCanonicalPath(effectiveRoot);
                if (pinnedLock != null && !string.IsNullOrEmpty(pinnedLock.CanonicalRootPath))
                {
                    var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    if (!string.Equals(canonRoot, pinnedLock.CanonicalRootPath, cmp))
                    {
                        Console.Error.WriteLine($"WARN: Refusing to write cache file because root diverged from pinned lock: {savePath}");
                        return false;
                    }
                }
                string canonTarget = ReportWriter.ResolveCanonicalPath(savePath);
                if (string.IsNullOrEmpty(canonRoot) || string.IsNullOrEmpty(canonTarget) ||
                    string.Equals(canonTarget, canonRoot, StringComparison.Ordinal) ||
                    !ReportWriter.IsNormalizedPathInsideDirectory(canonTarget, canonRoot, Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    Console.Error.WriteLine($"WARN: Refusing to write cache file outside cache root: {savePath}");
                    return false;
                }

                string rel = canonTarget.Substring(canonRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string[] segments = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length == 0) return false;
                for (int i = 0; i < segments.Length; i++)
                {
                    if (segments[i] == "." || segments[i] == "..") return false;
                }

                baseRoot = canonRoot;
                leafName = segments[segments.Length - 1];
                intermediateDirs = new string[segments.Length - 1];
                if (intermediateDirs.Length > 0) Array.Copy(segments, 0, intermediateDirs, 0, intermediateDirs.Length);
            }
            else
            {
                string fullTarget = Path.GetFullPath(savePath);
                string parent = Path.GetDirectoryName(fullTarget);
                leafName = Path.GetFileName(fullTarget);
                if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(leafName) || leafName == "." || leafName == "..")
                    return false;
                Directory.CreateDirectory(parent);
                baseRoot = ReportWriter.ResolveCanonicalPath(parent);
                intermediateDirs = Array.Empty<string>();
            }

            try
            {
                if (OperatingSystem.IsWindows())
                    return TryWriteWindowsPinned(baseRoot, intermediateDirs, leafName, bytes, pinnedLock);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                    return TryWriteUnixPinned(baseRoot, intermediateDirs, leafName, bytes, pinnedLock);

                return TryWriteFallback(baseRoot, intermediateDirs, leafName, bytes);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"WARN: Failed to write cache file {savePath}: {ex.Message}");
                return false;
            }
        }

        private static bool TryWriteFallback(string baseRoot, string[] intermediateDirs, string leafName, byte[] bytes)
        {
            string dir = baseRoot;
            for (int i = 0; i < intermediateDirs.Length; i++)
            {
                dir = Path.Combine(dir, intermediateDirs[i]);
                Directory.CreateDirectory(dir);
            }
            string target = Path.Combine(dir, leafName);
            string tmp = Path.Combine(dir, leafName + ".tmp." + Guid.NewGuid().ToString("N"));
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }
                File.Move(tmp, target, overwrite: true);
                return true;
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        // ---------------------------------------------------------------------
        // Windows implementation: kernel-pinned directory handles (no FILE_SHARE_DELETE)
        // ---------------------------------------------------------------------
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_READ_ATTRIBUTES = 0x0080;
        private const uint SYNCHRONIZE = 0x00100000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint OPEN_ALWAYS = 4;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
        private const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400;
        private const int ERROR_SHARING_VIOLATION = 32;
        private const int ERROR_LOCK_VIOLATION = 33;

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char[] lpszFilePath, uint cchFilePath, uint dwFlags);

        private static string GetFinalWinPath(SafeFileHandle handle)
        {
            var buf = new char[1024];
            uint len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
            if (len == 0) return null;
            if (len >= buf.Length)
            {
                buf = new char[len + 2];
                len = GetFinalPathNameByHandleW(handle, buf, (uint)buf.Length, 0);
                if (len == 0 || len >= buf.Length) return null;
            }
            string raw = new string(buf, 0, (int)len);
            if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                raw = @"\\" + raw.Substring(8);
            else if (raw.StartsWith(@"\\?\", StringComparison.Ordinal))
                raw = raw.Substring(4);
            if (raw.Length >= 2 && raw[1] == ':')
                raw = char.ToUpperInvariant(raw[0]) + raw.Substring(1);
            string pathRoot = Path.GetPathRoot(raw) ?? string.Empty;
            return raw.Length > pathRoot.Length ? raw.TrimEnd('\\') : raw;
        }

        private static bool TryWriteWindowsPinned(
            string baseRoot,
            string[] intermediateDirs,
            string leafName,
            byte[] bytes,
            CacheRootLockHandle pinnedLock = null)
        {
            var pinnedHandles = new List<SafeFileHandle>(intermediateDirs.Length + 1);
            string tmpPath = null;
            try
            {
                if (pinnedLock != null && !pinnedLock.VerifyPinnedRootUnchanged()) return false;
                if (pinnedLock == null) Directory.CreateDirectory(baseRoot);
                // R7-M10 + R10-H8: Open root WITHOUT following reparse points and verify final handle path AND
                // exact (VolumeSerialNumber, FileIndexHigh, FileIndexLow) match pinnedLock!
                var rootHandle = CreateFileW(
                    baseRoot,
                    FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, // intentionally omit FILE_SHARE_DELETE
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                    IntPtr.Zero);
                if (rootHandle.IsInvalid) return false;
                pinnedHandles.Add(rootHandle);

                if (!GetFileInformationByHandle(rootHandle, out var rootInfo) ||
                    (rootInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ||
                    (rootInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                {
                    return false;
                }
                string curDir = GetFinalWinPath(rootHandle);
                if (string.IsNullOrEmpty(curDir) || !string.Equals(curDir, baseRoot, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (pinnedLock != null && !pinnedLock.MatchesWindowsRoot(curDir, rootInfo.VolumeSerialNumber, rootInfo.FileIndexHigh, rootInfo.FileIndexLow))
                    return false;

                for (int i = 0; i < intermediateDirs.Length; i++)
                {
                    string seg = intermediateDirs[i];
                    string nextPath = Path.Combine(curDir, seg);
                    if (!Directory.Exists(nextPath))
                    {
                        if (File.Exists(nextPath)) return false;
                        Directory.CreateDirectory(nextPath);
                    }

                    // Open WITHOUT following reparse points and WITHOUT FILE_SHARE_DELETE.
                    var segHandle = CreateFileW(
                        nextPath,
                        FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
                        IntPtr.Zero);
                    if (segHandle.IsInvalid) return false;
                    pinnedHandles.Add(segHandle);

                    if (!GetFileInformationByHandle(segHandle, out var segInfo) ||
                        (segInfo.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 ||
                        (segInfo.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0)
                    {
                        return false;
                    }

                    string segFinal = GetFinalWinPath(segHandle);
                    if (string.IsNullOrEmpty(segFinal) ||
                        !ReportWriter.IsNormalizedPathInsideDirectory(segFinal, curDir, '\\', StringComparison.Ordinal))
                    {
                        return false;
                    }
                    curDir = segFinal;
                }

                string targetPath = Path.Combine(curDir, leafName);
                if (Directory.Exists(targetPath)) return false;
                if (File.Exists(targetPath))
                {
                    var attrs = File.GetAttributes(targetPath);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) return false;
                }

                tmpPath = Path.Combine(curDir, leafName + ".tmp." + Guid.NewGuid().ToString("N"));
                using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }

                // R10-H8: Re-verify configured root alias right before atomic File.Move!
                if (pinnedLock != null && !pinnedLock.VerifyPinnedRootUnchanged())
                {
                    return false;
                }

                // Move occurs while every directory handle in the chain is kernel-pinned against rename/relink.
                File.Move(tmpPath, targetPath, overwrite: true);
                tmpPath = null;
                return true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"WARN: Pinned Windows cache write failed for {leafName}: {ex.Message}");
                return false;
            }
            finally
            {
                if (tmpPath != null)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                }
                for (int i = pinnedHandles.Count - 1; i >= 0; i--)
                {
                    try { pinnedHandles[i].Dispose(); } catch { }
                }
            }
        }

        // ---------------------------------------------------------------------
        // Unix implementation: openat(O_DIRECTORY | O_NOFOLLOW) + renameat
        // ---------------------------------------------------------------------
        private const int ENOENT_UNIX = 2;

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        private static extern int UnixOpen(string path, int flags);

        [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
        private static extern int UnixOpenAtDir(int dirfd, string path, int flags);

        [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
        private static extern int UnixOpenAtCreate(int dirfd, string path, int flags, uint mode);

        [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
        private static extern int UnixOpenAtCreateMacArm64(
            int dirfd, string path, int flags,
            IntPtr d3, IntPtr d4, IntPtr d5, IntPtr d6, IntPtr d7, uint mode);

        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        private static extern int UnixMkdirAt(int dirfd, string path, uint mode);

        [DllImport("libc", EntryPoint = "renameat", SetLastError = true)]
        private static extern int UnixRenameAt(int olddirfd, string oldpath, int newdirfd, string newpath);

        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        private static extern int UnixUnlinkAt(int dirfd, string path, int flags);

        [DllImport("libc", EntryPoint = "fchmod", SetLastError = true)]
        private static extern int UnixFchmod(int fd, uint mode);

        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        private static extern int UnixFlock(int fd, int operation);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        private static extern int UnixClose(int fd);

        [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
        private static extern int UnixFstatDefault(int fd, byte[] statBuf);

        [DllImport("libc", EntryPoint = "__fxstat", SetLastError = true)]
        private static extern int UnixFxstatLinux(int ver, int fd, byte[] statBuf);

        [DllImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
        private static extern int UnixFstatMacX64(int fd, byte[] statBuf);

        [DllImport("libc", EntryPoint = "fstatat", SetLastError = true)]
        private static extern int UnixFstatAtDefault(int dirfd, string path, byte[] statBuf, int flags);

        [DllImport("libc", EntryPoint = "__fxstatat", SetLastError = true)]
        private static extern int UnixFxstatAtLinux(int ver, int dirfd, string path, byte[] statBuf, int flags);

        [DllImport("libc", EntryPoint = "fstatat$INODE64", SetLastError = true)]
        private static extern int UnixFstatAtMacX64(int dirfd, string path, byte[] statBuf, int flags);

        private static bool TryDecodeUnixStatBuf(byte[] buf, out uint mode, out ulong nlink, out ulong dev, out ulong ino)
        {
            mode = 0;
            nlink = 0;
            dev = 0;
            ino = 0;
            var arch = RuntimeInformation.ProcessArchitecture;
            if (OperatingSystem.IsMacOS())
            {
                if (arch != Architecture.Arm64 && arch != Architecture.X64) return false;
                dev = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0, 4));
                mode = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(4, 2));
                nlink = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(buf.AsSpan(6, 2));
                ino = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8, 8));
                return true;
            }
            if (OperatingSystem.IsLinux())
            {
                if (arch == Architecture.Arm64)
                {
                    dev = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(0, 8));
                    ino = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8, 8));
                    mode = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(16, 4));
                    nlink = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(20, 4));
                    return true;
                }
                if (arch == Architecture.X64)
                {
                    dev = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(0, 8));
                    ino = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(8, 8));
                    nlink = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(buf.AsSpan(16, 8));
                    mode = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(24, 4));
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetUnixStat(int fd, out uint mode, out ulong nlink, out ulong dev, out ulong ino)
        {
            mode = 0;
            nlink = 0;
            dev = 0;
            ino = 0;
            if (fd < 0) return false;
            var arch = RuntimeInformation.ProcessArchitecture;
            var buf = new byte[256];
            int rc;
            if (OperatingSystem.IsMacOS())
            {
                if (arch == Architecture.Arm64) rc = UnixFstatDefault(fd, buf);
                else if (arch == Architecture.X64) rc = UnixFstatMacX64(fd, buf);
                else return false;
                return rc == 0 && TryDecodeUnixStatBuf(buf, out mode, out nlink, out dev, out ino);
            }
            if (OperatingSystem.IsLinux())
            {
                if (arch != Architecture.Arm64 && arch != Architecture.X64) return false;
                try
                {
                    rc = UnixFstatDefault(fd, buf);
                }
                catch (EntryPointNotFoundException)
                {
                    int ver = arch == Architecture.Arm64 ? 0 : 1;
                    rc = UnixFxstatLinux(ver, fd, buf);
                }
                return rc == 0 && TryDecodeUnixStatBuf(buf, out mode, out nlink, out dev, out ino);
            }
            return false;
        }

        private static bool TryGetUnixStatAt(int dirfd, string path, int flags, out uint mode, out ulong nlink, out ulong dev, out ulong ino)
        {
            mode = 0;
            nlink = 0;
            dev = 0;
            ino = 0;
            if (dirfd < 0 || string.IsNullOrEmpty(path)) return false;
            var arch = RuntimeInformation.ProcessArchitecture;
            var buf = new byte[256];
            int rc;
            if (OperatingSystem.IsMacOS())
            {
                if (arch == Architecture.Arm64) rc = UnixFstatAtDefault(dirfd, path, buf, flags);
                else if (arch == Architecture.X64) rc = UnixFstatAtMacX64(dirfd, path, buf, flags);
                else return false;
                return rc == 0 && TryDecodeUnixStatBuf(buf, out mode, out nlink, out dev, out ino);
            }
            if (OperatingSystem.IsLinux())
            {
                if (arch != Architecture.Arm64 && arch != Architecture.X64) return false;
                try
                {
                    rc = UnixFstatAtDefault(dirfd, path, buf, flags);
                }
                catch (EntryPointNotFoundException)
                {
                    int ver = arch == Architecture.Arm64 ? 0 : 1;
                    rc = UnixFxstatAtLinux(ver, dirfd, path, buf, flags);
                }
                return rc == 0 && TryDecodeUnixStatBuf(buf, out mode, out nlink, out dev, out ino);
            }
            return false;
        }

        // R10-M7: Select Unix open/stat flags strictly by ProcessArchitecture (never OSArchitecture!)
        // and fail closed on untested process ABIs (e.g., 32-bit ARM where O_DIRECTORY/O_NOFOLLOW differ).
        private static bool TryGetUnixOpenFlags(
            out int oRdOnly,
            out int oWrOnly,
            out int oCreat,
            out int oExcl,
            out int oNoFollow,
            out int oDirectory,
            out int oCloExec,
            out int atSymlinkNoFollow)
        {
            oRdOnly = 0x0000;
            oWrOnly = 0x0001;
            oCreat = oExcl = oNoFollow = oDirectory = oCloExec = atSymlinkNoFollow = 0;
            var arch = RuntimeInformation.ProcessArchitecture;
            if (OperatingSystem.IsMacOS())
            {
                if (arch != Architecture.X64 && arch != Architecture.Arm64) return false;
                oCreat = 0x0200;
                oExcl = 0x0800;
                oNoFollow = 0x0100;
                oDirectory = 0x100000;
                oCloExec = 0x1000000;
                atSymlinkNoFollow = 0x0020;
                return true;
            }
            if (OperatingSystem.IsLinux())
            {
                if (arch == Architecture.Arm64)
                {
                    oCreat = 0x0040;
                    oExcl = 0x0080;
                    oDirectory = 0x4000;
                    oNoFollow = 0x8000;
                    oCloExec = 0x80000;
                    atSymlinkNoFollow = 0x0100;
                    return true;
                }
                if (arch == Architecture.X64)
                {
                    oCreat = 0x0040;
                    oExcl = 0x0080;
                    oDirectory = 0x10000;
                    oNoFollow = 0x20000;
                    oCloExec = 0x80000;
                    atSymlinkNoFollow = 0x0100;
                    return true;
                }
            }
            return false;
        }

        private static bool TryWriteUnixPinned(
            string baseRoot,
            string[] intermediateDirs,
            string leafName,
            byte[] bytes,
            CacheRootLockHandle pinnedLock = null)
        {
            if (!TryGetUnixOpenFlags(out int oRdOnly, out int oWrOnly, out int oCreat, out int oExcl, out int oNoFollow, out int oDirectory, out int oCloExec, out _))
                return false;

            int curFd;
            bool ownsCurFd;
            // R9-M5 + R10-H8: When caller holds a pinned CacheRootLockHandle, NEVER fall back to reopening
            // by pathname — require exact CanonicalRootPath match, valid root/lock invariants, and traverse
            // strictly from pinnedLock.UnixRootFd!
            if (pinnedLock != null)
            {
                if (pinnedLock.UnixRootFd < 0 ||
                    !string.Equals(pinnedLock.CanonicalRootPath, baseRoot, StringComparison.Ordinal) ||
                    !pinnedLock.VerifyPinnedRootUnchanged())
                {
                    return false;
                }
                curFd = pinnedLock.UnixRootFd;
                ownsCurFd = false;
            }
            else
            {
                Directory.CreateDirectory(baseRoot);
                // R7-M10: Refuse symlink-redirected cache roots on Unix as well as child segments.
                curFd = UnixOpen(baseRoot, oRdOnly | oDirectory | oNoFollow | oCloExec);
                if (curFd < 0) return false;
                ownsCurFd = true;
            }

            string tmpName = null;
            try
            {
                for (int i = 0; i < intermediateDirs.Length; i++)
                {
                    string seg = intermediateDirs[i];
                    int nextFd = UnixOpenAtDir(curFd, seg, oRdOnly | oDirectory | oNoFollow | oCloExec);
                    if (nextFd < 0 && Marshal.GetLastPInvokeError() == ENOENT_UNIX)
                    {
                        if (UnixMkdirAt(curFd, seg, 0x1EDu /* 0755 */) == 0)
                        {
                            nextFd = UnixOpenAtDir(curFd, seg, oRdOnly | oDirectory | oNoFollow | oCloExec);
                        }
                    }
                    if (nextFd < 0) return false;
                    if (ownsCurFd) UnixClose(curFd);
                    curFd = nextFd;
                    ownsCurFd = true;
                }

                tmpName = leafName + ".tmp." + Guid.NewGuid().ToString("N");
                int createFlags = oWrOnly | oCreat | oExcl | oNoFollow | oCloExec;
                int tmpFd = (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                    ? UnixOpenAtCreateMacArm64(curFd, tmpName, createFlags, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x1A4u)
                    : UnixOpenAtCreate(curFd, tmpName, createFlags, 0x1A4u /* 0644 */);
                if (tmpFd < 0)
                {
                    tmpName = null;
                    return false;
                }

                UnixFchmod(tmpFd, 0x1A4u /* 0644 */);
                using (var sfh = new SafeFileHandle((IntPtr)tmpFd, ownsHandle: true))
                using (var fs = new FileStream(sfh, FileAccess.Write))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                }

                if (pinnedLock != null && pinnedLock.UnixRootFd >= 0 && !pinnedLock.VerifyPinnedRootUnchanged())
                {
                    UnixUnlinkAt(curFd, tmpName, 0);
                    tmpName = null;
                    return false;
                }

                // Atomically replace leafName inside the EXACT SAME pinned directory FD.
                if (UnixRenameAt(curFd, tmpName, curFd, leafName) != 0)
                {
                    UnixUnlinkAt(curFd, tmpName, 0);
                    tmpName = null;
                    return false;
                }

                tmpName = null;
                return true;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"WARN: Pinned Unix cache write failed for {leafName}: {ex.Message}");
                return false;
            }
            finally
            {
                if (tmpName != null)
                {
                    try { UnixUnlinkAt(curFd, tmpName, 0); } catch { }
                }
                if (ownsCurFd && curFd >= 0)
                {
                    try { UnixClose(curFd); } catch { }
                }
            }
        }
    }
}
