using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    /// <summary>只识别随包发过的相对路径和实际内容。版本号、文件名或内容单独都不够。</summary>
    static class BundledFiles
    {
        public const string LegacyConfig = "[UnityDoorstop]\r\nenabled=true\r\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\r\n";
        public static readonly Dictionary<string, byte[]> Loader = ReadLoader();
        static readonly Dictionary<string, string[]> history = Encoding.UTF8.GetString(Resource("known-files.txt"))
            .Split('\n').Where(l => l.Length > 65 && l[0] != '#')
            .Select(l => l.TrimEnd().Split(new[] { " # " }, StringSplitOptions.None))
            .ToDictionary(pair => pair[0].Replace('/', '\\'), pair => pair[1].Split('、'), StringComparer.OrdinalIgnoreCase);

        public static bool Historical(string path, byte[] data, string package) =>
            history.TryGetValue(Sha(data) + " " + path, out var names) && names.Any(n => n == package || n.StartsWith(package + "-", StringComparison.Ordinal));

        public static bool HistoricalChinesePath(string path) => path.StartsWith(@"BepInEx\plugins\AliceGearZhCN\", StringComparison.OrdinalIgnoreCase)
            && history.Keys.Any(key => string.Equals(key.Substring(65), path, StringComparison.OrdinalIgnoreCase));

        public static string Sha(byte[] data)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        public static bool Known(string path, byte[] data)
        {
            if (data.Length == 0) return false;
            path = path.Replace('/', '\\');
            if (Loader.TryGetValue(path, out var built) && built.SequenceEqual(data)) return true;
            if (string.Equals(path, @"BepInEx\plugins\AliceGearAssistant\AliceGearAssistant.dll", StringComparison.OrdinalIgnoreCase)
                && data.SequenceEqual(GameFolder.BundledPlugin)) return true;
            if (string.Equals(path, "doorstop_config.ini", StringComparison.OrdinalIgnoreCase) && data.SequenceEqual(Encoding.ASCII.GetBytes(LegacyConfig))) return true;
            return history.ContainsKey(Sha(data) + " " + path);
        }

        // 同一进程内重复装入同一批只读资源会抛 FileLoadException。首次读取后只缓存程序集名。
        static readonly Dictionary<string, string> identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static AssemblyName Identity(string path)
        {
            lock (identities)
            {
                if (!identities.TryGetValue(path, out var name))
                    identities[path] = name = Assembly.ReflectionOnlyLoad(Loader[path]).GetName().FullName;
                return new AssemblyName(name);
            }
        }

        /// <summary>检查玩家已有的组件。只查程序集清单，不执行里面的代码。</summary>
        public static bool Compatible(string path, string file)
        {
            try
            {
                var actual = AssemblyName.GetAssemblyName(file);
                var expected = Identity(path);
                if ((expected.Name == "BepInEx" || expected.Name == "BepInEx.Preloader") && actual.Version.Major == 5 && actual.Version.Minor == 4)
                    expected.Version = actual.Version;
                return string.Equals(actual.FullName, expected.FullName, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is BadImageFormatException || error is FileLoadException) { return false; }
        }

        static Dictionary<string, byte[]> ReadLoader()
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var zip = new ZipArchive(new MemoryStream(Resource("loader.zip"))))
                foreach (var e in zip.Entries.Where(e => e.Name.Length > 0))
                    using (var from = e.Open())
                    using (var to = new MemoryStream())
                    {
                        from.CopyTo(to);
                        files.Add(e.FullName.Replace('/', '\\'), to.ToArray());
                    }
            return files;
        }

        static byte[] Resource(string name)
        {
            using (var from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var to = new MemoryStream()) { from.CopyTo(to); return to.ToArray(); }
        }
    }
}
