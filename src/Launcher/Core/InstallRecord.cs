using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace AliceGearAssistant.Launcher
{
    /// <summary>两套工具使用不同的大小写。交接只合并引导清单，保留对方的 Previous 及未知字段。</summary>
    sealed class InstallRecord
    {
        readonly Dictionary<string, object> data;
        readonly bool chinese;
        string Key(string name) => chinese ? char.ToUpperInvariant(name[0]) + name.Substring(1) : name;
        public string Version { get; set; }
        public List<string> Loader { get; }
        public List<string> Plugin { get; }
        public List<string> Backup { get; }
        public bool PreviousDll { get; set; }
        public bool CreatedLog { get; set; }
        public bool Restoring { get => data.Flag("restoring"); set { if (value) data["restoring"] = true; else data.Remove("restoring"); } }
        public string AssistantLogStamp { get => data.Text("assistantLogStamp"); set => data["assistantLogStamp"] = value; }
        public string PreviousHash { get; set; }
        public Dictionary<string, string> OriginalHashes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> InstalledHashes { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool HasInstalledHashes => data.ContainsKey(Key("installedHashes"));
        public List<string> ExistingPlugins { get; }
        public bool SupportsPreserve => data.ContainsKey(Key("preserve"));
        public List<string> Preserve { get; }
        public List<string> LegacyLoader { get; set; }
        public List<string> LegacyBackup { get; set; }

        public InstallRecord() : this(new Dictionary<string, object>(), false, true) { }

        InstallRecord(Dictionary<string, object> values, bool zh, bool empty)
        {
            data = values;
            chinese = zh;
            Version = data.Text(Key("version"));
            if (!empty && string.IsNullOrWhiteSpace(Version)) throw new FormatException();
            Loader = ReadList("loader");
            Plugin = ReadList("plugin");
            Backup = ReadList("backup");
            PreviousDll = data.Flag("previousDll");
            CreatedLog = data.Flag("createdLog");
            PreviousHash = data.Text("previousHash");
            ReadHashes(zh ? "Originals" : "originalHashes", OriginalHashes);
            ReadHashes(Key("installedHashes"), InstalledHashes);

            void ReadHashes(string key, Dictionary<string, string> output)
            {
                if (!data.ContainsKey(key)) return;
                if (!(data[key] is Dictionary<string, object> hashes)) throw new FormatException();
                foreach (var pair in hashes)
                {
                    if (!(pair.Value is string hash) || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new FormatException();
                    output.Add(pair.Key.Replace('/', '\\'), hash.ToUpperInvariant());
                }
            }
            ExistingPlugins = !zh && data.ContainsKey("existingPlugins") ? ReadList("existingPlugins") : new List<string>();
            Preserve = SupportsPreserve ? ReadList("preserve").Select(f => f.Replace('/', '\\')).ToList() : new List<string>();
            LegacyLoader = data.ContainsKey("legacyZhLoader") ? ReadList("legacyZhLoader") : new List<string>();
            LegacyBackup = data.ContainsKey("legacyZhBackup") ? ReadList("legacyZhBackup") : new List<string>();

            List<string> ReadList(string key)
            {
                if (empty) return new List<string>();
                if (!(data.Get(Key(key)) is object[] items) || items.Any(x => !(x is string s) || string.IsNullOrWhiteSpace(s)))
                    throw new FormatException();
                return items.Cast<string>().Select(f => f.Replace('/', '\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        // 截断位置可能恰在内层对象的右花括号后。只识别语法损坏或完全空白，
        // 可解析但归属字段错误的记录不能跳过核验。
        public static bool Unreadable(string path)
        {
            var text = File.ReadAllText(path).Trim().Trim('\0').Trim();
            if (text.Length == 0 || !text.StartsWith("{") || !text.EndsWith("}")) return true;
            try
            {
                return new JavaScriptSerializer().DeserializeObject(text) is Dictionary<string, object> values
                    && values.Count == 0;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is FormatException)
            { return true; }
        }

        public static InstallRecord Read(string path, bool zh = false)
        {
            try
            {
                var values = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
                if (values == null) throw new FormatException();
                return new InstallRecord(values, zh, false);
            }
            catch (Exception e) when (e is FormatException || e is InvalidOperationException || e is ArgumentException)
            {
                throw new UserError((zh ? "汉化" : "助手") + "安装记录损坏，未覆盖。请保留目录并恢复 installed.json 备份后重试");
            }
        }

        // 清单字段按用途比较。保护项由调用方取并集，其他影响删除、覆盖及还原的证据必须一致。
        public bool SameOwnership(InstallRecord other, bool transferred = false)
        {
            bool Equal(IEnumerable<string> a, IEnumerable<string> b) =>
                new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

            return Version == other.Version && SupportsPreserve == other.SupportsPreserve
                && PreviousDll == other.PreviousDll && PreviousHash == other.PreviousHash
                && CreatedLog == other.CreatedLog && Restoring == other.Restoring
                && Equal(ExistingPlugins, other.ExistingPlugins)
                && Equal(LegacyLoader, other.LegacyLoader) && Equal(LegacyBackup, other.LegacyBackup)
                && Equal(Loader, transferred ? other.Loader.Concat(other.LegacyLoader) : other.Loader)
                && Equal(Backup, transferred ? other.Backup.Concat(other.LegacyBackup) : other.Backup)
                && HasInstalledHashes == other.HasInstalledHashes
                && InstalledHashes.Count == other.InstalledHashes.Count
                && InstalledHashes.All(p => other.InstalledHashes.TryGetValue(p.Key, out var hash) && p.Value == hash)
                && OriginalHashes.Count == other.OriginalHashes.Count
                && OriginalHashes.All(p => other.OriginalHashes.TryGetValue(p.Key, out var value)
                    && string.Equals(p.Value, value, StringComparison.OrdinalIgnoreCase));
        }

        public string ToJson()
        {
            data[Key("version")] = Version;
            data[Key("loader")] = Loader.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!chinese) data["plugin"] = Plugin;
            data[Key("backup")] = Backup.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!chinese)
            {
                if (CreatedLog) data["createdLog"] = true;
                if (PreviousDll)
                {
                    data["previousDll"] = true;
                    data["previousHash"] = PreviousHash;
                }
                if (OriginalHashes.Count > 0) data["originalHashes"] = OriginalHashes;
                else data.Remove("originalHashes");
                if (ExistingPlugins.Count > 0) data["existingPlugins"] = ExistingPlugins;
                data.Remove("legacyZhLoader");
                data.Remove("legacyZhBackup");
                if (LegacyLoader.Count > 0) data["legacyZhLoader"] = LegacyLoader;
                if (LegacyBackup.Count > 0) data["legacyZhBackup"] = LegacyBackup;
            }
            if (HasInstalledHashes || InstalledHashes.Count != 0) data[Key("installedHashes")] = InstalledHashes;
            if (chinese && SupportsPreserve && (OriginalHashes.Count > 0 || data.ContainsKey("Originals"))) data["Originals"] = OriginalHashes;
            // 即使当前没有要保护的文件也要写空数组。另一方以字段是否存在区分能力。
            if (!chinese || SupportsPreserve) data[Key("preserve")] = Preserve.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return new JavaScriptSerializer().Serialize(data);
        }
    }
}
