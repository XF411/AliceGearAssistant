using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>一键安装、修复、卸载。在空的假游戏目录里来回折腾，卸完要和没装过一样。</summary>
    static class InstallTests
    {
        static string root;
        static GameFolder f;
        static string At(string path) => Path.Combine(root, path);

        public static void Run(string work)
        {
            // 用嵌在程序里的插件，连内嵌一起测
            var bundled = GameFolder.Bundled;
            GameFolder.Bundled = null;
            try { All(work); }
            finally { GameFolder.Bundled = bundled; }
        }

        static void All(string work)
        {
            root = Path.Combine(work, "安装 测试 & (1)", GameFolder.ProductId);
            var full = Start();
            f.Install();
            Check("全新安装", f.Ready && f.Loader() == LoaderState.Good && File.Exists(At("winhttp.dll")) && File.Exists(At(@"BepInEx\core\0Harmony.dll")));
            var installed = Tree();
            var plugin = At(@"BepInEx\plugins\AliceGearAssistant\AliceGearAssistant.dll");
            File.Delete(plugin);
            var model = new MainModel(Program.Quick, new Settings { GameDir = root, CheckUpdates = false });
            Check("安装记录还在但 DLL 缺失时，选项页和提示都要求修复", model.PluginText.Contains("缺了文件")
                && model.InstallButton == "修复" && model.CanInstall && model.SayTitle == "插件缺了文件"
                && model.NoticeButton == "修复" && model.Notice.Contains("隔离区") && !model.Notice.Contains("信任"));
            f.Install();
            model.CheckFolder();
            Check("修复后显示版本，不再说缺件", model.PluginText.Contains(GameFolder.BundledVersion)
                && model.InstallButton == "重新安装" && Same(installed, Tree()));
            model.Close();
            Directory.CreateDirectory(At(@"BepInEx\plugins\AliceGearAssistant\runtime\results"));
            var runtime = new[] { @"BepInEx\plugins\AliceGearAssistant\runtime\session.json", @"BepInEx\plugins\AliceGearAssistant\runtime\results\1.json", @"BepInEx\config\BepInEx.cfg", @"BepInEx\cache\chainloader_typeloader.dat", @"BepInEx\LogOutput.log" };
            foreach (var made in runtime)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(At(made)));
                File.WriteAllText(At(made), made.EndsWith("session.json") ? "{\"port\":1,\"token\":\"local\"}" : "x");
            }
            var said = f.Remove();
            var kept = Directory.GetFiles(At("AliceGear-保留"), "*", SearchOption.AllDirectories);
            var results = kept.Length == 1 ? Path.GetDirectoryName(kept[0]).Substring(root.Length + 1) : "没有";
            Check("卸完留下设置和日志，运行记录移出插件文件夹", runtime.Skip(2).All(x => File.ReadAllText(At(x)) == "x" && said.Contains(x)) &&
                !File.Exists(At("winhttp.dll")) && !Directory.Exists(f.PluginDir) && kept.Length == 1 && kept[0].EndsWith(@"runtime\results\1.json")
                && said.Contains("原来的运行记录（1 份）另存到了 " + At(results)), said);
            Check("没装时再卸也不报错", f.Remove().Contains("没有装助手"));

            full = Start();
            f.Install();
            installed = Tree();
            File.Delete(At(@"BepInEx\core\0Harmony.dll"));
            File.WriteAllText(At(@"BepInEx\core\BepInEx.Preloader.dll"), "");
            File.WriteAllText(At("winhttp.dll"), "");
            Check("缺文件看得出来", f.Loader() == LoaderState.Broken && f.Conflict() == null);
            f.Install();
            var empty = Directory.GetFiles(At("AliceGear-保留"), "*", SearchOption.AllDirectories);
            Check("空文件也有归属，修复后能按原路径找到两份", Same(Tree().Where(t => !t.Contains("AliceGear-保留")).ToList(), installed)
                && empty.Length == 2 && empty.All(path => File.ReadAllBytes(path).Length == 0)
                && empty.Any(path => path.EndsWith("winhttp.dll")) && empty.Any(path => path.EndsWith(@"BepInEx\core\BepInEx.Preloader.dll"))
                && f.InstallNotice.Contains("AliceGear-保留"), f.InstallNotice);
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(x => !x.Contains("alice_main"))) File.SetAttributes(file, FileAttributes.ReadOnly);
            f.Install();
            f.Remove();
            Check("只读的文件也能更新和卸载，保留件不动", Same(Tree().Where(t => !t.Contains("AliceGear-保留")).ToList(), full) && empty.All(File.Exists));

            f.Install();
            var other = At(@"BepInEx\plugins\Other.dll");
            File.WriteAllText(other, "other");
            said = f.Remove();
            Check("别的插件在用就留着 BepInEx", File.Exists(other) && File.Exists(At("winhttp.dll")) && !Directory.Exists(f.PluginDir) && said.Contains("别的插件"), said);

            // 汉化还在用 BepInEx：清单交给汉化的记录，由最后卸载的那个收尾
            Start();
            f.Install();
            Put(@"BepInEx\plugins\AliceGearZhCN\AliceGearZhCN.dll", "zh");
            Put(@"BepInEx\plugins\AliceGearZhCN\installed.json", "{\"GameDir\":" + Json.Write(root) + ",\"Version\":\"1\",\"Loader\":[],\"Plugin\":[\"x\"],\"Backup\":[]}");
            f.Remove();
            var record = Json.Parse(File.ReadAllText(At(@"BepInEx\plugins\AliceGearZhCN\installed.json")));
            Check("BepInEx 的清单交给了汉化", record.Items("Loader").Contains(@"BepInEx\core\BepInEx.dll") && record.Items("Loader").Contains("winhttp.dll") && record.Text("Version") == "1" && record.Items("Plugin").Count == 1);

            // 不认识的字段原样留着；有副本的两份写成一样
            Start();
            f.Install();
            Put(@"BepInEx\plugins\AliceGearZhCN\AliceGearZhCN.dll", "接口样本");
            var zhPath = @"BepInEx\plugins\AliceGearZhCN\installed.json";
            foreach (var copy in new[] { zhPath, zhPath + ".recovery" }) Put(copy, "{\"GameDir\":" + Json.Write(root) + ",\"Version\":\"1\",\"Loader\":[],\"Plugin\":[\"x\"],\"Backup\":[],\"Preserve\":[],\"Previous\":[\"原词库\"],\"Extra\":{\"x\":true}}");
            f.Remove();
            var merged = Json.Parse(File.ReadAllText(At(zhPath)));
            Check("移交时保留未知字段，副本一致", merged.Items("Previous").Contains("原词库") && merged.Get("Extra").Flag("x") && merged.Items("Loader").Contains("winhttp.dll")
                && File.ReadAllText(At(zhPath)) == File.ReadAllText(At(zhPath + ".recovery")));

            // 玩家自己的 BepInEx：能用就一个字节都不动，坏的补上，卸载时改回原样
            full = Start();
            f.Install();
            Directory.Delete(At("BepInEx\\plugins"), true);
            File.WriteAllText(At("doorstop_config.ini"), "[General]\nenabled = true\ntarget_assembly = BepInEx\\core\\BepInEx.Preloader.dll\n# 我改的\n");
            var mine = Tree();
            f.Install();
            Check("不动玩家的 BepInEx", mine.All(m => Tree().Contains(m)));
            said = f.Remove();
            Check("卸载后玩家的还在", Same(Tree(), mine) && said.Contains("留着没动"), said);
            File.WriteAllText(At("doorstop_config.ini"), "[UnityDoorstop]\nenabled=false\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\n");
            File.Delete(At("winhttp.dll"));
            var component = At(@"BepInEx\core\MonoMod.Utils.dll");
            var present = File.ReadAllBytes(component);
            mine = Tree();
            File.Delete(component);
            var config = At("doorstop_config.ini");
            var backup = config + ".zhcn-backup";
            var original = File.ReadAllBytes(config);
            f.Install();
            var repaired = File.ReadAllBytes(config);
            Check("玩家的坏了就补好", f.Ready && f.Loader() == LoaderState.Good && !repaired.SequenceEqual(original));
            f.Install();
            said = f.Remove();
            Check("玩家核心补好的组件原位保留，收走补的代理并说明组件位置",
                File.Exists(component) && File.ReadAllBytes(component).SequenceEqual(present)
                && !File.Exists(At("winhttp.dll")) && said.Contains("安装时补上的文件也留着") && said.Contains(component), said);
            // 预装新核心、旧配置。官方整模板也可能来自玩家另装的同版包，卸载时两份都要留并说清位置。
            Check("保留当前配置、原件和另存副本并提示路径",
                File.Exists(config) && File.ReadAllBytes(config).SequenceEqual(repaired)
                && File.Exists(backup) && File.ReadAllBytes(backup).SequenceEqual(original)
                && said.Contains("保留了现在的 " + config) && said.Contains("安装前的那份在 " + backup)
                && Directory.GetFiles(At("AliceGear-保留"), "doorstop_config.ini", SearchOption.AllDirectories)
                    .Any(path => File.ReadAllBytes(path).SequenceEqual(original)), said);
            var outside = Path.Combine(work, "保留现用配置.ini");
            File.Move(config, outside);
            File.Move(backup, config);
            Check("按说明放回旧配置后仅多补好的组件，现件仍在游戏目录外",
                Same(Tree().Where(t => !t.Contains("AliceGear-保留")).ToList(), mine)
                && File.ReadAllBytes(outside).SequenceEqual(repaired));

            // 和随包一模一样的 BepInEx，没有记录说是工具装的，就是玩家自己的
            Start();
            f.Install();
            Directory.Delete(f.PluginDir, true);
            mine = Tree();
            Put(@"BepInEx\plugins\AliceGearAssistant\AliceGearAssistant.dll", "手动放的");
            f.Install();
            said = f.Remove();
            Check("手动放过插件的人，自己装的 BepInEx 留着", mine.Where(m => !m.EndsWith("|dir")).All(m => Tree().Contains(m)) && said.Contains("留着没动"), said);

            // 有文件被占用：说清是哪个，松开后再点一次就好
            Start();
            f.Install();
            File.WriteAllText(At(@"BepInEx\core\BepInEx.dll"), "旧的");
            File.WriteAllText(At("winhttp.dll"), "");
            using (File.Open(At(@"BepInEx\core\BepInEx.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Refused("装的时候被占用", @"BepInEx\core\BepInEx.dll 正被别的程序占着", () => f.Install());
            f.Install();
            Check("松开后装好，改过的那份另存了", f.Ready && Directory.GetFiles(At("AliceGear-保留"), "BepInEx.dll", SearchOption.AllDirectories).Any(x => File.ReadAllText(x) == "旧的"));
            using (File.Open(At(@"BepInEx\core\0Harmony.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Refused("卸的时候被占用", @"BepInEx\core\0Harmony.dll 正被别的程序占着", () => f.Remove());
            f.Remove();
            Check("松开后卸干净", !Directory.Exists(At("BepInEx")) && !File.Exists(At("winhttp.dll")));

            foreach (var (what, word, act) in new (string, string, Action)[]
            {
                ("BepInEx 6", "BepInEx 6", () => Put(@"BepInEx\core\BepInEx.Core.dll", "6")),
                ("别的工具占着 winhttp.dll", "别的 mod 工具", () => { Put("winhttp.dll", "x"); File.WriteAllBytes(At("winhttp.dll"), Program.Pe(0x8664)); }),
                ("别的工具改了配置", "别的 mod 工具", () => { Put("winhttp.dll", "x"); File.WriteAllBytes(At("winhttp.dll"), Program.Pe(0x8664)); Put("doorstop_config.ini", "[General]\ntarget_assembly = UnityModManager\\UnityModManager.dll\n"); }),
            })
            {
                Start();
                act();
                mine = Tree();
                Refused(what, word, () => f.Install());
                Check(what + "时什么都不动", Same(Tree(), mine) && f.Conflict() != null);
            }

            // 坏的 winhttp.dll 游戏载入不了：另存以后换成好的，卸载时不放回来
            Start();
            File.WriteAllBytes(At("winhttp.dll"), Program.Pe(0x14C));
            Check("32 位的 winhttp.dll 看得出要修", f.Loader() == LoaderState.Broken && f.Conflict() == null);
            f.Install();
            said = f.InstallNotice;
            f.Remove();
            Check("32 位的 winhttp.dll 换掉，坏件另存", said.Contains("原来的 winhttp.dll 另存到了 ") && !File.Exists(At("winhttp.dll"))
                && Directory.GetFiles(At("AliceGear-保留"), "winhttp.dll", SearchOption.AllDirectories).Any(x => File.ReadAllBytes(x).SequenceEqual(Program.Pe(0x14C))), said);
        }

        static List<string> Before;

        /// <summary>清空，只留假游戏本身。</summary>
        static List<string> Start()
        {
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
            Put("alice_main.exe", "game");
            Put(@"alice_main_Data\globalgamemanagers", "game");
            f = new GameFolder(root);
            return Before = Tree();
        }

        static void Put(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(path)));
            File.WriteAllText(At(path), text);
        }

        static List<string> Tree() => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(p => p.Substring(root.Length) + "|" + (File.Exists(p) ? Convert.ToBase64String(System.Security.Cryptography.MD5.Create().ComputeHash(File.ReadAllBytes(p))) : "dir")).OrderBy(x => x, StringComparer.Ordinal).ToList();

        static bool Same(List<string> a, List<string> b) => a.SequenceEqual(b);
        static void Check(string what, bool ok, string got = "") => Program.Check(what, ok, got.Length > 0 ? got : string.Join("  ", Tree().Select(t => t.Split('|')[0])));

        static void Refused(string what, string word, Action act)
        {
            string message = null;
            try { act(); }
            catch (UserError e) { message = e.Message; }
            Program.Check(what, message?.Contains(word) == true, message);
        }
    }
}
