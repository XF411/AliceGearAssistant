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
    /// 只写包里带的文件；写到一半出错就全部还原。装过什么记在 installed.json，卸载时只删记下的和运行时生成的。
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
        const string AntiVirus = "文件刚写好就不见了，多半是被杀毒软件删了。请把游戏文件夹加进杀毒软件的信任区，再装一次";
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
        bool adopting;
        InstallRecord recovered;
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
            if (pending == null && Has(Journal)) return LoaderState.Broken;
            if (pending == null) CheckTemporaryFiles();
            var recovery = pending == null && NeedsRecovery();
            var record = pending ?? (recovery ? (Has(Mirror) ? ReadRecord(Mirror) : new InstallRecord()) : ReadRecord());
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
                        problem = "现有引导不是兼容的 BepInEx 5，已保留原文件：" + file;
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
        bool KeepBoth(string name) => VolatileFile(name) && Has(name + Backup)
            && (!Has(name) || FileHash(name) != FileHash(name + Backup));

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
            if (Has(ZhMirror) && FileHash(ZhMirror) != FileHash(ZhRecord))
                throw new UserError("汉化清单和副本不一致，请先修复汉化");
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
            Guard(() => { Write(order); adopting = false; recovered = null; if (share) Share(); }, "安装");
            // 杀毒软件常在写完后把 winhttp.dll 删掉
            System.Threading.Thread.Sleep(300);
            if (order.Any(f => !Intact(f.Key, f.Value))) throw new UserError(AntiVirus);
        }

        /// <summary>先全部写成临时文件，再一起换上去。中途出错就还原。</summary>
        void Write(List<KeyValuePair<string, byte[]>> files)
        {
            CheckTemporaryFiles();
            var made = new List<string>();
            var swapped = new List<string>();
            var staged = new List<string>();
            var ownJournal = false;
            try
            {
                foreach (var f in files)
                {
                    for (var d = Path.GetDirectoryName(At(f.Key)); !Directory.Exists(d); d = Path.GetDirectoryName(d)) made.Add(d);
                    Directory.CreateDirectory(Path.GetDirectoryName(At(f.Key)));
                    using (var output = new FileStream(At(f.Key + Fresh), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        staged.Add(f.Key);
                        output.Write(f.Value, 0, f.Value.Length);
                        output.Flush(true);
                    }
                }
                // 只有本次清单、镜像和所有待换入文件已齐，才允许开始换位。
                var plan = files.Select(f => f.Key + "|" + FileHash(f.Key) + "|" + Fingerprint(f.Value)).ToArray();
                using (var stream = new FileStream(At(Journal), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    ownJournal = true;
                    foreach (var line in plan) writer.WriteLine(line);
                    writer.Flush();
                    stream.Flush(true);
                }
                foreach (var f in files.Select(f => f.Key))
                {
                    if (Has(f)) File.Move(At(f), At(f) + Old);
                    swapped.Add(f);
                    File.Move(At(f) + Fresh, At(f));
                }
            }
            catch
            {
                foreach (var f in swapped.AsEnumerable().Reverse())
                    Try(() => { if (Has(f + Old)) { Delete(f); File.Move(At(f) + Old, At(f)); } else if (!Has(f + Fresh)) Delete(f); });
                foreach (var f in staged) Try(() => Delete(f + Fresh));
                if (ownJournal) Try(() => Delete(Journal));
                foreach (var d in made.Distinct().OrderByDescending(d => d.Length)) Try(() => Directory.Delete(d));
                throw;
            }
            foreach (var f in files) Delete(f.Key + Old);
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
                if (!Has(Mirror)) throw;
                ReadRecord(Mirror);
                return true;
            }
            if (!Has(Mirror)) return false;
            // 旧 EXE 回写无副本格式，必须由实际装入的旧 DLL 同时证明版本。
            return !current.SupportsPreserve && Same(GameFolder.VersionOf(At(PluginDll)), current.Version)
                && ReleaseVersion.Newer(ReadRecord(Mirror).Version, current.Version);
        }

        string FileHash(string file) => Has(file) ? Fingerprint(File.ReadAllBytes(At(file))) : "-";

        IEnumerable<string> TransactionPaths() => new[] { Record, Mirror, PluginDll }.Concat(LoaderFiles.Keys)
            .Concat(LoaderFiles.Keys.Concat(loaderLeftovers).Concat(new[] { PluginDll }).Select(f => f + Backup));

        static UserError Unclear() => new UserError("助手安装记录包含无法确认的文件，未覆盖或删除。请核对 installed.json");

        void CheckTemporaryFiles()
        {
            if (Has(Journal) || TransactionPaths().Any(f => Has(f + Old) || Has(f + Fresh))) throw Unclear();
        }

        // 只有受本次事务记录约束的临时文件才可接续。逐项验证路径、原件及新件摘要，先只读再换入。
        void CompleteTransaction()
        {
            if (!Has(Journal)) { CheckTemporaryFiles(); return; }
            var plan = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            var allowed = new HashSet<string>(TransactionPaths(), StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadAllLines(At(Journal)))
            {
                var fields = line.Split('|');
                if (fields.Length != 3 || !allowed.Contains(fields[0]) || plan.ContainsKey(fields[0])
                    || fields[2].Length != 64 || fields[1] != "-" && fields[1].Length != 64) throw Unclear();
                plan.Add(fields[0], fields);
            }
            if (!plan.ContainsKey(Record) || !plan.ContainsKey(Mirror) || plan[Record][2] != plan[Mirror][2]
                || allowed.Any(f => !plan.ContainsKey(f) && (Has(f + Fresh) || Has(f + Old)))) throw Unclear();
            foreach (var pair in plan)
            {
                var f = pair.Key;
                var before = pair.Value[1];
                var after = pair.Value[2];
                var actual = FileHash(f);
                if (Has(f + Fresh))
                {
                    if (FileHash(f + Fresh) != after || (Has(f + Old) ? actual != "-" : actual != before)) throw Unclear();
                }
                else if (actual != after) throw Unclear();
                if (Has(f + Old) && FileHash(f + Old) != before) throw Unclear();
            }
            var next = ReadRecord(Has(Record + Fresh) ? Record + Fresh : Record);
            // 恢复不是写入前置清理。复合冲突也必须在第一处换入之前拒绝。
            if (Inspect(out var conflict, next) == LoaderState.Conflict) throw new UserError(conflict);
            if (Has(ZhMirror) && FileHash(ZhMirror) != FileHash(ZhRecord)) throw Unclear();
            if (Has(ZhRecord) && !Has(ZhDll)) throw Unclear();
            if (Has(ZhRecord) && Has(ZhDll))
            {
                var zh = InstallRecord.Read(At(ZhRecord), zh: true);
                foreach (var name in zh.Backup)
                {
                    if (!LoaderFiles.ContainsKey(name) && !In(loaderLeftovers, name)) throw Unclear();
                    if (!Has(name + Backup) || zh.OriginalHashes.TryGetValue(name, out var hash)
                        && !Same(hash, FileHash(name + Backup))) throw InvalidBackup(name);
                }
            }
            foreach (var pair in plan)
            {
                var f = pair.Key;
                if (Same(f, PluginDll) && pair.Value[2] != Fingerprint(GameFolder.BundledPlugin)) throw Unclear();
                if (f.EndsWith(Backup, StringComparison.OrdinalIgnoreCase))
                {
                    var original = f.Substring(0, f.Length - Backup.Length);
                    var expected = Same(original, PluginDll) ? next.PreviousHash :
                        next.OriginalHashes.TryGetValue(original, out var h) ? h : null;
                    if (pair.Value[1] != "-" || expected != pair.Value[2]) throw Unclear();
                }
                if (LoaderFiles.ContainsKey(f) && !Same(f, Config) && Fingerprint(LoaderFiles[f]) != pair.Value[2]) throw Unclear();
                if (LoaderFiles.ContainsKey(f) && !In(next.Loader, f) && !In(next.Backup, f)
                    && (pair.Value[1] != "-" || Fingerprint(LoaderFiles[f]) != pair.Value[2])) throw Unclear();
            }
            foreach (var original in next.Backup.Concat(next.LegacyBackup).Concat(next.PreviousDll ? new[] { PluginDll } : new string[0]))
            {
                var path = original + Backup;
                var hash = Same(original, PluginDll) ? next.PreviousHash :
                    next.OriginalHashes.TryGetValue(original, out var stored) ? stored : null;
                if (!plan.ContainsKey(path) && (!Has(path) || !string.IsNullOrEmpty(hash) && FileHash(path) != hash))
                {
                    if (!next.Restoring || Has(path) || !Has(original) || FileHash(original) != hash) throw Unclear();
                }
            }
            foreach (var f in plan.Keys.SelectMany(f => new[] { f, f + Old, f + Fresh }).Concat(new[] { Journal, PluginDll, PluginDll + Backup })
                .Concat(next.Backup.Concat(next.LegacyBackup).Select(f => f + Backup)).Where(Has))
                using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            foreach (var f in plan.Keys.Where(f => Has(f + Fresh)))
            {
                if (Has(f)) File.Move(At(f), At(f + Old));
                File.Move(At(f + Fresh), At(f));
            }
            foreach (var f in plan.Keys) Delete(f + Old);
            Delete(Journal);
        }

        static UserError InvalidBackup(string name) =>
            new UserError("原件备份校验失败，请保留现场，恢复同一次安装的原件备份后重试：" + name + Backup);

        // 旧汉化的 Backup 在另一方卸载后可能转入自己的 backup，也可能只剩 legacyZhBackup。
        // 在第一次见到备份时就留存指纹，之后以已知值为准。不得在卸载时把当前内容当成历史指纹。
        void BindOriginals(InstallRecord record, InstallRecord zh, Dictionary<string, byte[]> staged = null)
        {
            var names = record.Backup.Concat(record.LegacyBackup);
            if (zh != null) names = names.Concat(zh.Backup);
            var mirror = Has(Mirror) ? ReadRecord(Mirror) : null;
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
                        throw new UserError("旧版汉化没有留下备份的校验值，下面这个文件和备份内容不同，助手分不清哪份是原件，所以没有改动任何文件。请把两份都复制到游戏目录以外，按更新说明核对后再试：" + name);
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
        }

        void Recover(bool installing = false)
        {
            Guard(() =>
            {
                CheckPartnerTransaction();
                if (Has(Pending) && (!Has(ZhRecord) || !Has(ZhDll))) throw Unclear();
                if (installing && Has(Pending)) throw new UserError("上次向汉化移交尚未完成，请先用新版助手重试卸载");
                CompleteTransaction();
                // 主清单损坏时只在内存读取副本。直到安装提交或卸载完成，不修写任何原件。
                if (NeedsRecovery())
                {
                    if (Has(Mirror)) recovered = ReadRecord(Mirror);
                    else if (installing && EmptyLegacyRecord()) adopting = true;
                    else throw new UserError("旧版没有可恢复的清单副本，请先点修复；现有插件将视为手装原件");
                }
                var record = ReadRecord();
                CheckVersion(record, installing);
                var originals = record.Backup.Concat(record.LegacyBackup).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (record.PreviousDll) originals.Add(PluginDll);
                foreach (var original in originals)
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
                    else if (record.Version == "0.1.0-beta.3" && !record.SupportsPreserve && !Has(Mirror)
                        && In(record.Loader, Core) && record.Loader.All(f => In(record.Backup, f) || !Has(f))
                        && Has(original) && (Same(original, Config) || Same(original, Proxy)))
                    {
                        // beta.3 锁住 DLL 时已放回配置、删完引导。只保留当前原件，不猜丢失的内容。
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
            Recover();
            if (Installed == null && recovered == null) throw new UserError("这里没有装插件");
            if (!Has(Record) && recovered == null) throw new UserError("找不到助手安装记录，无法确定原文件归属，未删除。请先恢复 installed.json 备份");
            var record = ReadRecord();
            LegacyOwner(record, removing: true);
            var whole = In(record.Loader, Core);
            var handOver = Has(ZhDll) && Has(ZhRecord);
            BindOriginals(record, handOver ? InstallRecord.Read(At(ZhRecord), zh: true) : null);
            var retainedBackups = record.Backup.Concat(record.LegacyBackup).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(KeepBoth).ToList();
            var archived = new List<string>();
            var others = handOver || ExternalFiles().Any(f => !In(record.ExistingPlugins, PluginStamp(f)));
            var delete = new List<string>();
            // 运行记录
            if (!record.PreviousDll && Directory.Exists(At(Runtime))) delete.AddRange(Directory.EnumerateFiles(At(Runtime), "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length + 1)));
            if (!others) delete.AddRange(record.Loader.Where(f => !In(record.Backup, f)));
            if (!others && !whole && record.CreatedLog && !Filled(Log) && !In(record.Preserve, Log) && !In(retainedBackups, Log)) delete.Add(Log);
            if (!others && whole && record.SupportsPreserve)
                delete.AddRange(loaderLeftovers.Where(f => !In(record.Preserve, f) && !In(record.Backup, f)));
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
                if (handOver) HandOver(record, retainedBackups, archived);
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
                    if (Directory.Exists(At(d)) && !Directory.EnumerateFileSystemEntries(At(d)).Any()) Directory.Delete(At(d));
            }, "卸载");
            var result = record.PreviousDll ? "已恢复安装前的助手 DLL，原插件仍在游戏目录内" : "插件已卸载";
            var retained = ExistingUserFiles().ToList();
            if (others && !handOver && record.Backup.Any(f => Same(f, Config) || Same(f, Proxy)))
                result += "。已还原原有启动配置，其他插件可能需要重新启用或修复引导";
            if (retained.Count > 0) result += "。保留文件 " + string.Join("、", retained);
            if (retainedBackups.Count > 0)
                result += "。保留备份 " + string.Join("、", retainedBackups.Select(f => f + Backup));
            if (archived.Count > 0)
                result += "。汉化卸载时可能还原旧备份，已另存当前文件 " + string.Join("、", archived);
            if (Has(Core)) return result + (others ? "。还有别的插件在用 BepInEx，已保留引导"
                : record.LegacyLoader.Count != 0 ? "。原汉化引导已变化，已保留，请检查原引导和备份"
                : "。BepInEx 不是本程序装的，已保留原有引导");
            return result + (!whole ? "" : retained.Count > 0 ? "。已移除助手安装的引导" : "，BepInEx 也一起删掉了");
        }

        /// <summary>引导可能从一开始就是汉化装的。即使助手没装引导，也要移交它见过的原件。</summary>
        void HandOver(InstallRecord record, List<string> retainedBackups, List<string> archived)
        {
            var zh = InstallRecord.Read(At(ZhRecord), zh: true);
            BindOriginals(record, zh);
            var preserve = record.SupportsPreserve ? record.Preserve : ExistingUserFiles().ToList();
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
                foreach (var path in zh.Backup.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!LoaderFiles.ContainsKey(path) && !In(loaderLeftovers, path)) throw Unclear();
                    if (!Has(path + Backup)) throw Unclear();
                    var hash = FileHash(path + Backup);
                    if (zh.OriginalHashes.TryGetValue(path, out var known) && !Same(known, hash)) throw Unclear();
                    zh.OriginalHashes[path] = hash;
                }
            }
            if (record.CreatedLog && !In(preserve, Log) && Has(Log) && !Filled(Log))
                zh.AssistantLogStamp = File.GetCreationTimeUtc(At(Log)).Ticks.ToString();

            // 旧汉化按 Backup 还原。先检查所有文件，避免后面才遇到锁或同名备份。
            var copies = new List<string>();
            if (!zh.SupportsPreserve && managesCore)
                foreach (var f in preserve.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (In(zh.Backup, f))
                    {
                        if (!Has(f + Backup)) throw new UserError("找不到原件备份，未卸载：" + f + Backup);
                    }
                    else if (Has(f)) copies.Add(f);
                }
            foreach (var f in preserve.Concat(zh.Backup.Where(f => In(loaderLeftovers, f)).Select(f => f + Backup))
                                      .Concat(new[] { ZhRecord }).Where(Has))
                using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }

            // 用准备移交的完整清单作进度记录。清单原子换入后记录同时消失。
            // 中断重试只认完全相同的移交计划，旧备份必须逐字节匹配，不能凭同名认领。
            zh.Backup.AddRange(copies);
            var pending = Pending;
            var manifest = new UTF8Encoding(false).GetBytes(zh.ToJson());
            var resuming = Has(pending);
            if (Has(ZhMirror))
            {
                if (!zh.SupportsPreserve || FileHash(ZhRecord) != FileHash(ZhMirror) && !(resuming && Intact(ZhMirror, manifest)))
                    throw new UserError("汉化清单和副本不一致，请先修复汉化");
                using (File.Open(At(ZhMirror), FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            if (resuming && !Intact(pending, manifest)) throw new UserError("已存在同名备份，未覆盖：" + pending);
            foreach (var f in copies)
            {
                if (Has(f + Backup) && (!resuming || !Intact(f + Backup, File.ReadAllBytes(At(f)))))
                    throw new UserError("已存在同名备份，未覆盖：" + f + Backup);
                var part = f + Backup + ".aga-part";
                if (Has(part) && (!resuming || Has(f + Backup) || !File.ReadAllBytes(At(part)).SequenceEqual(
                        File.ReadAllBytes(At(f)).Take((int)new FileInfo(At(part)).Length))))
                    throw new UserError("已存在同名备份，未覆盖：" + f + Backup + ".aga-part");
            }
            // 旧汉化卸载会直接换回 Backup。额外保留当前内容，按摘要去重，不覆盖任何同名文件。
            var snapshots = new Dictionary<string, string>();
            foreach (var f in retainedBackups.Where(Has))
            {
                if (!In(zh.Backup, f)) throw Unclear();
                var target = f + ".aga-saved-" + FileHash(f);
                archived.Add(target);
                if (!Has(target)) snapshots.Add(f, target);
                else if (FileHash(target) != FileHash(f)) throw Unclear();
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
                    File.Copy(At(pair.Key), At(pair.Value), false);
                    made.Add(pair.Value);
                    if (pair.Value != pair.Key + ".aga-saved-" + FileHash(pair.Value)) throw Unclear();
                }
                foreach (var f in copies)
                {
                    var target = f + Backup;
                    if (Has(target)) continue;
                    var part = target + ".aga-part";
                    if (resuming && Has(part)) Delete(part);
                    staging.Add(part);
                    File.Copy(At(f), At(part));
                    File.Move(At(part), At(target));
                    made.Add(target);
                }
                if (zh.SupportsPreserve)
                {
                    var temp = At(ZhMirror) + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        File.Copy(At(pending), temp);
                        if (Has(ZhMirror)) File.Replace(temp, At(ZhMirror), null);
                        else File.Move(temp, At(ZhMirror));
                        mirrorCommitted = true;
                    }
                    finally { Try(() => File.Delete(temp)); }
                }
                File.Replace(At(pending), At(ZhRecord), null);
            }
            catch
            {
                if (mirrorCommitted) throw; // .aga-next 仍是完整计划，下次校验后继续
                foreach (var file in staging.Concat(made.AsEnumerable().Reverse())) Try(() => Delete(file));
                throw;
            }
        }

        string PluginStamp(string path) => path.Substring(root.Length + 1) + "|" + Fingerprint(File.ReadAllBytes(path));

        IEnumerable<string> ExternalFiles()
        {
            var ours = At(PluginDir) + "\\";
            // 汉化还原手工词库后可能只剩资源，没有可加载的插件。
            var restored = !Has(ZhDll) && !Has(ZhRecord)
                ? new[] { "zh.pack", "zhfont.pack", "zhimages.pack" }.Select(f => Path.Combine(Path.GetDirectoryName(At(ZhDll)), f)).ToArray()
                : new string[0];
            return new[] { @"BepInEx\plugins", @"BepInEx\patchers" }.Select(At).Where(Directory.Exists)
                .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                .Where(f => !f.StartsWith(ours, StringComparison.OrdinalIgnoreCase) && !In(restored, f)
                    && (!Has(ZhRecord) || !f.StartsWith(Path.GetDirectoryName(At(ZhRecord)) + "\\", StringComparison.OrdinalIgnoreCase)));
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

        /// <summary>只读的文件直接删会报没有权限，先去掉只读。</summary>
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
            // 225、226：系统说文件有病毒或已隔离
            catch (IOException e) when (e is FileNotFoundException || (e.HResult & 0xFFFF) == 225 || (e.HResult & 0xFFFF) == 226) { throw new UserError(AntiVirus); }
            catch (IOException e) { throw new UserError(what + "没有完成：" + e.Message.TrimEnd('。', '.') + "。请关掉游戏和占用这些文件的程序，再试一次"); }
        }

        static void Try(Action act) { try { act(); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } }

        InstallRecord ReadRecord(string path = Record)
        {
            if (path == Record && recovered != null) return recovered;
            if (!Has(path) || adopting && path == Record) return new InstallRecord();
            var record = InstallRecord.Read(At(path));
            // 只接受本工具随包分发的路径。绝不能让清单里的任意游戏文件成为卸载目标。
            if (record.Plugin.Count != 1 || !Same(record.Plugin[0], PluginDll)
                || record.Loader.Any(f => !LoaderFiles.ContainsKey(f))
                || record.LegacyLoader.Any(f => !LoaderFiles.ContainsKey(f))
                || record.LegacyBackup.Any(f => !LoaderFiles.ContainsKey(f) && !In(loaderLeftovers, f))
                || record.Preserve.Any(f => !In(loaderLeftovers, f))
                || record.Backup.Any(f => !LoaderFiles.ContainsKey(f) && !In(loaderLeftovers, f)))
                throw new UserError("助手安装记录包含无法确认的文件，未覆盖或删除。请核对 installed.json");
            if (path == Record && Has(Mirror) && !Has(Journal))
            {
                var mirror = ReadRecord(Mirror);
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
            if (Has(ZhMirror) && !Has(ZhRecord)) throw Unclear();
            if (Has(ZhRecord) != Has(ZhDll))
            {
                if (Has(ZhRecord) || Has(ZhMirror)) throw Unclear();
                return; // 手动汉化
            }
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
                && target.StartsWith("0.1.0-beta.", StringComparison.Ordinal);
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
