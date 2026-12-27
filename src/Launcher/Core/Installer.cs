using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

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
        const string Proxy = "winhttp.dll", Config = "doorstop_config.ini", Log = @"BepInEx\LogOutput.log";
        const string Mirror = Record + ".recovery";
        const string Fresh = ".zhcn-new", Old = ".zhcn-old", Backup = ".zhcn-backup";
        const string AntiVirus = "文件刚写好就不见了，多半是被杀毒软件删了。请把游戏文件夹加进杀毒软件的信任区，再装一次";
        // 缺一个 BepInEx 就起不来
        static readonly string[] essentials = { Core, @"BepInEx\core\BepInEx.Preloader.dll", @"BepInEx\core\0Harmony.dll", @"BepInEx\core\Mono.Cecil.dll", @"BepInEx\core\MonoMod.RuntimeDetour.dll", @"BepInEx\core\MonoMod.Utils.dll" };
        // BepInEx 运行后自己生成的，不在安装记录里
        static readonly string[] loaderLeftovers = { @"BepInEx\config\BepInEx.cfg", Log, @"BepInEx\cache\chainloader_typeloader.dat", @"BepInEx\cache\harmony_interop_cache.dat" };
        // 运行时要往里写的地方
        static readonly string[] writable = { @"BepInEx\config", @"BepInEx\cache", Runtime };

        public static string Version { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion.Split('+')[0];

        readonly string root;
        bool adopting;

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

        LoaderState Inspect(out string problem)
        {
            problem = null;
            if (NeedsRecovery()) return LoaderState.Broken;
            var record = ReadRecord();
            CheckVersion(record);
            if (Has(PluginDll) && !Has(Record) || Has(Record) && !Has(Mirror) && record.SupportsPreserve || record.PreviousDll && !Has(PluginDll + Backup)
                || record.Backup.Any(f => !Has(f + Backup))) return LoaderState.Broken;
            if (Has(Record + Old) || Has(Record + Fresh) || Has(PluginDll + Old) || Has(PluginDll + Fresh))
                return LoaderState.Broken;
            if (Has(@"BepInEx\core\BepInEx.Core.dll")) { problem = "游戏里装着 BepInEx 6，插件要用 BepInEx 5，两个不能同时装。请先卸掉 BepInEx 6"; return LoaderState.Conflict; }
            if (Filled(Proxy) && !In(record.Loader, Proxy) && !Is64Bit(At(Proxy))) { problem = "游戏目录里的 winhttp.dll 是 32 位的，和游戏对不上。请先删掉它"; return LoaderState.Conflict; }
            var config = Filled(Config) ? File.ReadAllText(At(Config)) : "";
            var target = Regex.Match(config, @"^[ \t]*target_?assembly[ \t]*=[ \t]*(.*?)[ \t\r]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
            if (target.Length > 0 && !target.Trim('"').Replace('/', '\\').EndsWith(@"\BepInEx.Preloader.dll", StringComparison.OrdinalIgnoreCase)
                || Filled(Proxy) && !In(record.Loader, Proxy) && config == "" && !Has(Core))
            {
                problem = "游戏里装着别的 mod 工具，它也在用 winhttp.dll，会和本插件冲突。请先卸掉那个工具";
                return LoaderState.Conflict;
            }
            if (record.Loader.Count == 0 && !Has(Core) && !Has(Proxy) && !Has(Config)) return LoaderState.None;
            // 自己装的逐个核对内容；玩家自己的只看缺不缺
            foreach (var file in essentials.Where(f => Filled(f) && !In(record.Loader, f)))
            {
                try
                {
                    var assembly = AssemblyName.GetAssemblyName(At(file));
                    if (Same(file, Core) && (assembly.Name != "BepInEx" || assembly.Version.Major != 5))
                    {
                        problem = "现有引导不是兼容的 BepInEx 5，已保留原文件";
                        return LoaderState.Conflict;
                    }
                }
                catch (Exception e) when (e is BadImageFormatException || e is FileLoadException)
                {
                    problem = "已有引导文件损坏，助手不拥有此文件，请先修复原引导：" + file;
                    return LoaderState.Conflict;
                }
            }
            var ours = LoaderFiles.Where(f => In(record.Loader, f.Key) && !Same(f.Key, Config)).All(f => Intact(f.Key, f.Value));
            if (config.Length > 0 && !HasEnableSwitch(config))
            {
                problem = "无法识别 doorstop_config.ini，已保留原件，请恢复正常的 BepInEx 5 配置后重试";
                return LoaderState.Conflict;
            }
            if (Intact(Proxy, LoaderFiles[Proxy]) && !ModernTarget(config)) return LoaderState.Broken;
            return ours && essentials.All(Filled) && Filled(Proxy) && config != "" && !IsDisabled(config) ? LoaderState.Good : LoaderState.Broken;
        }

        static string Fingerprint(byte[] data)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
        }

        // 文件可能是玩家保留的空占位，不能用长度推断归属。
        IEnumerable<string> ExistingUserFiles() => loaderLeftovers.Where(Has);

        static bool ModernTarget(string config)
        {
            var section = Regex.Match(config, @"^[ \t]*\[General\][ \t]*\r?\n(?<body>.*?)(?=^[ \t]*\[|\z)",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.Singleline);
            return section.Success && Regex.IsMatch(section.Groups["body"].Value,
                @"^[ \t]*target_assembly[ \t]*=[ \t]*""?BepInEx[\\/]core[\\/]BepInEx\.Preloader\.dll""?[ \t\r]*$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }

        bool Intact(string path, byte[] data) => Has(path) && new FileInfo(At(path)).Length == data.Length && File.ReadAllBytes(At(path)).SequenceEqual(data);

        static bool HasEnableSwitch(string config) => Regex.IsMatch(config, @"^[ \t]*enabled[ \t]*=[ \t]*(true|false)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        static bool IsDisabled(string config) => Regex.IsMatch(config, @"^[ \t]*enabled[ \t]*=[ \t]*false", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        static bool Is64Bit(string dll)
        {
            using (var r = new BinaryReader(new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
            {
                if (r.BaseStream.Length < 0x40) return false;
                r.BaseStream.Position = 0x3C;
                var header = r.ReadInt32();
                if (header < 0 || header + 6 > r.BaseStream.Length) return false;
                r.BaseStream.Position = header + 4;
                return r.ReadUInt16() == 0x8664;
            }
        }

        // ───── 安装 ─────

        /// <summary>安装、更新、修复都是它。share 表示普通权限写不进这里，要给游戏留几个能写的地方。</summary>
        public void Install(bool share = false)
        {
            NotRunning();
            Recover(installing: true);
            var state = Loader(out var problem);
            if (state == LoaderState.Conflict) throw new UserError(problem);
            var record = ReadRecord();
            LegacyOwner(record);
            var shared = Has(ZhRecord) && Has(ZhDll) ? InstallRecord.Read(At(ZhRecord), zh: true) : null;
            var partner = shared?.Loader ?? new List<string>();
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
            if (!Has(Record) || adopting)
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
            var whole = !Has(Core) && record.Loader.Count == 0 && partner.Count == 0;      // 整套都由我们装
            // 已有可用配置或代理时只补缺失的一方，保留玩家设置。
            foreach (var f in LoaderFiles)
            {
                var path = f.Key;
                if (In(record.Loader, path)) { if (Same(path, Config) ? !Filled(path) : !Intact(path, f.Value)) Put(path, f.Value); }
                else if (Same(path, Proxy) || Same(path, Config)) { if (!Filled(path)) Put(path, f.Value); }
                else if (!Filled(path) && (whole || In(essentials, path))) Put(path, f.Value);
            }
            if (!files.ContainsKey(Config))
            {
                var config = File.ReadAllText(At(Config));
                if ((files.ContainsKey(Proxy) || Intact(Proxy, LoaderFiles[Proxy])) && !ModernTarget(config))
                    Put(Config, LoaderFiles[Config], In(record.Loader, Config));
                else if (IsDisabled(config)) Put(Config, new UTF8Encoding(false).GetBytes(Regex.Replace(config, @"^([ \t]*enabled[ \t]*=[ \t]*)false", "$1true", RegexOptions.Multiline | RegexOptions.IgnoreCase)), In(record.Loader, Config));
            }
            if ((!Has(Record) || adopting) && Has(PluginDll))
            {
                if (Has(PluginDll + Backup)) throw new UserError("已存在旧插件备份，未覆盖：" + PluginDll + Backup);
                files[PluginDll + Backup] = File.ReadAllBytes(At(PluginDll));
                record.PreviousDll = true;
                record.PreviousHash = Fingerprint(files[PluginDll + Backup]);
            }
            files[PluginDll] = GameFolder.BundledPlugin;
            record.Version = Version;
            record.Plugin.Clear();
            record.Plugin.Add(PluginDll);

            // 记录第一个换上去：装到一半断电，也知道哪些是自己的
            if (share && !Has(Log)) record.CreatedLog = true;
            var manifest = new UTF8Encoding(false).GetBytes(record.ToJson());
            var order = new List<KeyValuePair<string, byte[]>>
            {
                new KeyValuePair<string, byte[]>(Record, manifest),
                new KeyValuePair<string, byte[]>(Mirror, manifest),
            };
            order.AddRange(files.OrderBy(f => f.Key.EndsWith(Backup) ? 0 : 1));
            Guard(() => { Write(order); adopting = false; if (share) Share(); }, "安装");
            // 杀毒软件常在写完后把 winhttp.dll 删掉
            System.Threading.Thread.Sleep(300);
            if (order.Any(f => !Intact(f.Key, f.Value))) throw new UserError(AntiVirus);
        }

        /// <summary>先全部写成临时文件，再一起换上去。中途出错就还原。</summary>
        void Write(List<KeyValuePair<string, byte[]>> files)
        {
            var made = new List<string>();
            var swapped = new List<string>();
            try
            {
                foreach (var f in files)
                {
                    for (var d = Path.GetDirectoryName(At(f.Key)); !Directory.Exists(d); d = Path.GetDirectoryName(d)) made.Add(d);
                    Directory.CreateDirectory(Path.GetDirectoryName(At(f.Key)));
                    File.WriteAllBytes(At(f.Key) + Fresh, f.Value);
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
                foreach (var f in files) Try(() => Delete(f.Key + Fresh));
                foreach (var d in made.Distinct().OrderByDescending(d => d.Length)) Try(() => Directory.Delete(d));
                throw;
            }
            foreach (var f in files) Try(() => Delete(f.Key + Old));
        }

        /// <summary>上次装到一半被打断（断电、强行结束）：换下来还没换上的放回去，临时文件清掉。</summary>
        // 不凭文件名认领未知的引导。旧版没有副本时，仅把空记录及明显截断的空对象视作手装。
        bool EmptyLegacyRecord()
        {
            if (!Has(Record) || Has(Mirror) || !Has(PluginDll)) return false;
            var text = File.ReadAllText(At(Record)).Trim();
            if (text != "" && text != "{" && text != "{}") return false;
            try { return AssemblyName.GetAssemblyName(At(PluginDll)).Name == "AliceGearAssistant"; }
            catch (BadImageFormatException) { return false; }
        }

        bool NeedsRecovery()
        {
            if (!Has(Record)) return Has(Mirror);
            try
            {
                var current = ReadRecord();
                if (!Has(Mirror)) return false;
                if (!current.PreviousDll && Has(PluginDll + Backup)) return true;
                return !current.SupportsPreserve && ReleaseVersion.Newer(ReadRecord(Mirror).Version, current.Version);
            }
            catch (UserError)
            {
                if (EmptyLegacyRecord()) return true;
                if (!Has(Mirror)) throw;
                ReadRecord(Mirror);
                return true;
            }
        }

        void Recover(bool installing = false)
        {
            var paths = new[] { Record, Mirror, PluginDll }.Concat(LoaderFiles.Keys)
                .Concat(LoaderFiles.Keys.Concat(loaderLeftovers).Concat(new[] { PluginDll }).Select(f => f + Backup));
            Guard(() =>
            {
                // 先检查版本和归属。旧 EXE 即使遇到中断的新版，也不能先清理掉它的事务文件。
                if (!Has(Record) && Has(Record + Old))
                {
                    CheckVersion(ReadRecord(Record + Old));
                    File.Move(At(Record + Old), At(Record));
                }
                if (NeedsRecovery())
                {
                    if (Has(Mirror))
                    {
                        var saved = ReadRecord(Mirror);
                        CheckVersion(saved);
                        var repair = At(Record + ".repair-" + Guid.NewGuid().ToString("N"));
                        try
                        {
                            File.Copy(At(Mirror), repair);
                            if (Has(Record)) File.Replace(repair, At(Record), null);
                            else File.Move(repair, At(Record));
                        }
                        finally { Try(() => File.Delete(repair)); }
                    }
                    else if (installing && EmptyLegacyRecord())
                    {
                        CheckVersion(new InstallRecord());
                        adopting = true;
                    }
                    else throw new UserError("旧版没有可恢复的清单副本，请先点修复；现有插件将视为手装原件");
                }
                var record = ReadRecord();
                CheckVersion(record);
                var originals = record.Backup.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (record.PreviousDll) originals.Add(PluginDll);
                foreach (var original in originals)
                {
                    var path = original + Backup;
                    var hash = Same(original, PluginDll) ? record.PreviousHash :
                        record.OriginalHashes.TryGetValue(original, out var stored) ? stored : null;
                    if (Has(path))
                    {
                        if (!string.IsNullOrEmpty(hash) && Fingerprint(File.ReadAllBytes(At(path))) != hash)
                            throw new UserError("原件备份校验失败，未覆盖：" + path);
                        continue;
                    }
                    // 记录先于备份换入时断电。只有临时备份与尚未替换的原件一致才可接续。
                    if (Has(path + Fresh) && Intact(original, File.ReadAllBytes(At(path + Fresh)))
                        && (string.IsNullOrEmpty(hash) || Fingerprint(File.ReadAllBytes(At(path + Fresh))) == hash))
                        File.Move(At(path + Fresh), At(path));
                    // 卸载已移回原件但还没删清单。校验后重建备份，安装和卸载都能再次执行。
                    else if (Has(original) && !string.IsNullOrEmpty(hash) && Fingerprint(File.ReadAllBytes(At(original))) == hash)
                        File.Copy(At(original), At(path));
                    else throw new UserError("缺少安装前原件备份，保留现场，未继续：" + path);
                }
                foreach (var f in paths)
                {
                    if (Has(f + Old))
                    {
                        if (Has(f)) Delete(f + Old);
                        else File.Move(At(f) + Old, At(f));
                    }
                    Delete(f + Fresh);
                }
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
            NotRunning();
            Recover();
            if (Installed == null) throw new UserError("这里没有装插件");
            if (!Has(Record)) throw new UserError("找不到助手安装记录，无法确定原文件归属，未删除。请先恢复 installed.json 备份");
            var record = ReadRecord();
            LegacyOwner(record);
            var whole = In(record.Loader, Core);
            var handOver = Has(ZhDll) && Has(ZhRecord);
            var others = handOver || ExternalFiles().Any(f => !In(record.ExistingPlugins, PluginStamp(f)));
            var delete = new List<string>();
            // 运行记录
            if (!record.PreviousDll && Directory.Exists(At(Runtime))) delete.AddRange(Directory.EnumerateFiles(At(Runtime), "*", SearchOption.AllDirectories).Select(f => f.Substring(root.Length + 1)));
            if (!others) delete.AddRange(record.Loader.Where(f => !In(record.Backup, f)));
            if (!others && !whole && record.CreatedLog && !Filled(Log) && !In(record.Preserve, Log)) delete.Add(Log);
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
                foreach (var b in restore)
                    if (!Has(b + Backup)) throw new UserError("找不到原件备份，未卸载：" + b + Backup);
                foreach (var f in delete.Concat(restore).Concat(restore.Select(b => b + Backup)).Where(Inside).Where(Has))
                    using (File.Open(At(f), FileMode.Open, FileAccess.Read, FileShare.None)) { }
                // 对旧版移交来的备份也先写入原件指纹，以便恢复到一半时能安全重试。
                if (!handOver && record.Backup.Any(b => !record.OriginalHashes.ContainsKey(b)))
                {
                    foreach (var path in record.Backup) record.OriginalHashes[path] = Fingerprint(File.ReadAllBytes(At(path + Backup)));
                    var saved = new UTF8Encoding(false).GetBytes(record.ToJson());
                    Write(new List<KeyValuePair<string, byte[]>>
                    {
                        new KeyValuePair<string, byte[]>(Record, saved),
                        new KeyValuePair<string, byte[]>(Mirror, saved),
                    });
                }
                if (handOver) HandOver(record);
                foreach (var f in delete.Distinct(StringComparer.OrdinalIgnoreCase).Where(Inside))
                {
                    if (Same(f, PluginDll))
                        foreach (var b in restore)
                        {
                            if (Has(b)) File.Replace(At(b + Backup), At(b), null);
                            else File.Move(At(b + Backup), At(b));
                        }
                    if (!Same(f, PluginDll) || !record.PreviousDll) Delete(f);
                }
                var folders = delete.Where(Inside).SelectMany(Parents).Concat(new[] { Runtime + @"\results", Runtime });
                if (!others && whole) folders = folders.Concat(writable).Concat(new[] { @"BepInEx\patchers", @"BepInEx\plugins", @"BepInEx\core", "BepInEx" });
                foreach (var d in folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d.Length))
                    if (Directory.Exists(At(d)) && !Directory.EnumerateFileSystemEntries(At(d)).Any()) Directory.Delete(At(d));
            }, "卸载");
            if (record.PreviousDll) return "已恢复安装前的助手 DLL，原插件仍在游戏目录内";
            return "插件已卸载" + (!whole ? "。BepInEx 不是本程序装的，留着没动" : others ? "。还有别的插件在用 BepInEx，留着没动" : "，BepInEx 也一起删掉了");
        }

        /// <summary>BepInEx 是本程序装的，但汉化还在用：把清单并进汉化的安装记录，由最后卸载的那个收尾。</summary>
        void HandOver(InstallRecord record)
        {
            const string theirs = ZhRecord;
            if (record.Loader.Count == 0 && record.Backup.Count == 0) return;
            var zh = InstallRecord.Read(At(theirs), zh: true);
            var preserve = record.SupportsPreserve ? record.Preserve : ExistingUserFiles().ToList();
            if (zh.SupportsPreserve) zh.Preserve.AddRange(preserve);
            if (record.CreatedLog && !In(preserve, Log) && Has(Log) && !Filled(Log))
                zh.AssistantLogStamp = File.GetCreationTimeUtc(At(Log)).Ticks.ToString();
            zh.Loader.AddRange(record.Loader);
            zh.Backup.AddRange(record.Backup);
            var path = At(theirs);
            var tmp = path + ".aga-" + Guid.NewGuid().ToString("N");
            var copied = new List<string>();
            try
            {
                // 旧汉化不认识 Preserve，但两个已发布版本都支持用 Backup 还原这些原件。
                if (!zh.SupportsPreserve && In(record.Loader, Core))
                    foreach (var f in preserve.Where(Has).Where(f => !In(zh.Backup, f)))
                    {
                        if (Has(f + Backup)) throw new UserError("已存在同名备份，未覆盖：" + f + Backup);
                        File.Copy(At(f), At(f + Backup));
                        copied.Add(f + Backup);
                        zh.Backup.Add(f);
                    }
                File.WriteAllText(tmp, zh.ToJson(), new UTF8Encoding(false));
                File.Replace(tmp, path, null);
            }
            catch
            {
                foreach (var copy in copied) Try(() => Delete(copy));
                throw;
            }
            finally { Try(() => File.Delete(tmp)); }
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
            if (!Has(path) || adopting && path == Record) return new InstallRecord();
            var record = InstallRecord.Read(At(path));
            // 只接受本工具随包分发的路径。绝不能让清单里的任意游戏文件成为卸载目标。
            if (record.Plugin.Count != 1 || !Same(record.Plugin[0], PluginDll)
                || record.Loader.Any(f => !LoaderFiles.ContainsKey(f))
                || record.Preserve.Any(f => !In(loaderLeftovers, f))
                || record.Backup.Any(f => !LoaderFiles.ContainsKey(f) && !In(loaderLeftovers, f)))
                throw new UserError("助手安装记录包含无法确认的文件，未覆盖或删除。请核对 installed.json");
            return record;
        }

        // 汉化 beta.1 不移交引导。较新版移交后，主记录损坏时副本也要能识别原归属。
        // 只记下亲眼见过的清单，并在汉化卸载且没有第三方替换文件时接手。
        void LegacyOwner(InstallRecord record)
        {
            if (Has(ZhRecord) && Has(ZhDll))
            {
                var zh = InstallRecord.Read(At(ZhRecord), zh: true);
                record.LegacyLoader.Clear();
                record.LegacyBackup.Clear();
                if (In(zh.Plugin, ZhDll))
                {
                    record.LegacyLoader.AddRange(zh.Loader.Where(LoaderFiles.ContainsKey));
                    record.LegacyBackup.AddRange(zh.Backup.Where(f => Same(f, Proxy) || Same(f, Config)));
                }
            }
            else if (!Has(ZhRecord) && !Has(ZhDll))
            {
                if (record.LegacyLoader.Any(f => !LoaderFiles.ContainsKey(f)
                    || !In(record.Loader, f) && Has(f) && !Same(f, Config) && !Intact(f, LoaderFiles[f])))
                    throw new UserError("原汉化引导文件已变化，无法确认归属，未删除或覆盖");
                record.Loader.AddRange(record.LegacyLoader.Where(f => !In(record.Loader, f)));
                record.Backup.AddRange(record.LegacyBackup.Where(f => (Same(f, Proxy) || Same(f, Config)) && !In(record.Backup, f)));
                record.LegacyLoader.Clear();
                record.LegacyBackup.Clear();
            }
        }

        void CheckVersion(InstallRecord record)
        {
            if (Has(PluginDll + Backup) && (!record.PreviousDll
                || Fingerprint(File.ReadAllBytes(At(PluginDll + Backup))) != record.PreviousHash))
                throw new UserError("旧插件备份与安装记录不符，可能被旧安装器覆盖。请保留现场，恢复同一份备份中的 installed.json 和原插件备份后重试");
            var target = GameFolder.BundledVersion;
            if (ReleaseVersion.Newer(record.Version, target) || ReleaseVersion.Newer(GameFolder.VersionOf(At(PluginDll)), target)
                || ReleaseVersion.Newer(GameFolder.VersionOf(At(PluginDll + Old)), target))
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
