using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    public enum LoaderState
    {
        /// <summary>没装 BepInEx。</summary>
        None,
        /// <summary>有 BepInEx 5，能用，不动它。</summary>
        Good,
        /// <summary>有 BepInEx 5，但缺文件或被关掉了，补齐就能用。</summary>
        Broken,
        /// <summary>有别的东西占着，不敢动。</summary>
        Conflict,
    }

    /// <summary>
    /// 把插件和它要的 BepInEx 装进游戏，或者卸掉。
    /// 安装前保留原件，安装记录与副本一同提交。清理时只认有依据且未改动的安装内容，运行时历史另留。
    /// 玩家自己的 BepInEx 能用就一个字节都不动；要补文件或打开它时，先把原文件留一份，卸载时放回去。
    /// </summary>
    public sealed class Installer
    {
        const string PluginDir = @"BepInEx\plugins\AliceGearAssistant", PluginDll = PluginDir + @"\AliceGearAssistant.dll", Runtime = PluginDir + @"\runtime", Record = PluginDir + @"\installed.json", Core = @"BepInEx\core\BepInEx.dll";
        const string ZhRecord = @"BepInEx\plugins\AliceGearZhCN\installed.json", ZhDll = @"BepInEx\plugins\AliceGearZhCN\AliceGearZhCN.dll";
        const string OldProxyHash = "CF9DD372CA0DDBE01153502C49F8F756197BB260001792FE766F6C0242DC7FC0";
        const string ZhMirror = ZhRecord + ".recovery", Pending = ZhRecord + ".aga-next";
        const string Proxy = "winhttp.dll", Config = "doorstop_config.ini", Log = @"BepInEx\LogOutput.log";
        const string Mirror = Record + ".recovery", Journal = Record + ".aga-transaction";
        const string Fresh = ".zhcn-new", Old = ".zhcn-old", Backup = ".zhcn-backup";
        const string AntiVirus = "有文件不见了，请查看杀毒软件的隔离区或保护历史记录。确认安装包来源可靠后再点“修复”。如果修复后又被移除，请先停下来，把提示截图发给提供安装包的人。";
        // 随包 5.4.23.6 的完整托管依赖（包括预加载器直接调用的 HarmonyXInterop）。
        static IEnumerable<string> Essentials => LoaderFiles.Keys.Where(k => k.StartsWith(@"BepInEx\core\", StringComparison.OrdinalIgnoreCase)
            && k.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        static readonly Dictionary<string, string> identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string ExpectedIdentity(string path)
        {
            lock (identities)
            {
                if (!identities.TryGetValue(path, out var fullName))
                    identities[path] = fullName = Assembly.ReflectionOnlyLoad(LoaderFiles[path]).GetName().FullName;
                return fullName;
            }
        }
        // BepInEx 运行后自己生成的，不在安装记录里
        static readonly string[] loaderLeftovers = { @"BepInEx\config\BepInEx.cfg", Log, @"BepInEx\cache\chainloader_typeloader.dat", @"BepInEx\cache\harmony_interop_cache.dat" };
        // 运行时要往里写的地方
        static readonly string[] writable = { @"BepInEx\config", @"BepInEx\cache", Runtime };

        public static string Version { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion.Split('+')[0];

        readonly string root;
        public string Notice { get; private set; } = "";
        readonly HashSet<string> missingHistory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string HistoryNotice => missingHistory.Count == 0 ? "" :
            "。没找到以前的日志或缓存备份，现在的文件已经保留，不影响使用。缺少的备份：" +
            string.Join("、", missingHistory.Select(f => f + Backup));
        bool oldInstallerOverwrite;
        bool adopting;
        InstallRecord recovered;
        Action discardPreparation;
        bool ActiveTransaction => discardPreparation == null && Has(Journal);
        readonly HashSet<string> restored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Installer(string root)
        {
            if (!GameFolder.IsGame(root)) throw new UserError("这个文件夹里没有游戏。要选 alice_main.exe 所在的文件夹");
            this.root = Path.GetFullPath(root).TrimEnd('\\', '/');
        }

        string At(string relative) => Path.Combine(root, relative);
        bool Has(string relative) => File.Exists(At(relative));
        /// <summary>在，而且不是断电留下的空文件。</summary>
        bool Filled(string relative) => Has(relative) && new FileInfo(At(relative)).Length > 0;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static bool In(IEnumerable<string> list, string path) => list.Contains(path, StringComparer.OrdinalIgnoreCase);

        // ───── 查看 ─────

        /// <summary>装着的版本，没装是 null。手动装的没有记录，算“未知版本”。只剩记录也算装着，这样才卸得掉。</summary>
        public string Installed => !Has(PluginDll) && !Has(Record) ? null : ReadRecord().Version ?? "未知版本";

        public LoaderState Loader(out string problem)
        {
            try { return Inspect(out problem); }
            catch (UserError e) { problem = e.Message; return LoaderState.Conflict; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problem = "安装目录被占用或无法读取，请关闭占用程序后重试：" + e.Message;
                return LoaderState.Conflict;
            }
        }

        LoaderState Inspect(out string problem, InstallRecord pending = null)
        {
            problem = null;
            CheckPartnerTransaction();
            if (Has(Pending)) throw new UserError("上次向汉化移交尚未完成，请先用新版助手重试卸载");
            if (pending == null && ActiveTransaction) return LoaderState.Broken;
            if (pending == null) CheckTemporaryFiles();
            var recovery = pending == null && NeedsRecovery();
            var record = pending ?? (recovery ? (Has(Mirror) ? RecoveryRecord() : new InstallRecord()) : ReadRecord());
            CheckVersion(record);
            // 修复入口也必须先检查冲突。缺清单、缺镜像和已有 DLL 都不能跳过。
            if (Has(@"BepInEx\core\BepInEx.Core.dll")) { problem = "游戏里装着 BepInEx 6，插件要用 BepInEx 5，两个不能同时装。请先卸掉 BepInEx 6"; return LoaderState.Conflict; }
            if (Filled(Proxy) && !Is64Bit(At(Proxy)) && (!In(record.Loader, Proxy) || Is32Bit(At(Proxy))))
                { problem = "游戏目录里的 winhttp.dll 是 32 位的，和游戏对不上。请先核对原引导"; return LoaderState.Conflict; }
            var config = Configuration(record);
            if (Filled(Proxy) && !In(record.Loader, Proxy) && config == null && !Intact(Proxy, LoaderFiles[Proxy])
                && FileHash(Proxy) != OldProxyHash)
            {
                problem = "游戏里装着别的 mod 工具，它也在用 winhttp.dll，会和本插件冲突。请先卸掉那个工具";
                return LoaderState.Conflict;
            }
            // 玩家已有的程序集只读名称、版本和公钥标识，身份不符时不覆盖。
            foreach (var file in Essentials.Where(f => Filled(f) && !In(record.Loader, f)))
            {
                try
                {
                    var assembly = AssemblyName.GetAssemblyName(At(file));
                    var expected = new AssemblyName(ExpectedIdentity(file));
                    if (Same(file, Core) || Same(file, @"BepInEx\core\BepInEx.Preloader.dll"))
                    {
                        if (assembly.Version.Major == 5 && assembly.Version.Minor == 4) expected.Version = assembly.Version;
                    }
                    if (!Same(assembly.FullName, expected.FullName))
                    {
                        problem = "现有引导组件不匹配，已保留原文件。请先用原工具恢复整套引导，或更新到 BepInEx 5.4.23.6 x64，再点修复：" + file;
                        return LoaderState.Conflict;
                    }
                }
                catch (Exception e) when (e is BadImageFormatException || e is FileLoadException)
                {
                    problem = "已有引导文件损坏，助手不拥有此文件，请先修复原引导：" + file;
                    return LoaderState.Conflict;
                }
            }
            if (recovery || Has(PluginDll) && !Has(Record) || Has(Record) && !Has(Mirror) && record.SupportsPreserve
                || record.PreviousDll && !Has(PluginDll + Backup) || record.Backup.Any(f => !Has(f + Backup))) return LoaderState.Broken;
            if (pending == null)
            {
                foreach (var f in record.Backup.Concat(record.LegacyBackup))
                    if (!restored.Contains(f) && record.OriginalHashes.TryGetValue(f, out var hash)
                        && !Same(hash, FileHash(f + Backup))) return LoaderState.Broken;
            }
            if (record.Loader.Count == 0 && !Has(Core) && !Has(Proxy) && !Has(Config)) return LoaderState.None;
            if (Filled(Proxy) && FileHash(Proxy) == OldProxyHash && config?.LegacyTarget != true) return LoaderState.Broken;
            if (config == null || !(config.ModernTarget || config.LegacyTarget)) return LoaderState.Broken;
            var ours = LoaderFiles.Where(f => In(record.Loader, f.Key) && !Same(f.Key, Config)).All(f => Intact(f.Key, f.Value));
            if (Intact(Proxy, LoaderFiles[Proxy]) && config?.ModernTarget != true) return LoaderState.Broken;
            return ours && Essentials.All(Filled) && Filled(Proxy) && config != null && !config.Disabled ? LoaderState.Good : LoaderState.Broken;
        }

        static string Fingerprint(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        // 文件可能是玩家保留的空占位，不能用长度推断归属。
        // 日志和缓存会在启动时重写。备份摘要只作完整性凭据，不能授权用旧内容替换新数据。
        static bool VolatileFile(string name) => In(loaderLeftovers, name) && !Same(name, @"BepInEx\config\BepInEx.cfg");
        bool KeepBoth(string name) => In(loaderLeftovers, name) && Has(name + Backup)
            && (!Has(name) || FileHash(name) != FileHash(name + Backup));

        // 仅旧版没有 installedHashes。每项均来自真实历史包，不能凭文件名、版本号或大小认领。
        static bool KnownLegacyPlugin(string version, string hash)
        {
            switch (version)
            {
                case "0.1.0-beta.1": return hash == "71AE89676D3D35CE6568A76D97694D4BE823C8400146B8E946C27C096F9DFB88";
                case "0.1.0-beta.2": return hash == "C9CBE23940A4774CF9542ECBA37AB4008927ADEF9D1485942489FCFAD6E4ECC4";
                case "0.1.0-beta.3": return hash == "F6665EB44918C4519053250EE0B12068DDAA04D651E7C2B98DBD6212F33AD9FE";
                case "0.1.0-beta.4": return hash == "A3EF5EBE70CDFC18BF6D67781E9FCC952E16925C5573EBB68B318F8BF39EE401";
                case "0.1.0-beta.5": return hash == "BF6E0B5F0F7E5DA2C6F4222810D112FA799B0DE0DBE799822E19EF5F1C396415";
                case "0.1.0-beta.6": return hash == "2F9F268F00C847F9A1BB27FBB579366914B23BCE5952E611ED483876864BDEC2";
                case "0.1.0-beta.7": return hash == "5FC54A4DC2C375321C9380DA40F10109FB1DE026A7A785A694B9EC6884F6DA68";
                case "0.1.0": return hash == "040254180E4B8A9042267D6E20F7C7F087189259BAAF386F59730A992AA1916F";
                default: return false;
            }
        }

        bool IsInstalledCopy(InstallRecord record, string name, string hash)
        {
            if (Same(name, PluginDll) && oldInstallerOverwrite) return true;
            if (record.InstalledHashes.TryGetValue(name, out var expected)) return hash == expected;
            if (Same(name, PluginDll))
                return hash == Fingerprint(GameFolder.BundledPlugin)
                    || !record.HasInstalledHashes && KnownLegacyPlugin(record.Version, hash);
            if (!LoaderFiles.TryGetValue(name, out var builtIn)) return false;
            if (hash == Fingerprint(builtIn)) return true;
            // 旧版只切换了已备份的启动开关，可从可信原件重建当时写入值。
            if (Same(name, Config) && (In(record.Backup, name) || In(record.LegacyBackup, name)) && Filled(name + Backup))
            {
                var original = new DoorstopConfiguration(At(name + Backup));
                return original.Disabled && hash == Fingerprint(original.Enable());
            }
            return false;
        }

        // 只要会替换现有内容且没有足够证据说明它仍是工具写入值，就先另存。
        void PreserveIfChanged(PreservedFiles saved, InstallRecord record, string name)
        {
            if (!Has(name) || restored.Contains(name) || In(loaderLeftovers, name)) return;
            var current = FileHash(name);
            if (IsInstalledCopy(record, name, current)) return;
            if (Same(name, PluginDll) && record.PreviousDll && Same(record.PreviousHash, current)) return;
            if (record.OriginalHashes.TryGetValue(name, out var original) && current == original) return;
            saved.Add(name, current);
        }

        bool EmptyCreatedLog(InstallRecord record) =>
            record.CreatedLog && Has(Log) && !Filled(Log) && !In(record.Preserve, Log);

        IEnumerable<string> ExistingUserFiles() => loaderLeftovers.Where(Has);

        bool Intact(string path, byte[] data) => Has(path) && new FileInfo(At(path)).Length == data.Length && File.ReadAllBytes(At(path)).SequenceEqual(data);

        DoorstopConfiguration Configuration(InstallRecord record)
        {
            if (!Filled(Config)) return null;
            try { return new DoorstopConfiguration(At(Config)); }
            catch (FormatException e)
            {
                if (In(record.Loader, Config) && !In(record.Backup, Config) && !restored.Contains(Config)) return null;
                throw new UserError(e.Message);
            }
        }

        static bool Is32Bit(string dll) => Machine(dll) == 0x14c;
        static bool Is64Bit(string dll) => Machine(dll) == 0x8664;
        static int Machine(string dll)
        {
            using (var r = new BinaryReader(new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                if (r.BaseStream.Length < 0x40) return 0;
                r.BaseStream.Position = 0x3C;
                var header = r.ReadInt32();
                if (header < 0 || header > r.BaseStream.Length - 6) return 0;
                r.BaseStream.Position = header + 4;
                return r.ReadUInt16();
            }
        }

        // ───── 安装 ─────

        /// <summary>安装、更新、修复都是它。share 表示普通权限写不进这里，要给游戏留几个能写的地方。</summary>
        public void Install(bool share = false)
        {
            using (new InstallationLock(root)) InstallLocked(share);
        }

        void InstallLocked(bool share)
        {
            NotRunning();
            Recover(installing: true);
            var state = Loader(out var problem);
            if (state == LoaderState.Conflict) throw new UserError(problem);
            var record = ReadRecord();
            LegacyOwner(record);
            var shared = Has(ZhRecord) && Has(ZhDll) ? InstallRecord.Read(At(ZhRecord), zh: true) : null;
            var partner = shared == null ? new List<string>() : shared.Loader.Concat(shared.Backup).ToList();
            BindOriginals(record, shared);
            record.Restoring = false;
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            void Put(string path, byte[] data, bool mine = true)
            {
                // 要换掉玩家自己的文件，先留一份
                if (Has(path) && !In(record.Loader, path) && !In(record.Backup, path) && !In(partner, path))
                {
                    if (Has(path + Backup)) throw new UserError("已存在原件备份，未覆盖：" + path + Backup);
                    files[path + Backup] = File.ReadAllBytes(At(path));
                    record.Backup.Add(path);
                    record.OriginalHashes[path] = Fingerprint(files[path + Backup]);
                }
                files[path] = data;
                if (mine && !In(partner, path) && !In(record.Loader, path)) record.Loader.Add(path);
            }

            // 没有核心 DLL 不代表原有设置、缓存和日志也都属于本次安装。
            // 旧清单没有 preserve，首次迁移时无法区分更早的配置与旧版生成的日志，先保留。
            if (!record.SupportsPreserve) record.Preserve.AddRange(ExistingUserFiles());
            if (!Has(Record) && recovered == null || adopting)
            {
                record.ExistingPlugins.AddRange(ExternalFiles().Select(PluginStamp));
                // 新装→移交→重装：只有上次交接亲自创建的空日志、文件身份仍匹配时才交回归属。
                if (!string.IsNullOrEmpty(shared?.AssistantLogStamp) && Has(Log) && !Filled(Log)
                    && shared.AssistantLogStamp == File.GetCreationTimeUtc(At(Log)).Ticks.ToString())
                {
                    record.Preserve.RemoveAll(f => Same(f, Log));
                    record.CreatedLog = true;
                }
            }
            var whole = !Filled(Core) && record.Loader.Count == 0 && partner.Count == 0;      // 整套都由我们装
            // 已有可用配置或代理时只补缺失的一方，保留玩家设置。
            foreach (var f in LoaderFiles)
            {
                var path = f.Key;
                if (In(record.Loader, path)) { if (Same(path, Config) ? !Filled(path) : !Intact(path, f.Value)) Put(path, f.Value); }
                else if (Same(path, Proxy) || Same(path, Config)) { if (!Filled(path)) Put(path, f.Value); }
                else if (!Filled(path) && (whole || In(Essentials, path))) Put(path, f.Value);
            }
            var config = Configuration(record);
            if (Filled(Proxy) && FileHash(Proxy) == OldProxyHash && config?.LegacyTarget != true)
                Put(Proxy, LoaderFiles[Proxy], In(record.Loader, Proxy));
            if (!files.ContainsKey(Config))
            {
                if (config == null) Put(Config, LoaderFiles[Config], In(record.Loader, Config));
                else if ((files.ContainsKey(Proxy) || Intact(Proxy, LoaderFiles[Proxy])) && !config.ModernTarget
                    || !config.ModernTarget && !config.LegacyTarget)
                    Put(Config, LoaderFiles[Config], In(record.Loader, Config));
                else if (config.Disabled) Put(Config, config.Enable(), In(record.Loader, Config));
            }
            if ((!Has(Record) && recovered == null || adopting) && Has(PluginDll))
            {
                if (Has(PluginDll + Backup)) throw new UserError("已存在旧插件备份，未覆盖：" + PluginDll + Backup);
                files[PluginDll + Backup] = File.ReadAllBytes(At(PluginDll));
                record.PreviousDll = true;
                record.PreviousHash = Fingerprint(files[PluginDll + Backup]);
            }
            foreach (var original in restored)
                files[original + Backup] = File.ReadAllBytes(At(original));
            files[PluginDll] = GameFolder.BundledPlugin;
            var saved = new PreservedFiles(root);
            foreach (var entry in files.Where(f => Same(f.Key, PluginDll) || LoaderFiles.ContainsKey(f.Key)))
            {
                var name = entry.Key;
                if (!files.ContainsKey(name + Backup) && !Intact(name, entry.Value))
                    PreserveIfChanged(saved, record, name);
                // 临时启用另一工具持有的配置时也记录实际写入值，但不接管另一工具的卸载权。
                record.InstalledHashes[name] = Fingerprint(entry.Value);
            }
            foreach (var name in record.Loader.Concat(record.Backup).Where(LoaderFiles.ContainsKey))
                if (!record.InstalledHashes.ContainsKey(name) && Has(name))
                {
                    var current = FileHash(name);
                    if (IsInstalledCopy(record, name, current)) record.InstalledHashes[name] = current;
                }
            record.Version = Version;
            record.Plugin.Clear();
            record.Plugin.Add(PluginDll);

            // 记录第一个换上去：装到一半断电，也知道哪些是自己的
            if (share && !Has(Log)) record.CreatedLog = true;
            BindOriginals(record, shared, files);
            var manifest = new UTF8Encoding(false).GetBytes(record.ToJson());
            var order = new List<KeyValuePair<string, byte[]>>
            {
                new KeyValuePair<string, byte[]>(Record, manifest),
                new KeyValuePair<string, byte[]>(Mirror, manifest),
            };
            order.AddRange(files.OrderBy(f => f.Key.EndsWith(Backup) ? 0 : 1));
            Guard(() => { saved.Apply(() => Write(order)); adopting = false; recovered = null; if (share) Share(); }, "安装");
            Notice = HistoryNotice + saved.Notice;
            // 杀毒软件常在写完后把 winhttp.dll 删掉
            System.Threading.Thread.Sleep(300);
            if (order.Any(f => !Intact(f.Key, f.Value))) throw new UserError(AntiVirus);
        }

        // 操作过程中只先读上次中断的计划。所有归属、冲突、原件和锁检查完成以后才收回自己的分片。
        void DiscardPreparation()
        {
            discardPreparation?.Invoke();
            discardPreparation = null;
        }

        void Write(List<KeyValuePair<string, byte[]>> files)
        {
            CheckTemporaryFiles();
            var made = new List<string>();
            var swapped = new List<string>();
            var staged = new List<string>();
            var ownJournal = false;
            var before = files.ToDictionary(f => f.Key, f => FileHash(f.Key), StringComparer.OrdinalIgnoreCase);
            var stage = InstallStage.Create(Journal, files.Select(f => f.Key + "|" + before[f.Key] + "|" + Fingerprint(f.Value)));
            foreach (var f in files.Where(f => Has(f.Key)))
                using (File.Open(At(f.Key), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            DiscardPreparation();
            try
            {
                foreach (var f in files)
                {
                    for (var d = Path.GetDirectoryName(At(f.Key)); !Directory.Exists(d); d = Path.GetDirectoryName(d)) made.Add(d);
                    Directory.CreateDirectory(Path.GetDirectoryName(At(f.Key)));
                }
                stage.Publish(root, Journal);
                ownJournal = true;
                foreach (var f in files)
                {
                    var part = stage.Part(f.Key);
                    using (var output = new FileStream(At(part), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        staged.Add(part);
                        output.Write(f.Value, 0, f.Value.Length);
                        output.Flush(true);
                    }
                }
                foreach (var f in files)
                {
                    if (FileHash(f.Key) != before[f.Key] || !Intact(stage.Part(f.Key), f.Value)) throw new UserError("安装期间文件发生变化，请先关掉占用程序再重试：" + f.Key);
                    if (Has(f.Key)) File.Move(At(f.Key), At(f.Key + Old));
                    swapped.Add(f.Key);
                    RetrySharing(() => File.Move(At(stage.Part(f.Key)), At(f.Key)));
                }
            }
            catch
            {
                // 回退也只移动已知文件。若系统依然占用，保留完整事务供下一次按摘要恢复。
                foreach (var f in swapped.AsEnumerable().Reverse())
                    Try(() =>
                    {
                        if (Has(f) && !Has(stage.Part(f))) File.Move(At(f), At(stage.Part(f)));
                        if (Has(f + Old)) File.Move(At(f + Old), At(f));
                    });
                if (ownJournal && swapped.All(f => !Has(f + Old) && FileHash(f) == before[f]))
                {
                    foreach (var part in staged) Try(() => Delete(part));
                    if (!staged.Any(Has)) Try(() => Delete(Journal));
                }
                foreach (var d in made.Distinct().OrderByDescending(d => d.Length)) Try(() => Directory.Delete(d));
                throw;
            }
            foreach (var f in files) RetrySharing(() => Delete(f.Key + Old));
            Delete(Journal);
        }

        // 旧版无副本且原 DLL 身份可核对时，空白、全零或截断的记录只按手装接管。
        bool EmptyLegacyRecord()
        {
            if (!Has(Record) || Has(Mirror) || !Has(PluginDll)) return false;
            var text = File.ReadAllText(At(Record)).Trim();
            text = text.Trim('\0').Trim();
            if (text.Length != 0 && text != "{}" && !(text.StartsWith("{") && !text.EndsWith("}"))) return false;
            try { return AssemblyName.GetAssemblyName(At(PluginDll)).Name == "AliceGearAssistant"; }
            catch (BadImageFormatException) { return false; }
        }

        bool IncompleteRecord(string name)
        {
            return InstallRecord.Unreadable(At(name));
        }

        InstallRecord RecoveryRecord() => Has(Record) && IncompleteRecord(Mirror)
            ? ReadRecord(Record, compare: false) : ReadRecord(Mirror);

        bool NeedsRecovery()
        {
            if (recovered != null || adopting) return false;
            if (!Has(Record)) return Has(Mirror);
            // 仅解析失败可退回副本。两份均能读取但身份冲突时，不能把分歧当成单份损坏。
            InstallRecord current;
            try { current = InstallRecord.Read(At(Record)); }
            catch (UserError)
            {
                if (EmptyLegacyRecord()) return true;
                if (!Has(Mirror) || !IncompleteRecord(Record)) throw;
                ReadRecord(Mirror);
                return true;
            }
            if (!Has(Mirror)) return false;
            if (IncompleteRecord(Mirror)) return true;
            // 旧 EXE 回写无副本格式，必须由实际装入的旧 DLL 同时证明版本。
            oldInstallerOverwrite = !current.SupportsPreserve && Same(GameFolder.VersionOf(At(PluginDll)), current.Version)
                && ReleaseVersion.Newer(ReadRecord(Mirror).Version, current.Version)
                && KnownLegacyPlugin(current.Version, FileHash(PluginDll));
            return oldInstallerOverwrite;
        }

        string FileHash(string file) => Has(file) ? Fingerprint(File.ReadAllBytes(At(file))) : "-";

        IEnumerable<string> TransactionPaths() => new[] { Record, Mirror, PluginDll }.Concat(LoaderFiles.Keys)
            .Concat(LoaderFiles.Keys.Concat(loaderLeftovers).Concat(new[] { PluginDll }).Select(f => f + Backup));

        static UserError Unclear() => new UserError("助手安装记录包含无法确认的文件，未覆盖或删除。请核对 installed.json");

        void CheckTemporaryFiles()
        {
            if (ActiveTransaction) throw InstallStage.Invalid();
            var left = TransactionPaths().SelectMany(f => new[] { f + Old, f + Fresh }).Where(Has).ToArray();
            if (left.Length != 0)
                throw new UserError("上次操作没有做完，留下了临时文件。助手认不出它是不是你原来的文件，所以先停下了。请把下面列出的文件移到游戏目录以外存好，再点一次刚才的按钮。" +
                    Environment.NewLine + string.Join(Environment.NewLine, left));
        }

        // 只有受本次事务记录约束的临时文件才可接续。逐项验证路径、原件及新件摘要，先只读再换入。
        void CompleteTransaction()
        {
            if (!Has(Journal)) { CheckTemporaryFiles(); return; }
            var plan = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var allowed = new HashSet<string>(TransactionPaths(), StringComparer.OrdinalIgnoreCase);
            var stage = InstallStage.Read(root, Journal, Fresh);
            foreach (var line in stage.Lines)
            {
                var fields = line.Split('|');
                if (fields.Length != 3 || !allowed.Contains(fields[0]) || plan.ContainsKey(fields[0])
                    || fields[2].Length != 64 || !fields[2].All(Uri.IsHexDigit)
                    || fields[1] != "-" && (fields[1].Length != 64 || !fields[1].All(Uri.IsHexDigit))) throw InstallStage.Invalid();
                plan.Add(fields[0], fields);
            }
            if (!plan.ContainsKey(Record) || !plan.ContainsKey(Mirror) || plan[Record][2] != plan[Mirror][2]
                || allowed.Any(f => (!plan.ContainsKey(f) || !stage.Legacy) && Has(f + Fresh)
                    || !plan.ContainsKey(f) && Has(f + Old))) throw InstallStage.Invalid();
            if (!stage.Legacy && plan.All(p => !Has(p.Key + Old) && FileHash(p.Key) == p.Value[1]))
            {
                // 尚未换入第一项且全部原件还在，分片即使只写了一部分也可以重新准备。
                // 这只适用于带随机标识和校验值的新版计划，无主的 .zhcn-new 或 .zhcn-old 一律保留。
                var signature = FileHash(Journal);
                var parts = plan.Keys.Select(stage.Part).Where(Has).ToList();
                discardPreparation = () =>
                {
                    if (FileHash(Journal) != signature || plan.Any(p => Has(p.Key + Old) || FileHash(p.Key) != p.Value[1]))
                        throw InstallStage.Invalid();
                    foreach (var path in parts.Concat(new[] { Journal }))
                    {
                        if ((File.GetAttributes(At(path)) & FileAttributes.ReparsePoint) != 0) throw InstallStage.Invalid();
                        using (File.Open(At(path), FileMode.Open, FileAccess.Read, FileShare.None)) { }
                    }
                    foreach (var part in parts) Delete(part);
                    Delete(Journal);
                };
                return;
            }
            foreach (var pair in plan)
            {
                var f = pair.Key;
                var before = pair.Value[1];
                var after = pair.Value[2];
                var actual = FileHash(f);
                if (Has(stage.Part(f)))
                {
                    if (FileHash(stage.Part(f)) != after || (Has(f + Old) ? actual != "-" : actual != before)) throw InstallStage.Invalid();
                }
                else if (actual != after) throw InstallStage.Invalid();
                if (Has(f + Old) && FileHash(f + Old) != before) throw InstallStage.Invalid();
            }
            var next = ReadRecord(Has(stage.Part(Record)) ? stage.Part(Record) : Record);
            var peer = Has(ZhRecord) ? InstallRecord.Read(At(ZhRecord), zh: true) : null;
            // 恢复不是写入前置清理。复合冲突也必须在第一处换入之前拒绝。
            if (Inspect(out var conflict, next) == LoaderState.Conflict) throw new UserError(conflict);
            if (peer != null)
            {
                foreach (var name in peer.Backup.Where(f => !MissingHistory(f)))
                {
                    if (!LoaderFiles.ContainsKey(name) && !In(loaderLeftovers, name)) throw InstallStage.Invalid();
                    if (!Has(name + Backup) || peer.OriginalHashes.TryGetValue(name, out var hash)
                        && !Same(hash, FileHash(name + Backup))) throw InvalidBackup(name);
                }
            }
            foreach (var pair in plan)
            {
                var f = pair.Key;
                if (Same(f, PluginDll) && pair.Value[2] != Fingerprint(GameFolder.BundledPlugin)
                    && !KnownLegacyPlugin(next.Version, pair.Value[2])) throw InstallStage.Invalid();
                if (f.EndsWith(Backup, StringComparison.OrdinalIgnoreCase))
                {
                    var original = f.Substring(0, f.Length - Backup.Length);
                    var expected = Same(original, PluginDll) ? next.PreviousHash :
                        next.OriginalHashes.TryGetValue(original, out var h) ? h : null;
                    if (pair.Value[1] != "-" || expected != pair.Value[2]) throw InstallStage.Invalid();
                }
                if (LoaderFiles.ContainsKey(f) && !Same(f, Config) && Fingerprint(LoaderFiles[f]) != pair.Value[2]) throw InstallStage.Invalid();
                if (LoaderFiles.ContainsKey(f) && !In(next.Loader, f) && !In(next.Backup, f)
                    && (pair.Value[1] != "-" || Fingerprint(LoaderFiles[f]) != pair.Value[2]))
                {
                    // 汉化拥有的文件不转成助手所有。只接续双方清单都见过的原路径，并验证确为配套组件或原配置仅启用。
                    if (peer == null || !(In(next.LegacyLoader, f) && In(peer.Loader, f)
                        || In(next.LegacyBackup, f) && In(peer.Backup, f))) throw InstallStage.Invalid();
                    if (Same(f, Config) && Fingerprint(LoaderFiles[f]) != pair.Value[2])
                    {
                        var source = Has(f + Old) ? f + Old : f;
                        if (FileHash(source) != pair.Value[1])
                        {
                            if (!next.InstalledHashes.TryGetValue(f, out var saved) || saved != pair.Value[2])
                                throw InstallStage.Invalid();
                        }
                        else
                        {
                            try
                            {
                                var cfg = new DoorstopConfiguration(At(source));
                                if (!cfg.Disabled || Fingerprint(cfg.Enable()) != pair.Value[2]) throw InstallStage.Invalid();
                            }
                            catch (FormatException) { throw InstallStage.Invalid(); }
                        }
                    }
                }
            }
            foreach (var original in next.Backup.Concat(next.LegacyBackup).Concat(next.PreviousDll ? new[] { PluginDll } : new string[0]))
            {
                var path = original + Backup;
                var hash = Same(original, PluginDll) ? next.PreviousHash :
                    next.OriginalHashes.TryGetValue(original, out var stored) ? stored : null;
                if (!plan.ContainsKey(path) && !MissingHistory(original) && (!Has(path) || !string.IsNullOrEmpty(hash) && FileHash(path) != hash))
                {
                    if (!next.Restoring || Has(path) || !Has(original) || FileHash(original) != hash) throw InstallStage.Invalid();
                }
            }
            foreach (var f in plan.Keys.SelectMany(f => new[] { f, f + Old, stage.Part(f) }).Concat(new[] { Journal, PluginDll, PluginDll + Backup })
                .Concat(next.Backup.Concat(next.LegacyBackup).Select(f => f + Backup)).Where(Has))
                using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            foreach (var f in plan.Keys.Where(f => Has(stage.Part(f))))
            {
                if (Has(f)) File.Move(At(f), At(f + Old));
                RetrySharing(() => File.Move(At(stage.Part(f)), At(f)));
            }
            foreach (var f in plan.Keys) Delete(f + Old);
            Delete(Journal);
        }

        static UserError InvalidBackup(string name) =>
            new UserError("原件备份校验失败，请保留现场，恢复同一次安装的原件备份后重试：" + name + Backup);

        // 缺失的日志和缓存无法还原。不把当前值冒充旧内容，也不拦住升级。
        // 配置、代理和插件不适用。仍在的备份若被改坏，照常严格核验。
        bool MissingHistory(string name) => VolatileFile(name) && !Has(name + Backup);
        void ForgetMissingHistory(InstallRecord owner)
        {
            if (owner == null) return;
            foreach (var name in owner.Backup.Concat(owner.LegacyBackup).Where(MissingHistory).ToArray())
            {
                missingHistory.Add(name);
                owner.Backup.RemoveAll(f => Same(f, name));
                owner.LegacyBackup.RemoveAll(f => Same(f, name));
                owner.OriginalHashes.Remove(name);
                if (Has(name) && !In(owner.Preserve, name)) owner.Preserve.Add(name);
            }
        }

        // 旧汉化的 Backup 在另一方卸载后可能转入自己的 backup，也可能只剩 legacyZhBackup。
        // 在第一次见到备份时就留存指纹，之后以已知值为准。不得在卸载时把当前内容当成历史指纹。
        void BindOriginals(InstallRecord record, InstallRecord zh, Dictionary<string, byte[]> staged = null)
        {
            ForgetMissingHistory(record);
            ForgetMissingHistory(zh);
            var names = record.Backup.Concat(record.LegacyBackup);
            if (zh != null) names = names.Concat(zh.Backup);
            var mirror = Has(Mirror) && !IncompleteRecord(Mirror) ? ReadRecord(Mirror) : null;
            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!LoaderFiles.ContainsKey(name) && !In(loaderLeftovers, name)) throw Unclear();
                var path = name + Backup;
                string actual;
                if (staged != null && staged.TryGetValue(path, out var bytes)) actual = Fingerprint(bytes);
                else if (Has(path))
                {
                    using (File.Open(At(path), FileMode.Open, FileAccess.Read, FileShare.None)) { }
                    actual = FileHash(path);
                }
                else if (restored.Contains(name) && Has(name)) actual = FileHash(name);
                else throw InvalidBackup(name);

                var known = false;
                foreach (var source in new[] { record, mirror, zh })
                    if (source != null && source.OriginalHashes.TryGetValue(name, out var saved))
                    {
                        if (!Same(saved, actual)) throw InvalidBackup(name);
                        known = true;
                    }
                if (!known)
                {
                    // 旧汉化保护副本原为逐字节复制，接管前已变化时不能判断哪份才是玩家原件。
                    if (In(loaderLeftovers, name) && !VolatileFile(name) && (!Has(name) || FileHash(name) != actual))
                        throw new UserError("旧版汉化没有留下备份的校验值，下面这个文件和备份内容不同，助手分不清哪份是原件，所以没有改动任何文件。请退出游戏，先将当前文件和同名的 .zhcn-backup 分别复制到游戏目录外。确认两份都已保存，再把备份复制回当前文件的位置，保留 .zhcn-backup，重新安装。两款工具都更新后可以放回另存的当前设置：" + name);
                    if (Same(name, Config))
                    {
                        if (!Filled(path)) throw InvalidBackup(name);
                        try { new DoorstopConfiguration(At(path)); }
                        catch (FormatException) { throw InvalidBackup(name); }
                    }
                    if (Same(name, Proxy) && (!Filled(path) || !Is64Bit(At(path)))) throw InvalidBackup(name);
                }
                record.OriginalHashes[name] = actual;
            }
        }

        void CheckPartnerTransaction()
        {
            if (Has(".alicegear-zhcn.pending") || Has(".alicegear-zhcn.done"))
                throw new UserError("汉化更新尚未完成，请先用新版汉化安装器恢复，再操作助手");
            if (Has(ZhRecord) && !Has(ZhDll))
                throw new UserError("汉化少了下面的文件。请先打开新版汉化安装器，点“重新安装”。如果显示的是“更新汉化”或“安装汉化”，就点显示的那个按钮。完成后再回来操作助手：" + ZhDll);
            if (!Has(ZhRecord) && Has(ZhMirror))
                throw new UserError("汉化缺少安装记录，请先用新版汉化安装器修复：" + ZhRecord);
            // 只有本工具上次移交已换入镜像时，才允许两份记录暂时不同。HandOver 会逐字节核验完整计划。
            if (Has(ZhMirror) && !Has(Pending) && FileHash(ZhRecord) != FileHash(ZhMirror))
                throw new UserError("汉化清单和副本不一致，请先修复汉化");
        }

        void Recover(bool installing = false)
        {
            Guard(() =>
            {
                CheckPartnerTransaction();
                if (Has(Pending) && !Has(ZhRecord)) throw new UserError("汉化移交记录仍在，但找不到原汉化清单。请保留目录，核对原清单和 " + Pending);
                if (installing && Has(Pending)) throw new UserError("上次向汉化移交尚未完成，请先用新版助手重试卸载");
                CompleteTransaction();
                // 主清单损坏时只在内存读取副本。直到安装提交或卸载完成，不修写任何原件。
                if (NeedsRecovery())
                {
                    if (Has(Mirror)) recovered = RecoveryRecord();
                    else if (installing && EmptyLegacyRecord()) adopting = true;
                    else throw new UserError("旧版没有可恢复的清单副本，请先点修复；现有插件将视为手装原件");
                }
                if (discardPreparation != null && !installing && Inspect(out var conflict) == LoaderState.Conflict)
                    throw new UserError(conflict);
                var record = ReadRecord();
                CheckVersion(record, installing);
                var originals = record.Backup.Concat(record.LegacyBackup).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (record.PreviousDll) originals.Add(PluginDll);
                foreach (var original in originals.Where(f => !MissingHistory(f)))
                {
                    var path = original + Backup;
                    var hash = Same(original, PluginDll) ? record.PreviousHash :
                        record.OriginalHashes.TryGetValue(original, out var stored) ? stored : null;
                    if (Has(path))
                    {
                        if (!string.IsNullOrEmpty(hash) && FileHash(path) != hash)
                            throw new UserError("原件备份校验失败，未覆盖：" + path);
                    }
                    else if (Has(original) && !string.IsNullOrEmpty(hash) && FileHash(original) == hash
                        && (record.Restoring || !In(record.LegacyBackup, original) && !In(loaderLeftovers, original)))
                        restored.Add(original);
                    else if (!record.SupportsPreserve && !Has(Mirror) && Has(PluginDll)
                        && (record.Version == "0.1.0-beta.1" || record.Version == "0.1.0-beta.2" || record.Version == "0.1.0-beta.3")
                        && KnownLegacyPlugin(record.Version, FileHash(PluginDll))
                        && In(record.Loader, Core) && record.Loader.All(f => In(record.Backup, f) || !Has(f))
                        && Has(original) && (Same(original, Config) || Same(original, Proxy)))
                    {
                        // 已验证的 beta.1 至 beta.3 锁住 DLL 时已放回配置、删完引导。只保留当前原件，不猜丢失的内容。
                        record.OriginalHashes[original] = FileHash(original);
                        restored.Add(original);
                        recovered = record;
                    }
                    else throw new UserError("缺少安装前原件备份，保留现场，未继续：" + path);
                }
                if (recovered != null)
                    foreach (var f in originals.SelectMany(f => new[] { f, f + Backup })
                        .Concat(new[] { Record, Mirror, PluginDll }).Where(Has))
                        using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }, "清理上次没装完的文件");
        }

        /// <summary>游戏装在 Program Files 之类的地方时，DMM 用普通权限开游戏，BepInEx 写不了设置和日志就会直接退出。只放开它要写的几处。</summary>
        void Share()
        {
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            foreach (var d in writable.Select(At))
            {
                var acl = Directory.CreateDirectory(d).GetAccessControl();
                acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(d, acl);
            }
            Directory.CreateDirectory(At(@"BepInEx\patchers"));
            if (!Has(Log)) File.WriteAllBytes(At(Log), new byte[0]);
            var log = File.GetAccessControl(At(Log));
            log.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, AccessControlType.Allow));
            File.SetAccessControl(At(Log), log);
        }

        // ───── 卸载 ─────

        /// <summary>别的插件还在用 BepInEx，或者它不是我们装的，就留着。</summary>
        public string Uninstall()
        {
            using (new InstallationLock(root)) return UninstallLocked();
        }

        string UninstallLocked()
        {
            NotRunning();
            Notice = "";
            Recover();
            if (Installed == null && recovered == null) throw new UserError("这里没有装插件");
            if (!Has(Record) && recovered == null) throw new UserError("找不到助手安装记录，无法确定原文件归属，未删除。请先恢复 installed.json 备份");
            var record = ReadRecord();
            LegacyOwner(record, removing: true);
            var whole = In(record.Loader, Core);
            var handOver = Has(ZhDll) && Has(ZhRecord);
            var peer = handOver ? InstallRecord.Read(At(ZhRecord), zh: true) : null;
            BindOriginals(record, peer);
            // 两个新版都能在最终还原时保留改动。仅在对方没有这项能力时，提前给它代存一份。
            var peerKeepsChanges = peer != null && peer.SupportsPreserve && peer.HasInstalledHashes
                && peer.InstalledHashes.TryGetValue(ZhDll, out var peerHash) && peerHash == FileHash(ZhDll);
            var retainedBackups = record.Backup.Concat(record.LegacyBackup).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(KeepBoth).ToList();
            var archived = new List<string>();
            var others = handOver || ExternalFiles().Any(f => !In(record.ExistingPlugins, PluginStamp(f)));
            var delete = new List<string>();
            // 历史和引导运行时生成的数据不属于安装包。即使最初由助手安装了整个引导，也不能据此清理它们。
            var preserved = new PreservedFiles(root);
            if (!others) delete.AddRange(record.Loader.Where(f => !In(record.Backup, f)));
            if (!others && EmptyCreatedLog(record) && !In(record.Backup, Log) && !In(retainedBackups, Log)) delete.Add(Log);
            // 这两个最后删：中途出错还认得出装过，能再卸一次
            delete.Add(PluginDll);
            delete.Add(Mirror);
            delete.Add(Record);
            Guard(() =>
            {
                // 卸载前先排查锁定和缺失的备份，避免删了一半才发现无法交接。
                // 手动汉化与未知第三方插件没有可接收清单的安装器。保留它们和所需的引导，
                // 同时还原由助手临时启用的玩家配置。
                var restore = handOver ? new List<string>() : record.Backup.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (record.PreviousDll) restore.Add(PluginDll);
                restore.RemoveAll(f => restored.Contains(f) || In(retainedBackups, f));
                if (handOver && record.Backup.Any(restored.Contains)) throw Unclear();
                foreach (var b in restore)
                    if (!Has(b + Backup)) throw new UserError("找不到原件备份，未卸载：" + b + Backup);
                foreach (var f in delete.Concat(restore).Concat(restore.Select(b => b + Backup)).Where(Inside).Where(Has))
                    using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }
                var replacing = delete.Concat(restore).Where(f => Same(f, PluginDll) || LoaderFiles.ContainsKey(f));
                if (handOver && !peerKeepsChanges)
                    replacing = replacing.Concat(record.Loader).Concat(record.Backup).Concat(record.LegacyLoader)
                        .Concat(record.LegacyBackup).Where(f => Same(f, PluginDll) || LoaderFiles.ContainsKey(f));
                foreach (var name in replacing.Distinct(StringComparer.OrdinalIgnoreCase))
                    PreserveIfChanged(preserved, record, name);
                preserved.Apply(CommitRemoval);

                void CommitRemoval()
                {
                    DiscardPreparation();
                    // 在任何换回之前再核对安装时留存的指纹。只有明确开始还原，才允许后续接续已消费的备份。
                    if (!handOver && restore.Count > 0)
                    {
                        BindOriginals(record, null);
                        record.Restoring = true;
                        var saved = new UTF8Encoding(false).GetBytes(record.ToJson());
                        Write(new List<KeyValuePair<string, byte[]>>
                        {
                            new KeyValuePair<string, byte[]>(Record, saved),
                            new KeyValuePair<string, byte[]>(Mirror, saved),
                        });
                    }
                    if (handOver) HandOver(record, peerKeepsChanges ? new List<string>() : retainedBackups, archived);
                    foreach (var f in delete.Distinct(StringComparer.OrdinalIgnoreCase).Where(Inside))
                    {
                        if (Same(f, PluginDll))
                            foreach (var b in restore)
                            {
                                var expected = Same(b, PluginDll) ? record.PreviousHash : record.OriginalHashes[b];
                                if (!Same(FileHash(b + Backup), expected)) throw InvalidBackup(b);
                                if (Has(b))
                                {
                                    var attributes = File.GetAttributes(At(b));
                                    if ((attributes & FileAttributes.ReadOnly) != 0)
                                        File.SetAttributes(At(b), attributes & ~FileAttributes.ReadOnly);
                                    try { File.Replace(At(b + Backup), At(b), null); }
                                    catch { Try(() => File.SetAttributes(At(b), attributes)); throw; }
                                }
                                else File.Move(At(b + Backup), At(b));
                            }
                        if (!Same(f, PluginDll) || !record.PreviousDll) Delete(f);
                    }
                    var folders = delete.Where(Inside).SelectMany(Parents).Concat(new[] { Runtime + @"\results", Runtime });
                    if (!others && whole) folders = folders.Concat(writable).Concat(new[] { @"BepInEx\patchers", @"BepInEx\plugins", @"BepInEx\core", "BepInEx" });
                    foreach (var d in folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length))
                        Try(() => { if (Directory.Exists(At(d)) && !Directory.EnumerateFileSystemEntries(At(d)).Any()) Directory.Delete(At(d)); });
                }
            }, "卸载");
            var result = record.PreviousDll ? "已恢复安装前的助手 DLL，原插件仍在游戏目录内" : "插件已卸载";
            var retained = ExistingUserFiles().ToList();
            if (Directory.Exists(At(Runtime)) && Directory.EnumerateFiles(At(Runtime), "*", SearchOption.AllDirectories).Any())
                retained.Add(Runtime);
            if (others && !handOver && record.Backup.Any(f => Same(f, Config) || Same(f, Proxy)))
                result += "。已还原原有启动配置，其他插件可能需要重新启用或修复引导";
            if (retained.Count > 0) result += "。保留文件 " + string.Join("、", retained);
            if (retainedBackups.Count > 0)
                result += "。保留备份 " + string.Join("、", retainedBackups.Select(f => f + Backup));
            if (archived.Count > 0)
                result += "。汉化卸载时可能还原旧备份，已另存当前文件 " + string.Join("、", archived);
            if (Has(Core)) result += (others ? "。还有别的插件在用 BepInEx，已保留引导"
                : record.LegacyLoader.Count != 0 ? "。原汉化引导已变化，已保留，请检查原引导和备份"
                : "。BepInEx 不是本程序装的，已保留原有引导");
            else if (whole) result += "。已移除助手安装的引导";
            if (Has(Config + Backup) && !handOver && !In(record.Backup, Config))
                result += "。保留未接管的启动配置副本 " + Config + Backup;
            return result + Notice + HistoryNotice + preserved.Notice;
        }

        /// <summary>引导可能从一开始就是汉化装的。即使助手没装引导，也要移交它见过的原件。</summary>
        void HandOver(InstallRecord record, List<string> retainedBackups, List<string> archived)
        {
            var zh = InstallRecord.Read(At(ZhRecord), zh: true);
            BindOriginals(record, zh);
            var preserve = record.Preserve.Concat(ExistingUserFiles().Where(f => !Same(f, Log) || !EmptyCreatedLog(record)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            zh.Loader.AddRange(record.Loader);
            zh.Backup.AddRange(record.Backup);
            var managesCore = In(zh.Loader, Core);
            if (record.Loader.Count == 0 && record.Backup.Count == 0 && !managesCore && !zh.SupportsPreserve)
            {
                if (Has(Pending)) throw Unclear();
                return;
            }
            if (zh.SupportsPreserve)
            {
                zh.Preserve.AddRange(preserve);
                foreach (var f in record.Loader.Concat(record.Backup).Where(LoaderFiles.ContainsKey))
                    if (zh.HasInstalledHashes && record.InstalledHashes.TryGetValue(f, out var expected))
                    {
                        if (zh.InstalledHashes.TryGetValue(f, out var prior) && prior != expected) throw Unclear();
                        zh.InstalledHashes[f] = expected;
                    }
                foreach (var path in zh.Backup.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!LoaderFiles.ContainsKey(path) && !In(loaderLeftovers, path)) throw Unclear();
                    if (!Has(path + Backup)) throw InvalidBackup(path);
                    var hash = FileHash(path + Backup);
                    if (zh.OriginalHashes.TryGetValue(path, out var known) && !Same(known, hash)) throw InvalidBackup(path);
                    zh.OriginalHashes[path] = hash;
                }
            }
            if (record.CreatedLog && !In(preserve, Log) && Has(Log) && !Filled(Log))
                zh.AssistantLogStamp = File.GetCreationTimeUtc(At(Log)).Ticks.ToString();

            // 旧汉化按 Backup 还原。先检查所有文件，避免后面才遇到锁或同名备份。
            var copies = new List<string>();
            var resuming = Has(Pending);
            var separate = new List<string>();
            // 旧汉化只会恢复清单内列出的备份。中断之后游戏刚生成的日志/缓存另存，
            // 不影响既有计划的逐字节核对。原有配置、插件和其它清单字段一项都不能放宽。
            var queued = resuming && !zh.SupportsPreserve ? InstallRecord.Read(At(Pending), zh: true) : null;
            if (!zh.SupportsPreserve && managesCore)
                foreach (var f in preserve.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (In(zh.Backup, f) || !Has(f)) continue;
                    // 旧版清单没有认领上次卸载留下的日志副本，不能删、覆盖或转交它。
                    // 在游戏目录保留当前内容，旧工具清理原路径也能找回。
                    if (VolatileFile(f) && (queued != null ? !In(queued.Backup, f) : Has(f + Backup) || Has(f + Backup + ".aga-part")))
                        separate.Add(f);
                    else copies.Add(f);
                }
            foreach (var f in preserve.Concat(zh.Backup.Where(f => In(loaderLeftovers, f)).Select(f => f + Backup))
                                      .Concat(new[] { ZhRecord }).Where(Has))
                using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }

            // 用准备移交的完整清单作进度记录。清单原子换入后记录同时消失。
            // 中断重试只认完全相同的移交计划，旧备份必须逐字节匹配，不能凭同名认领。
            zh.Backup.AddRange(copies);
            var pending = Pending;
            var manifest = new UTF8Encoding(false).GetBytes(zh.ToJson());
            if (Has(ZhMirror))
            {
                if (!zh.SupportsPreserve || FileHash(ZhRecord) != FileHash(ZhMirror) && !(resuming && Intact(ZhMirror, manifest)))
                    throw new UserError("汉化清单和副本不一致，请先修复汉化");
                using (File.Open(At(ZhMirror), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            if (resuming && !Intact(pending, manifest)) throw new UserError("汉化交接记录和原文件对不上。请保留当前目录，核对这份移交记录：" + pending);
            var unclaimedParts = new List<string>();
            foreach (var f in copies)
            {
                if (Has(f + Backup))
                {
                    if (!resuming) throw new UserError("已存在同名备份，未覆盖：" + f + Backup);
                    if (!Intact(f + Backup, File.ReadAllBytes(At(f))))
                    {
                        if (!VolatileFile(f)) throw InvalidBackup(f);
                        // 已有完整的移交计划，游戏后来重写了日志。不能用旧日志覆盖这次的新内容。
                        separate.Add(f);
                    }
                }
                var part = f + Backup + ".aga-part";
                if (!Has(part)) continue;
                if (resuming && !Has(f + Backup) && File.ReadAllBytes(At(part)).SequenceEqual(
                    File.ReadAllBytes(At(f)).Take((int)new FileInfo(At(part)).Length))) continue;
                if (!resuming || !VolatileFile(f))
                    throw new UserError("已存在同名备份，请将它移到游戏目录外存好后重试：" + part);
                // 不能证明是半份旧日志。既不删除它，也不拿它当备份，另用唯一临时名完成当前复制。
                unclaimedParts.Add(part);
            }
            // 旧汉化卸载会直接换回 Backup。额外保留当前内容，按摘要去重，不覆盖任何同名文件。
            var snapshots = new Dictionary<string, string>();
            foreach (var f in retainedBackups.Concat(separate).Where(Has).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!In(zh.Backup, f) && !In(separate, f)) throw Unclear();
                var target = PreservedFiles.SavedName(root, f + ".aga-saved-", FileHash(f));
                archived.Add(target);
                if (!Has(target)) snapshots.Add(f, target);
                else if (FileHash(target) != FileHash(f)) throw new UserError("另存位置已有不同内容，请将它移到游戏目录外存好后重试：" + target);
            }
            var made = new List<string>();
            var staging = new List<string>();
            var mirrorCommitted = false;
            try
            {
                if (!resuming)
                {
                    var temp = At(pending) + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            stream.Write(manifest, 0, manifest.Length);
                            stream.Flush(true);
                        }
                        File.Move(temp, At(pending));
                        made.Add(pending);
                    }
                    finally { Try(() => File.Delete(temp)); }
                }
                foreach (var pair in snapshots)
                {
                    PreservedFiles.CopyVerified(At(pair.Key), At(pair.Value), FileHash(pair.Key));
                    made.Add(pair.Value);
                    if (FileHash(pair.Key) != FileHash(pair.Value)) throw new UserError("另存时文件发生变化，请先关闭占用程序再重试：" + pair.Key);
                }
                foreach (var f in copies)
                {
                    var target = f + Backup;
                    if (Has(target)) continue;
                    var part = target + ".aga-part";
                    if (In(unclaimedParts, part))
                    {
                        PreservedFiles.CopyVerified(At(f), At(target), FileHash(f));
                        made.Add(target);
                        continue;
                    }
                    if (resuming && Has(part)) RetrySharing(() => Delete(part));
                    staging.Add(part);
                    File.Copy(At(f), At(part));
                    RetrySharing(() => File.Move(At(part), At(target)));
                    made.Add(target);
                }
                if (zh.SupportsPreserve)
                {
                    var temp = At(ZhMirror) + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        File.Copy(At(pending), temp);
                        if (Has(ZhMirror)) ReplaceRecord(temp, ZhMirror);
                        else File.Move(temp, At(ZhMirror));
                        mirrorCommitted = true;
                    }
                    finally { Try(() => File.Delete(temp)); }
                }
                ReplaceRecord(At(pending), ZhRecord);
                if (unclaimedParts.Count != 0)
                    Notice += "。保留无法确认来源的临时文件 " + string.Join("、", unclaimedParts);
            }
            catch
            {
                if (mirrorCommitted) throw; // .aga-next 仍是完整计划，下次校验后继续
                // 占用方可能还握着刚写出的副本。先释放分片，失败时保留完整移交计划供重试。
                foreach (var file in staging.Concat(made.AsEnumerable().Reverse()))
                {
                    Try(() => RetrySharing(() => Delete(file)));
                    if (Has(file)) break;
                }
                throw;
            }
        }

        string PluginStamp(string path) => path.Substring(root.Length + 1) + "|" + Fingerprint(File.ReadAllBytes(path));

        IEnumerable<string> ExternalFiles()
        {
            // 词库、配置、许可文件和历史不会加载。用户放在任一插件子目录的其他 DLL 仍需要引导。
            return new[] { @"BepInEx\plugins", @"BepInEx\patchers" }.Select(At).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                .Where(f => Same(Path.GetExtension(f), ".dll") && !Same(f, At(PluginDll))
                    && !(Has(ZhRecord) && Same(f, At(ZhDll))));
        }

        static IEnumerable<string> Parents(string file)
        {
            for (var d = Path.GetDirectoryName(file); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)) yield return d;
        }

        /// <summary>记录文件谁都能改，只认游戏目录里面的路径。</summary>
        bool Inside(string relative)
        {
            try { return !Path.IsPathRooted(relative) && Path.GetFullPath(At(relative)).StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { return false; }
        }

        // ───── 公用 ─────

        void NotRunning() { if (GameProcess.Find(root) != 0) throw new UserError("游戏还开着。先关掉游戏，再点一次"); }

        // 系统刚扫描过新文件时可能短时间不共享删除权限。
        static void RetrySharing(Action operation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { operation(); return; }
                catch (IOException e) when (attempt < 12 && ((e.HResult & 0xFFFF) == 32 || (e.HResult & 0xFFFF) == 33))
                { System.Threading.Thread.Sleep(100); }
            }
        }

        // 只读属于原文件属性，移交后仍应为只读。失败时也不改变原目标属性。
        void ReplaceRecord(string source, string name)
        {
            var path = At(name);
            var attributes = File.GetAttributes(path);
            bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
            if (readOnly) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            try { RetrySharing(() => File.Replace(source, path, null)); }
            finally { if (readOnly && File.Exists(path)) File.SetAttributes(path, attributes); }
        }

        void Delete(string relative)
        {
            var path = At(relative);
            if (!File.Exists(path)) return;
            if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }

        void Guard(Action act, string what)
        {
            try { act(); }
            catch (UnauthorizedAccessException) { throw new NeedAdmin(); }
            catch (IOException e) when ((e.HResult & 0xFFFF) == 112 || (e.HResult & 0xFFFF) == 39)
            { throw new UserError("磁盘空间不足，操作没有完成。请不要删除原来的文件和备份。腾出空间后，用同一个版本再试一次。"); }
            // 225、226：系统说文件有病毒或已隔离
            catch (IOException e) when (e is FileNotFoundException || (e.HResult & 0xFFFF) == 225 || (e.HResult & 0xFFFF) == 226) { throw new UserError(AntiVirus); }
            catch (IOException e) { throw new UserError(what + "没有完成：" + e.Message.TrimEnd('。', '.') + "。请关掉游戏和占用这些文件的程序，再试一次"); }
        }

        static void Try(Action act) { try { act(); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } }

        InstallRecord ReadRecord(string path = Record, bool compare = true)
        {
            if (path == Record && recovered != null) return recovered;
            if (!Has(path) || adopting && path == Record) return new InstallRecord();
            var record = InstallRecord.Read(At(path));
            // 只接受本工具随包分发的路径。绝不能让清单里的任意游戏文件成为卸载目标。
            if (record.Plugin.Count != 1 || !Same(record.Plugin[0], PluginDll)
                || record.Loader.Any(f => !LoaderFiles.ContainsKey(f))
                || record.InstalledHashes.Keys.Any(f => !Same(f, PluginDll) && !LoaderFiles.ContainsKey(f))
                || record.LegacyLoader.Any(f => !LoaderFiles.ContainsKey(f))
                || record.LegacyBackup.Any(f => !LoaderFiles.ContainsKey(f) && !In(loaderLeftovers, f))
                || record.Preserve.Any(f => !In(loaderLeftovers, f))
                || record.Backup.Any(f => !LoaderFiles.ContainsKey(f) && !In(loaderLeftovers, f)))
                throw new UserError("助手安装记录包含无法确认的文件，未覆盖或删除。请核对 installed.json");
            if (compare && path == Record && Has(Mirror) && !ActiveTransaction)
            {
                var mirror = ReadRecord(Mirror);
                // 旧汉化会把自己登记过但已经被玩家清理的日志备份写回主清单。
                // 两边先排除确实不存在的日志/缓存副本，再比较其它全部字段。
                ForgetMissingHistory(record);
                ForgetMissingHistory(mirror);
                // 汉化 beta.2 补装丢失的代理时会给助手已拥有的原版配置另存一份，
                // 并只在主清单追加该项。两份内容都与安装原文相同才忽略这条重复授权。
                // 不接管额外的 .zhcn-backup，更不会拿它覆盖后来改动的配置。
                if (!Has(ZhRecord) && !Has(ZhDll) && In(record.Backup, Config) && !In(mirror.Backup, Config)
                    && In(mirror.Loader, Config) && Intact(Config, LoaderFiles[Config]) && Intact(Config + Backup, LoaderFiles[Config])
                    && (!mirror.HasInstalledHashes || mirror.InstalledHashes.TryGetValue(Config, out var expected) && expected == FileHash(Config)))
                    record.Backup.RemoveAll(f => Same(f, Config));
                if (!record.SameOwnership(mirror))
                {
                    // 汉化 beta.2 仅更新主清单。新增项必须恰好等于先前两份清单共同见证的移交。
                    // 仍从原归属出发，让 LegacyOwner 检查实际文件，不能靠主清单新增删除权。
                    // 若汉化已重装，也不能绕过它当前持有的清单。LegacyOwner 会排除它仍持有的项目。
                    if (!record.SameOwnership(mirror, transferred: true))
                        throw new UserError("助手的安装记录和它的副本对不上，没有改动任何文件。请保留现场，把同一次安装的记录和副本放回去再试。");
                    record.Loader.Clear();
                    record.Loader.AddRange(mirror.Loader);
                    record.Backup.Clear();
                    record.Backup.AddRange(mirror.Backup);
                }
                record.Preserve.AddRange(mirror.Preserve.Where(f => !In(record.Preserve, f)));
            }
            return record;
        }

        // 汉化 beta.1 不移交引导。较新版移交后，主记录损坏时副本也要能识别原归属。
        // 只记下亲眼见过的清单，并在汉化卸载且没有第三方替换文件时接手。
        void LegacyOwner(InstallRecord record, bool removing = false)
        {
            if (Has(ZhDll) && !Has(ZhRecord)) return; // 手动汉化
            var zh = Has(ZhRecord) ? InstallRecord.Read(At(ZhRecord), zh: true) : null;
            // 不能因出现一份新汉化清单就忘掉上一次的归属。Z1 卸掉后全新装 Z2，其 Loader 可能为空。
            var prior = record.LegacyLoader.Where(f => !In(record.Loader, f) && (zh == null || !In(zh.Loader, f))).ToList();
            if (prior.Any(f => !LoaderFiles.ContainsKey(f) || Has(f) && !Same(f, Config) && !Intact(f, LoaderFiles[f])))
            {
                if (removing && zh == null) return; // 原工具已卸载，引导被另行替换。只移除助手。
                throw new UserError("原汉化引导文件已变化，无法确认归属，未删除或覆盖");
            }
            record.Loader.AddRange(prior);
            record.Backup.AddRange(record.LegacyBackup.Where(f => (LoaderFiles.ContainsKey(f) || In(loaderLeftovers, f))
                && !In(record.Backup, f) && (zh == null || !In(zh.Backup, f))));
            record.LegacyLoader.Clear();
            record.LegacyBackup.Clear();
            if (zh != null && In(zh.Plugin, ZhDll))
            {
                record.LegacyLoader.AddRange(zh.Loader.Where(LoaderFiles.ContainsKey));
                record.LegacyBackup.AddRange(zh.Backup.Where(f => LoaderFiles.ContainsKey(f) || In(loaderLeftovers, f)));
            }
        }

        void CheckVersion(InstallRecord record, bool installing = true)
        {
            if (Has(PluginDll + Backup) && (!record.PreviousDll
                || Fingerprint(File.ReadAllBytes(At(PluginDll + Backup))) != record.PreviousHash))
                throw new UserError("旧插件备份与安装记录不符，可能被旧安装器覆盖。请保留现场，恢复同一份备份中的 installed.json 和原插件备份后重试");
            var target = GameFolder.BundledVersion;
            var installed = GameFolder.VersionOf(At(PluginDll));
            var localBuildRemoval = !installing && record.Version == "0.1.0" && installed == record.Version
                && target.StartsWith("0.1.0-beta.", StringComparison.Ordinal) && KnownLegacyPlugin(record.Version, FileHash(PluginDll));
            if (!localBuildRemoval && (ReleaseVersion.Newer(record.Version, target) || ReleaseVersion.Newer(installed, target)
                || ReleaseVersion.Newer(GameFolder.VersionOf(At(PluginDll + Old)), target)))
                throw new UserError("游戏中已有更高版本的助手，已阻止降级。请使用最新启动器");
            if (Has(@"BepInEx\plugins\AliceGearAssistant.dll"))
                throw new UserError("plugins 根目录另有同名旧插件，可能重复加载。请先把那份 DLL 移出游戏目录并保留备份");
        }

        static Dictionary<string, byte[]> loader;

        /// <summary>随程序带的 BepInEx 官方压缩包：装到哪里 → 内容。</summary>
        static Dictionary<string, byte[]> LoaderFiles
        {
            get
            {
                if (loader != null) return loader;
                var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                using (var zip = new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("loader.zip")))
                    foreach (var e in zip.Entries.Where(e => e.Name.Length > 0))
                        using (var from = e.Open())
                        using (var to = new MemoryStream())
                        {
                            from.CopyTo(to);
                            files[e.FullName.Replace('/', '\\')] = to.ToArray();
                        }
                return loader = files;
            }
        }
    }
}
