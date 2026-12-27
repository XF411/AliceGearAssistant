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
            var originals = zh ? "Originals" : "originalHashes";
            if (data.ContainsKey(originals))
            {
                if (!(data[originals] is Dictionary<string, object> hashes)) throw new FormatException();
                foreach (var pair in hashes)
                {
                    if (!(pair.Value is string hash) || hash.Length != 64) throw new FormatException();
                    OriginalHashes.Add(pair.Key.Replace('/', '\\'), hash);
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
                if (ExistingPlugins.Count > 0) data["existingPlugins"] = ExistingPlugins;
                data.Remove("legacyZhLoader");
                data.Remove("legacyZhBackup");
                if (LegacyLoader.Count > 0) data["legacyZhLoader"] = LegacyLoader;
                if (LegacyBackup.Count > 0) data["legacyZhBackup"] = LegacyBackup;
            }
            if (chinese && SupportsPreserve && OriginalHashes.Count > 0) data["Originals"] = OriginalHashes;
            // 即使当前没有要保护的文件也要写空数组。另一方以字段是否存在区分能力。
            if (!chinese || SupportsPreserve) data[Key("preserve")] = Preserve.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return new JavaScriptSerializer().Serialize(data);
        }
    }
}
