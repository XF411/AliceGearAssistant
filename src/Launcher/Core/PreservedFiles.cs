using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace AliceGearAssistant.Launcher
{
    /// <summary>安装或还原会替换已变化的文件时，先把当前内容放在插件目录外。仅撤销本次新建且原件仍在的副本。</summary>
    sealed class PreservedFiles
    {
        const string Folder = "AliceGearAssistant-保留";
        readonly string root;
        readonly Dictionary<string, string> plan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> copied = new List<string>();
        bool created;

        public PreservedFiles(string game) { root = game; }

        public string Notice => plan.Count == 0 ? "" : "。这些文件和安装时不一样，已另外保存一份：" + Environment.NewLine +
            string.Join(Environment.NewLine, plan.Select(p => Target(p.Key, p.Value)));

        string Target(string name, string hash) =>
            SavedName(root, Path.Combine(Folder, Path.GetFileName(name) + "."), hash, ".saved");

        // 部分 Windows 环境的换名仍受 MAX_PATH 限制。仅缩短显示的后缀，
        // 已有文件碰撞、复制后和回滚仍一律以完整 SHA-256 逐项校验。
        public static string SavedName(string root, string prefix, string hash, string suffix = "")
        {
            var full = prefix + hash + suffix;
            return Path.Combine(root, full).Length < 255 ? full : prefix + hash.Substring(0, 24) + suffix;
        }

        string At(string name) => Path.Combine(root, name);

        static string Digest(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        public void Add(string name, string hash) { plan[name] = hash; }

        // 完整写入、落盘并复核后才占用最终名称。空间不足不能留下挡住下一次恢复的半份备份。
        public static void CopyVerified(string sourceFile, string destination, string hash)
        {
            var part = Path.Combine(Path.GetDirectoryName(destination), ".aga-" + Guid.NewGuid().ToString("N") + ".part");
            var created = false;
            try
            {
                using (var source = File.OpenRead(sourceFile))
                using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    source.CopyTo(output);
                    output.Flush(true);
                }
                if (Digest(part) != hash || Digest(sourceFile) != hash)
                    throw new UserError("文件在操作期间发生变化，请关闭占用程序后重试：" + sourceFile);
                File.Move(part, destination);
                created = false;
            }
            finally { if (created) File.Delete(part); }
        }

        public void Apply(Action commit)
        {
            if (plan.Count == 0) { commit(); return; }
            var folder = At(Folder);
            try
            {
                if (!Directory.Exists(folder)) { Directory.CreateDirectory(folder); created = true; }
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new UserError("保留目录不能是链接，请先检查 " + folder);
                foreach (var pair in plan)
                {
                    var name = pair.Key;
                    var dest = At(Target(name, pair.Value));
                    if (!File.Exists(dest))
                    {
                        CopyVerified(At(name), dest, pair.Value);
                        copied.Add(name);
                    }
                    if ((File.GetAttributes(dest) & FileAttributes.ReparsePoint) != 0 || Digest(dest) != pair.Value)
                        throw new UserError("另存位置已有不同内容，未覆盖：" + dest);
                }
                foreach (var pair in plan)
                    if (Digest(At(pair.Key)) != pair.Value) throw new UserError("当前文件已变化，请重新核对：" + pair.Key);
                commit();
            }
            catch
            {
                foreach (var name in copied)
                {
                    try
                    {
                        var hash = plan[name];
                        var dest = At(Target(name, hash));
                        if (Digest(At(name)) == hash && Digest(dest) == hash) File.Delete(dest);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                }
                if (created)
                {
                    try { Directory.Delete(folder); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                }
                throw;
            }
        }
    }
}
