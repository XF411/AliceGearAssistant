using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using static AliceGearAssistant.Launcher.BundledFiles;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace AliceGearAssistant.Launcher
{
    /// <summary>
    /// 把插件和它要的 BepInEx 装进游戏，或者卸掉。
    /// 哪个文件是谁的，看内容：known-files.txt 里有的是工具放的，可以换可以删；没有的是玩家的，动它之前先另存到 AliceGear-保留。
    /// 要装的都在本程序里，每一步都能重做，所以中断了不用恢复，再点一次从头来就行。
    /// installed.json 按老格式写给汉化看，自己只在一处听它的：BepInEx 和随包的一模一样时，是谁装的。丢了坏了照样装、照样卸。
    /// </summary>
    public sealed class Installer
    {
        const string Plugins = @"BepInEx\plugins", PluginDir = Plugins + @"\AliceGearAssistant", PluginName = "AliceGearAssistant.dll", PluginDll = PluginDir + "\\" + PluginName, Runtime = PluginDir + @"\runtime";
        const string Record = PluginDir + @"\installed.json", ZhRecord = Plugins + @"\AliceGearZhCN\installed.json", ZhDll = Plugins + @"\AliceGearZhCN\AliceGearZhCN.dll", Copy = ".recovery";
        const string Core = @"BepInEx\core\BepInEx.dll", Preloader = @"BepInEx\core\BepInEx.Preloader.dll", Proxy = "winhttp.dll", Config = "doorstop_config.ini", Log = @"BepInEx\LogOutput.log";
        const string Fresh = ".aga-new", Backup = ".zhcn-backup", Kept = "AliceGear-保留", Mute = Runtime + @"\resident.json";
        string NotMine => "没有记录能确认 BepInEx 是助手装的，留着没动。"
            + (Has(Proxy) ? "确定没有其他插件在用时，可以先移出 winhttp.dll。" : "")
            + "BepInEx 文件夹里可能还有你的设置和日志";
        static string MissingFile(string action) => " 不见了，可能是被杀毒软件隔离了。请查看隔离区或保护历史记录，确认安装包来源可靠后"
            + (action == "卸载" ? "再点一次卸载" : "再点“修复”") + "。如果又被移除，请先停下来，把提示截图发给提供安装包的人";
        // BepInEx 运行后自己写的。永远留着现在这份，不拿旧的换
        static readonly string[] loaderLeftovers = { @"BepInEx\config\BepInEx.cfg", Log, @"BepInEx\cache\chainloader_typeloader.dat", @"BepInEx\cache\harmony_interop_cache.dat" };
        // 运行时要往里写的地方
        static readonly string[] writable = { @"BepInEx\config", @"BepInEx\cache", Runtime };
        // 引导删掉以后，空了就一起删的文件夹，里层在前
        static readonly string[] folders = { Plugins + @"\AliceGearZhCN", @"BepInEx\config", @"BepInEx\cache", @"BepInEx\patchers", @"BepInEx\core", Plugins, "BepInEx" };
        // winhttp.dll 换过一代，读的配置不一样：BepInEx 5.4.22 起是新版，之前是旧版。两代不能混用
        static readonly string[] modern = { "General", "target_assembly" }, legacy = { "UnityDoorstop", "targetAssembly" };
        static Dictionary<string, byte[]> LoaderFiles => BundledFiles.Loader;
        /// <summary>系统说文件被别的程序占着的几种错误码。</summary>
        static readonly int[] busyCodes = { 32, 33, 1224 };
        // 每个字节对一个字符，改完写回去别的内容一个字节都不变
        static readonly Encoding raw = Encoding.GetEncoding(28591);

        public static string Version { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion.Split('+')[0];

        readonly string root, keep = Kept + "\\" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        /// <summary>要告诉玩家的：另存了什么，放回了什么，哪里要他自己看一眼。</summary>
        readonly List<(string Original, string Copy)> saved = new List<(string, string)>();
        readonly List<string> back = new List<string>(), removed = new List<string>(), notes = new List<string>();
        /// <summary>正在碰的文件，被占用时好说是哪个。</summary>
        string touching;
        string movedResults;

        public Installer(string root)
        {
            if (!GameFolder.IsGame(root)) throw new UserError("这个文件夹里没有游戏。要选 alice_main.exe 所在的文件夹");
            this.root = Path.GetFullPath(root).TrimEnd('\\', '/');
        }

        /// <summary>太长的路径要加前缀，系统才认。</summary>
        string At(string relative) => GameFolder.NativePath(Path.Combine(root, relative));
        bool Has(string relative) => File.Exists(At(relative));
        /// <summary>在，而且不是断电留下的空文件。</summary>
        bool Filled(string relative) => Has(relative) && new FileInfo(At(relative)).Length > 0;
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static bool In(IEnumerable<string> list, string path) => list?.Contains(path, StringComparer.OrdinalIgnoreCase) == true;
        // 先看联接本身，再决定是否进入。不能先递归枚举再过滤，目标可能在游戏外面。
        IEnumerable<(string Path, bool Link)> Entries(IEnumerable<string> roots)
        {
            var todo = new Stack<string>(roots);
            while (todo.Count > 0)
            {
                var path = touching = todo.Pop();
                var full = At(path);
                if (!File.Exists(full) && !Directory.Exists(full)) continue;
                var attr = File.GetAttributes(full);
                if ((attr & FileAttributes.ReparsePoint) != 0) yield return (path, true);
                else if ((attr & FileAttributes.Directory) == 0) yield return (path, false);
                else foreach (var child in Directory.EnumerateFileSystemEntries(full)) todo.Push(path + child.Substring(full.Length));
            }
        }

        List<string> Files(string dir) => Entries(new[] { dir }).Where(f => !f.Link).Select(f => f.Path).ToList();

        // ───── 是谁的 ─────

        byte[] Bytes(string path)
        {
            touching = path;
            using (var from = new FileStream(At(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var to = new MemoryStream()) { from.CopyTo(to); return to.ToArray(); }
        }

        string Text(string path) => Has(path) ? raw.GetString(Bytes(path)) : "";
        // 空文件或相同的字节放在别的路径都不能用来认领。
        bool Ours(string path) => !Has(path) || Known(path, Bytes(path)) || Same(path, Config) && Switched();
        /// <summary>启动配置只是在玩家原件上打开了开关。</summary>
        bool Switched() => Has(Config + Backup) && new[] { modern, legacy }.Any(f => Text(Config + Backup) != Text(Config) && Enable(Text(Config + Backup), f) == Text(Config));
        // 启动代理可能在卸载中途放回老版本。只在改动前按当时的清单和代理判断一次。
        bool InstalledConfig()
        {
            if (!Has(Config)) return true;
            var switched = Switched();
            // 代理坏了已经挪走，或者被删了，就看预加载器是哪一代
            bool Reads(string[] format) => Has(Proxy) ? ReadsFrom(format) : OldLoader == (format == legacy);
            // 旧助手替换原配置时可能只登记备份。开关以外逐字节相同，也要与代理代际相符。
            if (Intact(Config, raw.GetBytes(LegacyConfig))) return Reads(legacy) && (switched || Claimed(Config));
            if (!Intact(Config, LoaderFiles[Config])) return switched;
            // 整套换代时核心最后才放回。配置被占后重试，代理可能已还原或删除。核心不见了也还是我们那套。
            if (Claimed(Core) && (!Usable(Core) || Intact(Core, LoaderFiles[Core]))) return true;
            // 完整模板与官方相同。玩家自装核心，原配置错代时，保留可用的现件和原件。
            return Reads(modern) && (switched || Claimed(Config) && !Has(Config + Backup));
        }
        bool Intact(string path, byte[] data) => Has(path) && Bytes(path).SequenceEqual(data);

        // 同版官方引导与随包内容完全一样。清单只能认领本目录的文件，丢失或来自别处时以玩家原有为准。
        bool Claimed(string path) => In(Names(Record, "loader"), path) || In(Names(ZhRecord, "Loader"), path);
        // 为第三方插件保留过整套可用引导。原套的核心和预加载器在旁边和另存目录各有一份，不能只凭一个同名备份认领。
        bool ReplacedSet() => Has(Core + Backup) && Has(Preloader + Backup)
            && new[] { Core, Preloader }.All(f => Intact(f, LoaderFiles[f]) && Copies(f).Any(c => Intact(c, Bytes(f + Backup))));
        // 归我们的核心后来坏了，不算玩家换的。
        bool Theirs() => Filled(Core) && (!Ours(Core) ? (Usable(Core) || !Claimed(Core)) && Text(Core).Contains("BepInPlugin") : !Claimed(Core) && !ReplacedSet());

        /// <summary>只剩一部分，不知道是谁放的。要补全引导，先另存没有归属的部分。</summary>
        void Doubt()
        {
            // 核心、预装原件和另存副本都吻合，能确认是上次替其他插件留下的整套替换件。
            // 核心归我们、原来那份还在旁边，也是整套换过的，现在的核心坏了或不见了都一样。
            if (Theirs() || ReplacedSet() || Claimed(Core) && Has(Core + Backup)) return;
            var unsure = LoaderFiles.Keys.Where(f => Filled(f) && !Claimed(f) && !Has(f + Backup) && !IsBack(f)).ToList();
            // 也可能只剩游戏根目录的官方代理、启动配置或说明。它们的字节和内嵌件相同，仍不能据此认领。
            if (!unsure.Any(f => f.StartsWith("BepInEx", StringComparison.OrdinalIgnoreCase) || Ours(f))) return;
            foreach (var f in unsure) Save(f);
            notes.Add("BepInEx 或安装记录不完整，说不准是不是你自己装的，先另存了一份");
        }

        /// <summary>5.4.21 和更早的 BepInEx。</summary>
        bool OldLoader => Usable(Preloader) && !Text(Preloader).Contains("Doorstop");
        bool Usable(string path) => Filled(path) && (Ours(path) || ManagedName(At(path)) != null);
        /// <summary>旧引导配套时原样保留。缺旧代理、旧预加载器或依赖损坏时，先保留原套再换成同一代。</summary>
        bool Unfixable => Theirs() && (OldLoader
            ? !ReadsFrom(legacy) || LoaderFiles.Keys.Any(f => f.StartsWith(@"BepInEx\core\") && f.EndsWith(".dll") && !Usable(f))
            : !Usable(Preloader) && ReadsFrom(legacy));

        /// <summary>winhttp.dll 是好的，读的是这一代配置。两代的特征都没有就当它是。</summary>
        bool ReadsFrom(string[] format)
        {
            var dll = Text(Proxy);
            return Sound(Proxy) && (Mentions(dll, format) || !Mentions(dll, modern) && !Mentions(dll, legacy));
        }

        static bool Mentions(string dll, string[] format) => dll.Contains(string.Join("\0", format[1].ToCharArray()));

        // ───── 启动配置 ─────

        /// <summary>配置里某一代那一节的值。别的节里同名的键不算。</summary>
        static Group Value(string config, string[] format, string key) => Regex.Match(config, @"^(?:\u00EF\u00BB\u00BF)?[ \t]*\[" + format[0] + @"\][^\n]*(?:\n(?![ \t]*\[)[^\n]*)*?\n[ \t]*" + key + @"[ \t]*=[ \t]*([^\r\n]*)", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1];
        static string Target(string config, string[] format) => Value(config, format, format[1]).Value.Trim().Trim('"').Replace('/', '\\');
        bool IsLoader(string target) => Same(target, Preloader) || Same(target, @".\" + Preloader) || Same(target, Path.Combine(root, Preloader));

        static string Enable(string config, string[] format)
        {
            var enabled = Value(config, format, "enabled");
            var value = enabled.Value.Trim();
            if (!enabled.Success || Same(value.Trim('"'), "true")) return config;
            return config.Remove(enabled.Index, value.Length).Insert(enabled.Index, "true");
        }

        /// <summary>是完整的 64 位 DLL。空的、32 位的、节表写的末尾超过文件长度的（只剩半截），游戏都载入不了，算坏件。</summary>
        bool Sound(string dll)
        {
            var data = Has(dll) ? Bytes(dll) : new byte[0];
            var pe = data.Length < 0x40 || BitConverter.ToUInt16(data, 0) != 0x5A4D ? -1 : BitConverter.ToInt32(data, 0x3C);
            if (pe < 0 || pe > data.Length - 24 || BitConverter.ToUInt32(data, pe) != 0x4550 || BitConverter.ToUInt16(data, pe + 4) != 0x8664) return false;
            int count = BitConverter.ToUInt16(data, pe + 6), table = pe + 24 + BitConverter.ToUInt16(data, pe + 20);
            return table + 40 * count <= data.Length && Enumerable.Range(0, count).All(i =>
                (long)BitConverter.ToUInt32(data, table + 40 * i + 16) + BitConverter.ToUInt32(data, table + 40 * i + 20) <= data.Length);
        }

        // ───── 查看 ─────

        public LoaderState Loader(out string problem)
        {
            try
            {
                problem = LinkProblem() ?? Blocked();
                if (problem != null) return LoaderState.Conflict;
                if (!Filled(Core) && !Filled(Proxy) && !Filled(Config)) return LoaderState.None;
                // 说明文件缺了不碍事，装的时候顺手补
                return Plan().Keys.Any(f => Same(f, Config) || f.EndsWith(".dll")) ? LoaderState.Broken : LoaderState.Good;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problem = "读不了 " + touching + "：" + e.Message.TrimEnd('。', '.') + "。请关掉占用它的程序，再试一次";
                return LoaderState.Conflict;
            }
        }

        static bool Under(string path, string dir) => Same(path, dir) || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);

        // 只有其他插件下面的联接可以原样留着，助手自身和两款工具共用的位置必须在游戏目录里。
        string LinkProblem()
        {
            var rootFiles = LoaderFiles.Keys.Where(f => !f.Contains("\\"))
                .SelectMany(f => new[] { f, f + Backup, f + Fresh, f + Backup + Fresh });
            foreach (var (path, link) in Entries(rootFiles.Concat(new[] { "BepInEx", Kept })))
                if (link && (Same(path, Plugins) || !Under(path, Plugins) || Under(path, PluginDir) || Under(path, Plugins + @"\AliceGearZhCN")))
                    return path + " 是链接，不能确认文件实际会写到哪里。请先把它换回游戏目录里的普通文件或文件夹，再试一次";
            return null;
        }

        /// <summary>装不了的原因，没有是 null。</summary>
        string Blocked(bool installing = true)
        {
            if (PartnerBusy) return WaitForPartner;
            if (Has(@"BepInEx\core\BepInEx.Core.dll")) return "游戏里装着 BepInEx 6，插件要用 BepInEx 5，两个不能同时装。请先卸掉 BepInEx 6，再点一次安装";
            var config = Text(Config);
            var elsewhere = new[] { modern, legacy }.Select(f => Target(config, f)).Any(t => t.Length > 0 && !IsLoader(t));
            if (Sound(Proxy) && (elsewhere || !Ours(Proxy) && !Mentions(Text(Proxy), modern) && !Mentions(Text(Proxy), legacy)))
                return "游戏里装着别的 mod 工具，它也在用 winhttp.dll，会和本插件冲突。请先用那个工具自己的办法卸掉它，再点一次安装";
            // 有效但放错位置的其他程序集不能当预加载器，也不直接覆盖。无法读取的损坏件由安装流程另存并补齐。
            if (installing && Theirs())
                foreach (var path in LoaderFiles.Keys.Where(k => k.StartsWith(@"BepInEx\core\") && k.EndsWith(".dll") && Filled(k)))
                    if (!Ours(path) && ManagedName(At(path)) is string name && !Same(name, Path.GetFileNameWithoutExtension(path)))
                        return path + " 里是另一个组件。请先把该文件移到游戏目录外，再点安装";
            return null;
        }

        /// <summary>引导还要补哪些、换哪些：装到哪里 → 内容。空的就是能用。</summary>
        Dictionary<string, byte[]> Plan()
        {
            var plan = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var theirs = Theirs() && !Unfixable;
            var format = theirs && OldLoader ? legacy : modern;
            // 自己装的核对内容，玩家自己的只补缺少或损坏的组件。
            foreach (var f in LoaderFiles.Where(f => !Same(f.Key, Config)))
            {
                var dll = f.Key.EndsWith(".dll");
                if (!theirs ? dll ? !Intact(f.Key, f.Value) : !Filled(f.Key)
                    : Same(f.Key, Proxy) ? !ReadsFrom(format) : dll && !Usable(f.Key)) plan[f.Key] = f.Value;
            }
            var config = Text(Config);
            if (!IsLoader(Target(config, format))) plan[Config] = format == legacy ? raw.GetBytes(LegacyConfig) : LoaderFiles[Config];
            else if (Enable(config, format) != config) plan[Config] = raw.GetBytes(Enable(config, format));
            return plan;
        }

        // ───── 安装 ─────

        /// <summary>安装、更新、修复都是它。share 表示普通权限写不进这里，要给游戏留几个能写的地方。</summary>
        public void Install(bool share = false) => Do("安装", () =>
        {
            if (Blocked() is string problem) throw new UserError(problem);
            Tidy();
            ProtectLegacyChinese();
            // 旧汉化把助手目录中仅剩的静音设置也当作插件。上次为它暂存的开关，在重装时放回原位。
            if (!Has(Mute))
            {
                var previous = Copies(Mute).Where(IsMute).ToList();
                if (previous.Count == 1) { Move(previous[0], Mute); back.Add(Mute); }
            }
            Doubt();
            var plan = Plan();
            var whole = Unfixable;
            foreach (var f in LoaderFiles.Keys)
            {
                // 整套换的时候，和随包一样的也要留，卸载时才放得齐
                // 本来就不会替换的第三方说明等文件不另造旁件。
                var swap = IsBack(f) || whole && f.StartsWith("BepInEx") && Filled(f)
                    && (plan.ContainsKey(f) || Ours(f)) && !(Ours(f) && Has(f + Backup));
                // 和官方包字节相同不等于由我们安装。替换没有登记的玩家文件前先留原件。
                if (!swap && (!Has(f) || !plan.TryGetValue(f, out var replacement) || Intact(f, replacement))) continue;
                if (!swap && Claimed(f) && (Same(f, Config) ? InstalledConfig() : Ours(f))) continue;
                Save(f);
                // 整套替换和两件启动文件还要保留旁备。
                if (!swap && !Same(f, Config) && !Same(f, Proxy)) continue;
                // 先前登记过的原件优先，后来改的版本已经另存。
                if (Restorable(f)) continue;
                if (Has(f + Backup)) Save(f + Backup);
                Put(f + Backup, Bytes(f));
                created.Add(f);
            }
            WriteRecord(plan, Theirs() && !whole);
            // 旧版只留了旁边那一份，会被旧汉化盖掉，也替它另存
            foreach (var f in LoaderFiles.Keys.Where(Restorable)) Save(f + Backup, f);
            plan[PluginDll] = GameFolder.BundledPlugin;
            if (!Ours(PluginDll)) Save(PluginDll);
            if (ReleaseVersion.Newer(GameFolder.VersionOf(At(PluginDll)), GameFolder.BundledVersion)) notes.Add("原来的插件比本程序新，已经换成 " + GameFolder.BundledVersion + "。要用新的，请换更新的启动器再点一次安装");
            // 先装插件，最后才换启动代理，避免抢先启用还没写完的组件。
            foreach (var f in plan.OrderBy(f => Same(f.Key, PluginDll) ? 0 : Same(f.Key, Core) ? 1 : Same(f.Key, Proxy) ? 3 : 2)) if (!Intact(f.Key, f.Value)) Put(f.Key, f.Value);
            foreach (var f in Strays()) Take(f);
            if (share) Share();
            // 有时文件刚写入就被隔离，必须回读后再报成功。
            System.Threading.Thread.Sleep(300);
            if (plan.Concat(LoaderFiles.Where(k => k.Key.EndsWith(".dll") && !Filled(k.Key))).FirstOrDefault(f => !Intact(f.Key, f.Value)).Key is string gone) throw new UserError("安装没有完成：" + gone + MissingFile("安装"));
        });

        bool PartnerBusy => Has(".alicegear-zhcn.pending") || Has(".alicegear-zhcn.done");
        const string WaitForPartner = "汉化上次没有完成，助手没有改动任何文件。请先用原来的汉化安装器重试上次的操作，再回来继续";

        /// <summary>只收拾自己用过的临时位置。无从确认的内容先保留，不按后缀批量删除。</summary>
        void Tidy()
        {
            foreach (var f in LoaderFiles.Keys.Concat(new[] { PluginDll, Record, Record + Copy, ZhRecord, ZhRecord + Copy }))
                foreach (var tmp in new[] { f + Fresh, f + Backup + Fresh })
                    if (Has(tmp)) Take(tmp);
            // 旧助手卸载中断时，汉化还会等这份待移交记录。另存原字节，不从未提交的清单认领文件。
            if (Has(ZhRecord + ".aga-next")) Take(ZhRecord + ".aga-next");
            // 旧助手的手装插件备份只另存，不重新启用另一个版本。
            if (Has(PluginDll + Backup)) Take(PluginDll + Backup, PluginDll);
            // 坏的 winhttp.dll 留着、以后放回去，游戏都打不开。挪进另存当成没有，以前存过同样的也说清在哪。
            foreach (var f in new[] { Proxy, Proxy + Backup }.Where(f => Has(f) && !Sound(f)))
            {
                var data = Bytes(f);
                Take(f, Proxy);
                if (Copies(Proxy).FirstOrDefault(c => Intact(c, data)) is string copy) saved.Add((Proxy, copy));
            }
            // 备份丢失或被改：只认以前登记的摘要，找不到原件就保留当前文件并告知原因。
            foreach (var pair in Originals())
            {
                var path = pair.Key;
                var hash = pair.Value as string;
                if (string.IsNullOrEmpty(hash) || IsBack(path) || Has(path + Backup) && Same(hash, Sha(Bytes(path + Backup)))) continue;
                var copy = Copies(path).FirstOrDefault(c => Same(hash, Sha(Bytes(c))));
                if (Has(path + Backup)) Take(path + Backup, path);
                if (copy != null) Put(path + Backup, Bytes(copy));
                else
                {
                    if (Has(path)) Save(path);
                    notes.Add(path + " 原来的备份不见了或已变化。请到杀毒软件的隔离区或以前的备份中找回原件");
                }
            }
        }

        // 只为确实会按旧清单删除设置的版本另存，不能把没有 Preserve 字段的新安装器一并算进去。
        bool IsLegacyChinese => Read(ZhRecord) != null && Has(ZhDll)
            && (Historical(ZhDll, Bytes(ZhDll), "AliceGear-zhCN-0.1.0-beta.1") || Historical(ZhDll, Bytes(ZhDll), "AliceGear-zhCN-0.1.0-beta.2"));

        // 旧汉化卸载时会直接删除设置及它装过的词包。只按真实旧插件和历史相对路径另存，不动汉化原件。
        void ProtectLegacyChinese()
        {
            if (!IsLegacyChinese) return;
            var zh = Read(ZhRecord);
            const string settings = @"BepInEx\config\alicegear.zhcn.cfg";
            if (Has(settings)) Save(settings);
            foreach (var path in zh.Items("Plugin").OfType<string>().Select(f => f.Replace('/', '\\')))
                if (HistoricalChinesePath(path) && Has(path) && !Ours(path)) Save(path);
        }

        /// <summary>散落在别处的助手插件，会和装好的那份抢着加载。</summary>
        List<string> Strays() => Files(Plugins).Where(f => Same(Path.GetFileName(f), PluginName) && !Same(f, PluginDll)).ToList();

        // 旧版也读 loader、backup。计划先落盘，再逐件写入，断在任一步都能按实际文件重做。
        void WriteRecord(Dictionary<string, byte[]> plan, bool theirs)
        {
            var before = Names(Record, "loader");
            var mended = Same(Read(Record).Text("gameDir"), root) && !In(before, Core) ? before : null;
            var loader = LoaderFiles.Keys.Where(f => plan.TryGetValue(f, out var data) ? Known(f, data)
                : Filled(f) && Known(f, Bytes(f)) && !IsBack(f) && (!theirs || In(mended, f))
                    // 我们那套的核心不见了也还记着。卸到一半再来时，靠它认出整套是我们的。
                    || Same(f, Core) && !Has(f) && In(before, f)).ToList<object>();
            var originals = Originals();
            // 旧汉化有时把工具生成的默认配置再备份一遍。只有原件和现有内容都能核实才去掉重复项。
            if (!theirs && IsLegacyChinese && Read(ZhRecord).Get("Preserve") == null)
                foreach (var f in new[] { Proxy, Config }.Where(f => Has(f + Backup) && In(Names(ZhRecord, "Backup"), f)
                    && Known(f, Bytes(f + Backup)) && In(before, f) && !created.Contains(f) && originals.Text(f).Length == 0))
                { Delete(f + Backup); originals.Remove(f); }
            // 旧汉化已先卸掉时，不会再有它的记录。只收走本方已登记、逐字节相同的重复件，留在另存目录以备核对。
            if (!theirs && !Has(ZhRecord) && In(before, Config) && !created.Contains(Config) && originals.Text(Config).Length == 0
                && Has(Config + Backup) && Known(Config, Bytes(Config + Backup)) && Intact(Config, Bytes(Config + Backup)))
            {
                Take(Config + Backup);
                originals.Remove(Config);
            }
            var backup = LoaderFiles.Keys.Where(Restorable).ToList<object>();
            foreach (string f in backup)
                if (originals.Text(f).Length == 0 || created.Contains(f)) originals[f] = Sha(Bytes(f + Backup));
            var record = new Dictionary<string, object>
            {
                ["version"] = Version, ["loader"] = loader, ["plugin"] = new List<object> { PluginDll }, ["backup"] = backup,
                ["preserve"] = new List<object>(), ["originalHashes"] = originals, ["gameDir"] = root,
            };
            var json = Encoding.UTF8.GetBytes(Json.Write(record));
            foreach (var f in new[] { Record + Copy, Record })
            {
                if (Intact(f, json)) continue;
                if (Has(f) && Decode(f) == null) Save(f);
                Put(f, json);
            }
            records.Clear();
        }

        readonly HashSet<string> created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>双方登记过的引导原件。旧版没有指纹，区分“没登记摘要”和“已登记但不匹配”。</summary>
        Dictionary<string, object> Originals()
        {
            var ours = Read(Record).Get("originalHashes");
            var zh = Read(ZhRecord);
            var other = zh.Get("OriginalHashes") ?? zh.Get("Originals");
            var hashes = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in LoaderFiles.Keys)
            {
                var hash = ours.Text(path);
                if (hash.Length == 0) hash = other.Text(path);
                if (hash.Length != 0 || In(Names(Record, "backup"), path) || In(Names(ZhRecord, "Backup"), path)) hashes[path] = hash;
            }
            // 登记过的 winhttp.dll 本来就是坏的，已经挪进另存，不算原件，也不用再找回来。
            if (hashes.ContainsKey(Proxy) && !Has(Proxy + Backup) && Copies(Proxy).Any(c => !Sound(c)
                && (hashes.Text(Proxy).Length == 0 || Same(hashes.Text(Proxy), Sha(Bytes(c)))))) hashes.Remove(Proxy);
            return hashes;
        }

        bool IsBack(string path) => !Has(path + Backup) && Has(path) && Same(Originals().Text(path), Sha(Bytes(path)));

        bool Restorable(string path)
        {
            if (!Has(path + Backup)) return false;
            if (created.Contains(path)) return true;
            var orig = Originals();
            if (orig.Text(path).Length != 0) return Same(orig.Text(path), Sha(Bytes(path + Backup)));
            return orig.ContainsKey(path) || Same(path, Config) && Switched()
                || !Theirs() && Copies(path).Any(f => Intact(f, Bytes(path + Backup)));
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
            if (!Has(Log)) using (File.Open(At(Log), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
            var log = File.GetAccessControl(At(Log));
            log.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, AccessControlType.Allow));
            File.SetAccessControl(At(Log), log);
        }

        // ───── 卸载 ─────

        // 旧汉化会把助手目录内任何残件都视为还在用引导。只匹配历版助手在这里写过的临时位置。
        bool FormerTemporary(string path)
        {
            if (!Same(Path.GetDirectoryName(path), PluginDir)) return false;
            if (Same(path, Record + ".aga-transaction") || Regex.IsMatch(Path.GetFileName(path), @"^\.aga-[a-f0-9]{32}\.(?:tmp|(?:\d+\.)?part)$")) return true;
            return new[] { PluginDll, Record, Record + Copy }.Any(f => Same(path, f + ".zhcn-new") || Same(path, f + ".zhcn-old"));
        }

        /// <summary>引导由最后走的收：汉化或别的插件还在就留着，都不在才删。玩家自己的 BepInEx 不删。</summary>
        public string Uninstall()
        {
            var said = "";
            Do("卸载", () =>
            {
                var strays = Strays();
                foreach (var f in strays) Take(f);
                // 不进入其他插件的联接，按仍有插件需要引导处理。
                var other = Has(ZhDll) ? ZhDll : Entries(new[] { Plugins, @"BepInEx\patchers" })
                    .FirstOrDefault(f => f.Link || f.Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !Same(f.Path, PluginDll)).Path;
                var results = Runtime + @"\results";
                // 只删空的。联接不管空不空都删得掉，要跳过
                void Sweep(bool all)
                {
                    foreach (var d in new[] { results, Runtime, PluginDir }.Concat(all ? folders : new[] { Plugins }))
                        Try(() => { if ((File.GetAttributes(At(d)) & FileAttributes.ReparsePoint) == 0) Directory.Delete(At(d)); });
                }
                if (!Has(PluginDll) && !Has(Record) && !Has(PluginDll + Fresh) && !Has(Record + Fresh) && !Has(Record + Copy + Fresh) && !Has(PluginDll + Backup))
                {
                    // 备份写在安装记录之前。只有此前已按原路径另存过的引导件才可能停在这里。
                    // 暂存内容也可能只写了一半，原样移入保留目录，不据此认领引导或旁边的原件。
                    foreach (var f in LoaderFiles.Keys)
                        if (Has(f + Backup + Fresh) && Copies(f).Any()) Take(f + Backup + Fresh);
                    if (Has(Record + Copy)) Take(Record + Copy);
                    if (Directory.Exists(At(PluginDir))) Sweep(other == null && !Theirs());      // 上次只差最后一步
                    said = (strays.Count > 0 ? "助手已卸载" : "这里没有装助手，不用卸") + (other == null && Filled(Core) ? "。" + NotMine : "");
                    return;
                }
                Tidy();
                ProtectLegacyChinese();
                Doubt();
                // 归我们的核心坏了，先另存坏件，再照常卸。上次已经放回去的原件本来就坏的，不算
                if (Claimed(Core) && Has(Core) && !Usable(Core) && !IsBack(Core)) Take(Core);
                // 在改写清单之前读原归属。玩家后来换装的整套引导里有些文件与随包逐字节相同。
                var covered = Usable(Core) && !Ours(Core) && (Claimed(Core) || Has(Core + Backup));
                var theirs = covered || Theirs();
                // 玩家自己的核心只补缺件。补过的组件留给这套引导，不能因两代文件同字节就收走。
                var keepCore = theirs || !Claimed(Core) && !ReplacedSet();
                // 玩家自己那套只是核心不见了，别的组件还在，照样是玩家的。
                theirs |= keepCore && LoaderFiles.Keys.Any(f => Under(f, @"BepInEx\core") && f.EndsWith(".dll") && Filled(f));
                var supplied = LoaderFiles.Keys.Where(f => keepCore && !covered && Under(f, @"BepInEx\core")
                    && Claimed(f) && Filled(f) && Ours(f)).ToList();
                if (supplied.Count > 0)
                    notes.Add("BepInEx 是你自己装的，留着没动。安装时补上的文件也留着，不影响使用：\n"
                        + string.Join("\n", FileNotes(supplied.Select(f => (f, f)), false)));
                if (covered)
                {
                    // 装的时候没换成，现件和旁边的备份就全都一样；卸到最后被占住再来，核心已经是放回去的那份。
                    var same = Has(Core + Backup) && LoaderFiles.Keys.All(f => !Has(f + Backup) || Intact(f, Bytes(f + Backup)));
                    notes.Add(IsBack(Core) ? "安装前的 BepInEx 已经放回去了" : same ? "BepInEx 是你自己装的，留着没动" : "游戏里的 BepInEx 已经换过，没有动它");
                    if (other == ZhDll && IsLegacyChinese) SaveDoomed(Read(ZhRecord), true);
                    if (other != null) Beside(LoaderFiles.Keys.Where(Restorable));
                }
                else
                {
                    var sameConfig = InstalledConfig();
                    // 玩家那套里从没动过的配置就不提它
                    var mention = !theirs || Claimed(Config);
                    WriteRecord(new Dictionary<string, byte[]>(), theirs);
                    if (other == ZhDll)
                    {
                        if (IsLegacyChinese && Has(Mute) && IsMute(Mute)) Take(Mute);
                        HandOver(sameConfig, keepCore);
                    }
                    else if (other == null) RemoveLoader(theirs, sameConfig, keepCore, mention);
                    else Beside(LoaderFiles.Keys.Where(Restorable), true);
                }
                // 运行记录可能有几百份，一份份看太慢，整个文件夹改名移走。移不了再一份份来
                var history = Files(results);
                if (history.Count > 0 && history.All(f => !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !Separate(f))) Try(() =>
                {
                    Directory.CreateDirectory(At(keep + "\\" + Runtime));
                    var target = keep + "\\" + results;
                    Directory.Move(At(results), At(target));
                    movedResults = "原来的运行记录（" + history.Count + " 份）另存到了 " + Full(target);
                });
                // 记录最后删：中途断了还认得出装过，能再卸一次。放在这个文件夹里的别的插件不碰
                foreach (var f in new[] { PluginDll, Record + Copy, Runtime + @"\session.json" }.Where(Has)) Take(f);
                foreach (var f in Files(PluginDir).Where(FormerTemporary)) Take(f);
                foreach (var f in Files(results).Where(f => !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))) Take(f);
                // 换过整套的，旁边的备份留着，以后再装再卸会把旧的那套换回来，都收进另存。核心那份最后收，断了还认得出换过
                if (covered && other == null)
                    foreach (var f in LoaderFiles.Keys.Concat(loaderLeftovers).Where(f => Has(f + Backup)).OrderBy(f => Same(f, Core))) Take(f + Backup, f);
                // resident.json 是下次启动仍要读取的最小化静音设置，和其他非工具文件一样原处保留。
                Delete(Record);
                // 日志可能本来就是空的。设置、日志和缓存始终留在原处。
                Sweep(other == null && !theirs);
                var left = Files("BepInEx").Concat(LoaderFiles.Keys.Where(f => !f.Contains("\\")).SelectMany(f => new[] { f, f + Backup }).Where(Has))
                    .Where(f => !Same(f, Mute) && !In(back, f) && !Told(f))
                    .ToList();
                if (Has(Mute)) notes.Add("最小化静音设置留在 " + Full(Mute));
                said = "助手已卸载" + (other == ZhDll ? "。BepInEx 留给汉化用" : other != null ? "。还有别的插件在用 BepInEx，留着没动：" + Full(other)
                    : covered || supplied.Count > 0 ? "" : theirs ? "。" + NotMine
                    : "，它装的 BepInEx 也删掉了" + (left.Count == 0 ? "" : "。以下文件保留在原位：\n" + string.Join("\n", FileNotes(left.Select(f => (f, f)), false))));
            });
            return said + Notice;
        }

        /// <summary>放回玩家的原件，删掉工具放的引导。</summary>
        void RemoveLoader(bool theirs, bool sameConfig, bool keepCore, bool mention)
        {
            var before = Names(Record, "loader");
            var originals = Originals();
            List<string> lost = new List<string>(), beside = new List<string>();
            // 整套安装卡在最后一步时，代理仍是原件。若改成了别的工具的代理，它和配置都不碰。
            var pendingProxy = !theirs && ReplacedSet() && Restorable(Proxy) && Intact(Proxy, Bytes(Proxy + Backup));
            var taken = !pendingProxy && !Ours(Proxy) && !theirs && !IsBack(Proxy) || Blocked(false) != null;
            // 先关开关；整套放回时 BepInEx.dll 最后放，断在前面还知道没做完
            // 玩家自己的核心要先还配置：代理先收走的话，配置被占住再来就认不出是我们写的了
            foreach (var f in LoaderFiles.Keys.OrderBy(f => keepCore && Same(f, Config) ? -1 : Same(f, Proxy) ? 0 : Same(f, Core) ? 2 : 1))
            {
                // 现在的就是原件，不留一样的两份
                if (Restorable(f) && Intact(f, Bytes(f + Backup))) { Move(f + Backup, f); back.Add(f); continue; }
                if (keepCore && Under(f, @"BepInEx\core"))
                {
                    if (Has(f + Backup)) beside.Add(f);
                    continue;
                }
                // 我们换上去的组件后来坏了，先另存坏件，再照常放回原件
                if (Restorable(f) && Under(f, @"BepInEx\core") && f.EndsWith(".dll") && Has(f) && !Usable(f)) Take(f);
                var boot = Same(f, Proxy) || Same(f, Config);
                if (boot && taken) KeepBoth(f, Restorable(f));
                else if (Restorable(f))
                {
                    if (Same(f, Config) ? sameConfig : Ours(f)) { Move(f + Backup, f); back.Add(f); }
                    else KeepBoth(f);
                }
                else if (Has(f + Backup)) KeepBoth(f, false);
                else if (!IsBack(f))
                {
                    // beta.1～3 没记内容，卸到一半时原件可能已经放回来了：现在这份不是工具的，就是它
                    if (originals.ContainsKey(f) && (originals.Text(f).Length > 0 || Ours(f))) lost.Add(f);
                    if (Same(f, Config) && !sameConfig) { if (mention) KeepBoth(f); }
                    else if (Ours(f))
                    {
                        if (theirs && !In(before, f)) continue;
                        if (keepCore && boot && Has(f)) removed.Add(f);
                        Delete(f);
                    }
                    else if (boot && !theirs && !originals.ContainsKey(f)) KeepBoth(f);
                }
            }
            Beside(beside);
            if (lost.Count > 0) notes.Add("你原来的 " + Brief(lost, "、") + " 没放回去，备份不见了。安装时另存过的话在 " + Kept);
            // 汉化的插件不在、旧版记录还在（装到一半断了，或者插件被删了）：把已经收走的从它的清单划掉，不然它以后卸载会删掉刚放回去的原件
            var o = Decode(ZhRecord, true);
            if (o == null || o.ContainsKey("Preserve") || o.ContainsKey("GameDir")) return;
            // 缺 DLL 的旧汉化只能缩短旧清单，不准据此认领任何东西。保留其他字段、顺序和未知路径。
            foreach (var key in new[] { "Loader", "Backup" })
                o[key] = o.Items(key).Where(item =>
                {
                    if (!(item is string name)) return true;
                    var path = name.Replace('/', '\\');
                    if (!LoaderFiles.ContainsKey(path)) return true;
                    return key == "Backup" ? Has(path + Backup) : !In(back, path) && Filled(path) && Ours(path);
                }).ToList();
            var updated = Encoding.UTF8.GetBytes(Json.Write(o));
            if (!Intact(ZhRecord, updated)) Put(ZhRecord, updated);
        }

        bool Doomed(Dictionary<string, object> o, string path) => In(o.Items("Loader").Concat(o.Items("Backup")).OfType<string>().Select(f => f.Replace('/', '\\')), path);

        /// <summary>汉化 beta.1、beta.2 不看内容，清单里的全删，自己装的 BepInEx 连设置和日志一起删。玩家的先另存一份。all 表示整套都是玩家的，和随包一样的也存。</summary>
        void SaveDoomed(Dictionary<string, object> o, bool all)
        {
            foreach (var f in LoaderFiles.Keys.Where(f => Doomed(o, f) && Has(f) && (all || !Ours(f))).Concat(loaderLeftovers.Where(f => Doomed(o, Core) && Has(f)))) Save(f);
        }

        /// <summary>汉化还在用 BepInEx：把清单并进汉化的安装记录，由它收尾。汉化 beta.1 卸载时把记录里的文件全删，所以只交内容认得的。</summary>
        void HandOver(bool sameConfig, bool keepCore)
        {
            var o = Read(ZhRecord);
            if (o == null) { notes.Add("汉化的安装记录读不出来，以后卸汉化时 BepInEx 会留下，要手动删"); return; }
            // 旧汉化会直接删掉清单中的组件，不能把玩家引导的补件交给它删除。
            var legacyChinese = IsLegacyChinese;
            bool CanGive(string path) => !keepCore || !legacyChinese || !Under(path, @"BepInEx\core");
            var originals = Originals().Where(f => CanGive(f.Key) && Has(f.Key + Backup)).ToList();
            void Merge(string key, IEnumerable<string> mine) => o[key] = o.Items(key).OfType<string>().Concat(mine).Distinct(StringComparer.OrdinalIgnoreCase).ToList<object>();
            Merge("Loader", Names(Record, "loader").Where(f => LoaderFiles.ContainsKey(f) && CanGive(f) && Filled(f)
                && (!Same(f, Config) || sameConfig) && Known(f, Bytes(f))));
            Merge("Backup", originals.Select(f => f.Key));
            if (legacyChinese && !o.ContainsKey("Preserve"))
            {
                o["Backup"] = o.Items("Backup").Where(item => !(item is string name) || !LoaderFiles.ContainsKey(name) || Has(name + Backup)).ToList();
                if (!Doomed(o, Core))
                {
                    var pending = LoaderFiles.Keys.Where(f => Has(f + Backup)).Select(f => f + Backup).ToList();
                    if (pending.Count > 0) notes.Add("旧汉化仍要用现在的引导。它卸载后不会自动放回这些备份：\n" + string.Join("\n", pending.Select(Full)));
                }
                SaveDoomed(o, false);
            }
            var hashKey = o.Get("Originals") != null && !o.ContainsKey("GameDir") ? "Originals" : "OriginalHashes";
            var hashes = o.Get(hashKey) as Dictionary<string, object> ?? new Dictionary<string, object>();
            foreach (var f in originals) hashes[f.Key] = f.Value;
            if (hashes.Count > 0) o[hashKey] = hashes;
            var json = new UTF8Encoding(false).GetBytes(Json.Write(o));
            // 有旧副本时一起更新，保留原清单中不认识的字段。
            var copy = Has(ZhRecord + Copy);
            Put(ZhRecord, json);
            if (copy) Put(ZhRecord + Copy, json);
        }

        // ───── 公用 ─────

        /// <summary>另外的安装器、游戏都不在跑才动手。文件被占用就从头再试几次，杀毒软件扫一眼就放开了。</summary>
        void Do(string what, Action act)
        {
            using (new InstallationLock(root))
                for (var i = 0; ; i++)
                    try
                    {
                        if (PartnerBusy) throw new UserError(WaitForPartner);
                        if (GameProcess.Find(root) != 0) throw new UserError("游戏还开着。先关掉游戏，再点一次");
                        if (LinkProblem() is string problem) throw new UserError(problem);
                        records.Clear();
                        created.Clear();
                        act();
                        return;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        // 别人开着的文件换不掉，系统报的多半是 busyCodes，也可能是 5（没有权限）。对方常常几毫秒就放开，出错以后再看占没占来不及，所以都先重试
                        var code = e is UnauthorizedAccessException ? 5 : e.HResult & 0xFFFF;
                        var busy = busyCodes.Contains(code);
                        if ((busy || code == 5) && i < 10) { System.Threading.Thread.Sleep(200); continue; }
                        if (busy || new[] { touching, touching + Fresh }.Any(IsBusy)) throw new UserError(what + "没有完成：" + touching + " 正被别的程序占着。请关掉占用它的程序（或者重启电脑），再点一次" + what);
                        if (code == 5) throw new NeedAdmin();
                        if (code == 2 || code == 225 || code == 226) throw new UserError(what + "没有完成：" + touching + MissingFile(what));
                        throw new UserError(what + "没有完成：" + (code == 112 || code == 39 ? "磁盘满了。请腾出 50 MB 以上的空间"
                            : touching + " 写不进去，" + e.Message.TrimEnd('。', '.') + "。请检查这个磁盘") + "，再点一次" + what);
                    }
        }

        bool IsBusy(string path)
        {
            try { if (Has(path)) File.Open(At(path), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException e) { return busyCodes.Contains(e.HResult & 0xFFFF); }
        }

        static void Try(Action act) { try { act(); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { } }

        /// <summary>另存玩家的文件。original 是它原来的位置，不写就是 path。</summary>
        void Save(string path, string original = null)
        {
            var data = Bytes(path);
            if (Place(original ?? path, data) is string name) { Put(name, data); saved.Add((original ?? path, name)); }
        }

        /// <summary>另存到哪里。同样的内容存过就不用再存，返回 null。</summary>
        string Place(string original, byte[] data)
        {
            if (Copies(original).Any(c => Intact(c, data))) return null;
            var dir = keep;
            // 同轮可能刚保留了玩家的同名 .aga-new。写入旁边的临时文件也得避开它。
            while (Has(dir + "\\" + original) || Has(dir + "\\" + original + Fresh)) dir += "-2";
            return dir + "\\" + original;
        }

        /// <summary>某个文件历次另存的。</summary>
        List<string> Copies(string path) => !Directory.Exists(At(Kept)) ? new List<string>() : Directory.GetDirectories(At(Kept)).Select(d => Kept + "\\" + Path.GetFileName(d) + "\\" + path).Where(Has).ToList();

        bool IsMute(string path)
        {
            try
            {
                var row = Json.Parse(Encoding.UTF8.GetString(Bytes(path))) as Dictionary<string, object>;
                return row?.Count == 1 && row.Get("mute") is bool;
            }
            catch (FormatException) { return false; }
        }

        bool IsSession(string path)
        {
            try
            {
                var info = Json.Parse(Encoding.UTF8.GetString(Bytes(path)));
                return info.Number("port") > 0 && info.Text("token").Length > 0;
            }
            catch (FormatException) { return false; }
        }

        /// <summary>从原处拿走：工具的直接删，玩家的挪进另存。</summary>
        void Take(string path, string original = null)
        {
            // 暂存的原件和未知同名文件不能丢。只有目标路径和内容都能核实的安装件才直接清理。
            var staged = path.EndsWith(Fresh, StringComparison.OrdinalIgnoreCase) && !path.EndsWith(Backup + Fresh, StringComparison.OrdinalIgnoreCase);
            var scrap = staged && Known(path.Substring(0, path.Length - Fresh.Length), Bytes(path))
                || Same(path, Record + Copy) && Decode(path) != null || Same(path, Runtime + @"\session.json") && IsSession(path);
            if (!scrap && !Ours(path) && Place(original ?? path, Bytes(path)) is string name) { Move(path, name, path); saved.Add((original ?? path, name)); return; }
            Delete(path);
        }

        string Full(string path) => Path.Combine(root, path);

        /// <summary>提示里已经列过这个文件。同一个文件只说一次。</summary>
        bool Told(string path) => notes.Any(n => n.Split('\n').Any(line => line.EndsWith(Full(path), StringComparison.OrdinalIgnoreCase)));

        /// <summary>说清旁边的备份在哪，超过 5 个只列前 5 个。both 表示现在用着的那份也说。</summary>
        void Beside(IEnumerable<string> files, bool both = false)
        {
            foreach (var group in files.ToList().GroupBy(Restorable))
                if (group.Count() > 5) notes.Add("旁边文件名带 .zhcn-backup 的" + (group.Key ? "是安装前的文件" : "未能核对") + "，也都留着：\n"
                    + string.Join("\n", group.Take(5).Select(f => Full(f + Backup))) + "\n等 " + group.Count() + " 个");
                else foreach (var f in group)
                    if (both) KeepBoth(f, group.Key);
                    else notes.Add((group.Key ? "安装前的那份在 " : "未能核对的备份在 ") + Full(f + Backup));
        }

        void KeepBoth(string path, bool verified = true)
        {
            if (Has(path) && !Told(path)) notes.Add("保留了现在的 " + Full(path));
            if (Has(path + Backup)) notes.Add((verified ? "安装前的那份在 " : "未能核对的备份在 ") + Full(path + Backup));
        }

        // 启动文件、插件和原件备份必须能直接按提示找到。
        static bool Separate(string file) => Same(file, Core) || Same(file, Proxy)
            || Same(file, Config) || Same(file, PluginDll) || Same(file, ZhDll) || file.IndexOf(Backup, StringComparison.OrdinalIgnoreCase) >= 0;

        IEnumerable<string> FileNotes(IEnumerable<(string Original, string Path)> files, bool moved)
        {
            foreach (var group in files.GroupBy(f => Path.GetDirectoryName(f.Path), StringComparer.OrdinalIgnoreCase))
            {
                var ordinary = group.Count(f => !Separate(f.Original));
                if (ordinary > 5)
                {
                    var source = Path.GetDirectoryName(group.First().Original);
                    yield return (moved ? "原来的 " + source + " 另存到了 " : "") + Full(group.Key) + "（" + ordinary + " 个文件）";
                }
                foreach (var file in group)
                    if (ordinary <= 5 || Separate(file.Original))
                        yield return (moved ? "原来的 " + file.Original + " 另存到了 " : "") + Full(file.Path);
            }
        }

        List<string> Details()
        {
            var said = FileNotes(back.Where(Has).Distinct().Select(f => (f, f)), false).Select(f => "放回了安装前的 " + f).ToList();
            if (removed.Count > 0) said.Add("安装时补上的 " + string.Join("、", removed) + " 已经收走，这套 BepInEx 现在不会启动。还要用它，请从它的官方包里把收走的文件放回游戏目录");
            said.AddRange(notes);
            if (movedResults != null) said.Add(movedResults);
            said.AddRange(FileNotes(saved.Where(f => Has(f.Copy)).Distinct(), true));
            // 有的另存文件夹上面没说到：以前存的，或者重试之前存的。按文件找，刚建好就被打断的空文件夹不算。
            if (Entries(new[] { Kept }).Any(f => !f.Link && !said.Any(s => s.Contains(Full(string.Join("\\", f.Path.Split('\\').Take(2)) + "\\")))))
                said.Add("以前另存过的文件在 " + Full(Kept) + "，确认用不到再删");
            return said;
        }

        public string Notice => string.Concat(Details().Distinct().Select(s => "\n" + s));

        static string Brief(IEnumerable<string> files, string between) => string.Join(between, files.GroupBy(Path.GetDirectoryName).SelectMany(g => g.Count() > 5 ? new[] { g.Key + "（" + g.Count() + " 个文件）" } : g.ToArray()));

        /// <summary>先写在旁边再换上去，任何时候断电，看到的不是旧的就是新的。</summary>
        void Put(string path, byte[] data)
        {
            touching = path;
            Directory.CreateDirectory(Path.GetDirectoryName(At(path)));
            if (Has(path + Fresh)) Take(path + Fresh);
            // 如果别人抢先占用了这个名字，CreateNew 会失败，不清理并非本次创建的内容。
            using (var to = new FileStream(At(path + Fresh), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                to.Write(data, 0, data.Length);
                to.Flush(true);
            }
            Move(path + Fresh, path);
        }

        void Move(string from, string to, string busy = null)
        {
            touching = to;
            Directory.CreateDirectory(Path.GetDirectoryName(At(to)));
            Writable(to);
            touching = busy ?? to;
            if (MoveFileEx(At(from), At(to), 1 | 2 | 8)) return;      // 覆盖，可以跨盘，落盘后才返回
            var why = new Win32Exception();
            throw why.NativeErrorCode == 5 ? new UnauthorizedAccessException(why.Message) : (Exception)new IOException(why.Message, why.NativeErrorCode);
        }

        void Delete(string path)
        {
            if (!Has(path)) return;
            touching = path;
            Writable(path);
            File.Delete(At(path));
        }

        /// <summary>只读的文件直接换、直接删会报没有权限，先去掉只读。</summary>
        void Writable(string path) { if (Has(path) && (File.GetAttributes(At(path)) & FileAttributes.ReadOnly) != 0) File.SetAttributes(At(path), FileAttributes.Normal); }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool MoveFileEx(string from, string to, int flags);

        readonly Dictionary<string, Dictionary<string, object>> records = new Dictionary<string, Dictionary<string, object>>();

        Dictionary<string, object> Decode(string file, bool reduceOnly = false)
        {
            if (!Has(file)) return null;
            var zh = file.StartsWith(ZhRecord, StringComparison.OrdinalIgnoreCase);
            var key = zh ? "Loader" : "loader";
            try
            {
                var obj = Json.Parse(Encoding.UTF8.GetString(Bytes(file)).TrimStart('\uFEFF')) as Dictionary<string, object>;
                if (!(obj.Get(key) is List<object>)) return null;
                var dir = obj.Text(zh ? "GameDir" : "gameDir");
                if (dir.Length > 0) return Same(dir.Replace('/', '\\').TrimEnd('\\'), root) ? obj : null;
                // 旧记录不带根目录，不能把碰巧同名的外来清单当作认领。只用原发行版插件印证。
                var dll = zh ? ZhDll : PluginDll;
                var version = obj.Text(zh ? "Version" : "version");
                if (reduceOnly && zh && !Has(dll) && (version == "0.1.0-beta.1" || version == "0.1.0-beta.2")
                    && obj.Items("Plugin").OfType<string>().Any(f => Same(f.Replace('/', '\\'), ZhDll))) return obj;
                // beta.1～3 先放好清单、最后才把同目录的 .zhcn-new 改成 DLL。中断时仍能逐字节核对原包。
                var source = !zh && !Has(dll) ? dll + ".zhcn-new" : dll;
                if (!Filled(source) || version.Length == 0) return null;
                // 旧汉化三个不同修订的 ProductVersion 都是 0.1.0，按同路径实包内容识别。
                if (!Historical(dll, Bytes(source), (zh ? "AliceGear-zhCN-" : "AliceGearAssistant-") + version)) return null;
                // 临时件能佐证这一次旧安装留下的备份，不能授权删除它尚未放完的引导。
                if (source != dll) obj[key] = new List<object>();
                return obj;
            }
            catch (FormatException) { return null; }
        }

        Dictionary<string, object> Read(string record)
        {
            if (!records.TryGetValue(record, out var o))
            {
                // beta.3 卸载时删掉主记录和插件、只剩副本。这时副本已失效，不能认领后来手动装的 BepInEx。
                var present = Has(record) || Has(record == Record ? PluginDll : ZhDll);
                var primary = present ? Decode(record) : null;
                var copy = present ? Decode(record + Copy) : null;
                o = primary ?? copy;
                if (primary != null && copy != null && record == Record && Same(primary.Text("gameDir"), root)
                    && Same(copy.Text("gameDir"), root) && Same(primary.Text("version"), copy.Text("version")))
                {
                    // 旧汉化会只改主记录。若对引导归属有分歧，只有两份都确认的才可删，不能丢掉对方补的备份登记。
                    var common = copy.Items("loader").OfType<string>().Select(p => p.Replace('/', '\\')).ToArray();
                    o["loader"] = primary.Items("loader").OfType<string>().Where(p => In(common, p.Replace('/', '\\'))).ToList<object>();
                }
                records[record] = o;
            }
            return o;
        }

        /// <summary>记录里的文件清单，读不出来是 null。</summary>
        List<string> Names(string record, string key) => (Read(record).Get(key) as List<object>)?.OfType<string>().Select(f => f.Replace('/', '\\')).ToList();
    }
}
