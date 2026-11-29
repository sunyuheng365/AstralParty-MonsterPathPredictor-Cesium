using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace MonsterPathPredictor.ReplayCertifier
{
    internal interface IProtocolDecoder
    {
        dynamic TryDecode(string typeName, byte[] payload);
        dynamic TryDecode(string typeName, byte[] buffer, int offset, int length)
        {
            if (buffer == null || length <= 0 || offset < 0 || offset + length > buffer.Length) return null;
            if (offset == 0 && length == buffer.Length) return TryDecode(typeName, buffer);
            var slice = new byte[length];
            Buffer.BlockCopy(buffer, offset, slice, 0, length);
            return TryDecode(typeName, slice);
        }
    }

    /// <summary>
    /// Thread-safe reflection wrapper around game protobuf types loaded from a user-supplied Protocol directory.
    /// Avoids compile-time dependencies on Unity/game assemblies.
    /// </summary>
    internal sealed class ProtocolDecoder : IProtocolDecoder
    {
        private readonly Assembly _gameAsm;
        private readonly ConcurrentDictionary<string, (object Parser, MethodInfo ParseFromBytes, MethodInfo ParseFromSlice)> _cache = new(StringComparer.Ordinal);

        public ProtocolDecoder(string protocolDir)
        {
            if (string.IsNullOrWhiteSpace(protocolDir))
                throw new DirectoryNotFoundException("Protocol directory not specified.");

            string fullDir = Path.GetFullPath(protocolDir);
            if (!Directory.Exists(fullDir))
                throw new DirectoryNotFoundException("Protocol directory not found: " + fullDir);

            AssemblyLoadContext.Default.Resolving += (ctx, name) =>
            {
                if (name.Name == null || name.Name == "System.Runtime" || name.Name == "netstandard" ||
                    name.Name == "mscorlib" || name.Name.StartsWith("System.", StringComparison.Ordinal))
                    return null;
                var p = Path.Combine(fullDir, name.Name + ".dll");
                return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null;
            };

            string runtimeDll = Path.Combine(fullDir, "AstralParty.Runtime.dll");
            if (!File.Exists(runtimeDll))
                throw new FileNotFoundException("AstralParty.Runtime.dll not found in " + fullDir);

            _gameAsm = AssemblyLoadContext.Default.LoadFromAssemblyPath(runtimeDll);
        }

        private (object Parser, MethodInfo ParseFromBytes, MethodInfo ParseFromSlice) GetParserEntry(string typeName)
        {
            return _cache.GetOrAdd(typeName, tn =>
            {
                var t = _gameAsm.GetType(tn, throwOnError: true);
                var parser = t.GetProperty("Parser", BindingFlags.Public | BindingFlags.Static).GetValue(null);
                var pt = parser.GetType();
                var parseFromBytes = pt.GetMethod("ParseFrom", new[] { typeof(byte[]) });
                var parseFromSlice = pt.GetMethod("ParseFrom", new[] { typeof(byte[]), typeof(int), typeof(int) });
                return (parser, parseFromBytes, parseFromSlice);
            });
        }

        public dynamic TryDecode(string typeName, byte[] payload)
        {
            if (payload == null || payload.Length == 0) return null;
            try
            {
                var entry = GetParserEntry(typeName);
                return entry.ParseFromBytes.Invoke(entry.Parser, new object[] { payload });
            }
            catch
            {
                return null;
            }
        }

        public dynamic TryDecode(string typeName, byte[] buffer, int offset, int length)
        {
            if (buffer == null || length <= 0 || offset < 0 || offset + length > buffer.Length) return null;
            try
            {
                var entry = GetParserEntry(typeName);
                if (entry.ParseFromSlice != null)
                {
                    return entry.ParseFromSlice.Invoke(entry.Parser, new object[] { buffer, offset, length });
                }
                if (offset == 0 && length == buffer.Length)
                {
                    return entry.ParseFromBytes.Invoke(entry.Parser, new object[] { buffer });
                }
                var copy = new byte[length];
                Buffer.BlockCopy(buffer, offset, copy, 0, length);
                return entry.ParseFromBytes.Invoke(entry.Parser, new object[] { copy });
            }
            catch
            {
                return null;
            }
        }
    }
}
