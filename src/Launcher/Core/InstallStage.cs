using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    /// <summary>先原子发布本次写入计划，再暂存载荷。仅本次随机标识对应的分片可以在中断后清理。</summary>
    sealed class InstallStage
    {
        const string Format = "AGA2|";
        readonly string directory;
        readonly Dictionary<string, string> parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly byte[] bytes;

        public string[] Lines { get; }
        public bool Legacy => directory == null;
        public string Part(string name) => parts[name];

        InstallStage(string journal, string[] lines, string token, string legacySuffix)
        {
            Lines = lines;
            if (token != null)
            {
                directory = Path.GetDirectoryName(journal);
                var body = string.Join("\n", lines);
                var payload = new UTF8Encoding(false);
                var content = token + "\n" + body;
                using (var sha = SHA256.Create())
                {
                    var stamp = BitConverter.ToString(sha.ComputeHash(payload.GetBytes(content))).Replace("-", "");
                    bytes = payload.GetBytes(Format + token + "|" + stamp + "\n" + body);
                }
            }
            for (var i = 0; i < lines.Length; i++)
            {
                var name = lines[i].Split('|')[0];
                if (parts.ContainsKey(name)) throw Invalid();
                parts.Add(name, Legacy ? name + legacySuffix : Path.Combine(directory, ".aga-" + token + "." + i + ".part"));
            }
        }

        public static InstallStage Create(string journal, IEnumerable<string> entries) =>
            new InstallStage(journal, entries.ToArray(), Guid.NewGuid().ToString("N"), null);

        public static InstallStage Read(string root, string journal, string legacySuffix)
        {
            var path = Path.Combine(root, journal);
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0) throw Invalid();
            if (!lines[0].StartsWith(Format, StringComparison.Ordinal))
                return new InstallStage(journal, lines, null, legacySuffix);
            var header = lines[0].Split('|');
            if (header.Length != 3 || !Guid.TryParseExact(header[1], "N", out var id)) throw Invalid();
            var stage = new InstallStage(journal, lines.Skip(1).ToArray(), id.ToString("N"), null);
            if (!stage.bytes.SequenceEqual(File.ReadAllBytes(path))) throw Invalid();
            return stage;
        }

        public static UserError Invalid() => new UserError("助手的更新记录 installed.json.aga-transaction 和文件对不上，这次没有改动任何文件。请保留当前目录，把这个窗口截图发给提供安装包的人。");

        public void Publish(string root, string journal)
        {
            var target = Path.Combine(root, journal);
            var temp = Path.Combine(root, directory, ".aga-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                File.Move(temp, target);
                created = false;
            }
            finally { if (created) File.Delete(temp); }
        }
    }
}
