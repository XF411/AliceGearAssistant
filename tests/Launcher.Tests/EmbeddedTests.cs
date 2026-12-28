using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>从实际加载的成品按资源名回读，防止只核对了源码里的表或旁边的一份同名 DLL。</summary>
    static class EmbeddedTests
    {
        public static int Run(string partner)
        {
            var assembly = typeof(GameFolder).Assembly;
            var result = new Dictionary<string, object>();
            using (var hash = SHA256.Create())
            {
                string Digest(Stream stream) => BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                using (var stream = File.OpenRead(assembly.Location)) result["exe"] = Digest(stream);
                if (!string.IsNullOrEmpty(partner))
                {
                    var bytes = File.ReadAllBytes(partner);
                    var other = Assembly.ReflectionOnlyLoad(bytes);
                    using (var stream = new MemoryStream(bytes)) result["zhExe"] = Digest(stream);
                    using (var stream = other.GetManifestResourceStream("known-files.txt"))
                    {
                        if (stream == null || stream.Length == 0) return 1;
                        result["zhTable"] = Digest(stream);
                    }
                }
                foreach (var file in new[] { "known-files.txt", "plugin.dll", "loader.zip" })
                    using (var stream = assembly.GetManifestResourceStream(file))
                    {
                        if (stream == null || stream.Length == 0) return 1;
                        result[file] = Digest(stream);
                    }
            }
            result["version"] = Installer.Version;
            Console.WriteLine(Json.Write(result));
            return 0;
        }
    }
}
