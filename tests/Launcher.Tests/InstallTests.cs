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
            Directory.CreateDirectory(At(@"BepInEx\plugins\AliceGearAssistant\runtime\results"));
            var runtime = new[] { @"BepInEx\plugins\AliceGearAssistant\runtime\session.json", @"BepInEx\plugins\AliceGearAssistant\runtime\results\1.json", @"BepInEx\config\BepInEx.cfg", @"BepInEx\cache\chainloader_typeloader.dat", @"BepInEx\LogOutput.log" };
            foreach (var made in runtime)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(At(made)));
                File.WriteAllText(At(made), "x");
            }
            var said = f.Remove();
            Check("卸完保留运行文件和日志", runtime.All(x => File.ReadAllText(At(x)) == "x") &&
                !File.Exists(At("winhttp.dll")) && !File.Exists(Path.Combine(f.PluginDir, "AliceGearAssistant.dll")) && said.Contains("runtime"), said);
            Refused("没装时不能卸", "没有装插件", () => f.Remove());

            full = Start();
            f.Install();
            installed = Tree();
            File.Delete(At(@"BepInEx\core\0Harmony.dll"));
            File.WriteAllText(At(@"BepInEx\core\BepInEx.Preloader.dll"), "");
            File.WriteAllText(At("winhttp.dll"), "");
            Check("缺文件看得出来", f.Loader() == LoaderState.Broken && f.Conflict() == null);
            f.Install();
            var retained = Directory.GetFiles(At("AliceGearAssistant-保留"));
            Check("损坏文件在修复时另存", retained.Length == 2 && retained.All(path => new FileInfo(path).Length == 0));
            var lines = f.InstallNotice.Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            Check("修复提示逐行列出可直接使用的相对路径", lines.Length == 3 && lines[0].Contains("已另外保存一份") &&
                retained.All(path => lines.Skip(1).Any(line => At(line) == path)), f.InstallNotice);
            foreach (var path in retained) File.Delete(path);
            Directory.Delete(At("AliceGearAssistant-保留"));
            Check("补齐", Same(Tree(), installed));
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(x => !x.Contains("alice_main"))) File.SetAttributes(file, FileAttributes.ReadOnly);
            f.Install();
            f.Remove();
            Check("只读的文件也能更新和卸载", Same(Tree(), full));

            f.Install();
            var other = At(@"BepInEx\plugins\Other.dll");
            File.WriteAllText(other, "other");
            said = f.Remove();
            Check("别的插件在用就留着 BepInEx", File.Exists(other) && File.Exists(At("winhttp.dll")) && !Directory.Exists(f.PluginDir) && said.Contains("别的插件"), said);

            // 汉化还在用 BepInEx：清单交给汉化的记录，由最后卸载的那个收尾
            Start();
            f.Install();
            Put(@"BepInEx\plugins\AliceGearZhCN\AliceGearZhCN.dll", "zh");
            Put(@"BepInEx\plugins\AliceGearZhCN\installed.json", "{\"Version\":\"1\",\"Loader\":[],\"Plugin\":[\"x\"],\"Backup\":[]}");
            f.Remove();
            var record = Json.Parse(File.ReadAllText(At(@"BepInEx\plugins\AliceGearZhCN\installed.json")));
            Check("BepInEx 的清单交给了汉化", record.Items("Loader").Contains(@"BepInEx\core\BepInEx.dll") && record.Items("Loader").Contains("winhttp.dll") && record.Text("Version") == "1" && record.Items("Plugin").Count == 1);

            // 接口契约试验，不冒充真正的下一版汉化。大小写、路径、未知字段、去重。
            Start();
            Put(@"BepInEx\config\BepInEx.cfg", "原配置");
            Put(@"BepInEx\LogOutput.log", "原日志");
            f.Install();
            var own = Json.Parse(File.ReadAllText(At(@"BepInEx\plugins\AliceGearAssistant\installed.json")));
            Check("助手 preserve 为相对路径数组", own.Items("preserve").Count == 2 && own.Items("preserve").Contains(@"BepInEx\config\BepInEx.cfg"));
            Put(@"BepInEx\plugins\AliceGearZhCN\AliceGearZhCN.dll", "接口样本");
            var zhPath = @"BepInEx\plugins\AliceGearZhCN\installed.json";
            Put(zhPath, "{\"Version\":\"1\",\"Loader\":[],\"Plugin\":[\"x\"],\"Backup\":[],\"Preserve\":[\"bepinex/config/BepInEx.cfg\",\"BepInEx/cache/chainloader_typeloader.dat\"],\"Previous\":[\"原词库\"],\"Extra\":{\"x\":true}}");
            f.Remove();
            var merged = Json.Parse(File.ReadAllText(At(zhPath)));
            Check("向新汉化移交 Preserve 取并集并保留未知字段", merged.Items("Preserve").Count == 3
                && merged.Items("Preserve").Contains(@"BepInEx\LogOutput.log") && merged.Items("Preserve").Contains(@"BepInEx\cache\chainloader_typeloader.dat")
                && merged.Items("Previous").Contains("原词库") && merged.Get("Extra").Flag("x") && merged.Get("preserve") == null);

            Start();
            f.Install();
            var empty = Json.Parse(File.ReadAllText(At(@"BepInEx\plugins\AliceGearAssistant\installed.json")));
            Check("空 preserve 也声明交接能力", empty.Get("preserve") is List<object> list && list.Count == 0);

            // 玩家自己的 BepInEx：能用就一个字节都不动，坏的补上，卸载时改回原样
            full = Start();
            f.Install();
            Directory.Delete(At(@"BepInEx\plugins"), true);
            File.WriteAllText(At("doorstop_config.ini"), "[General]\nenabled = true\ntarget_assembly = BepInEx\\core\\BepInEx.Preloader.dll\n# 我改的\n");
            var mine = Tree();
            f.Install();
            Check("不动玩家的 BepInEx", mine.All(m => Tree().Contains(m)));
            said = f.Remove();
            Check("卸载后玩家的还在", Same(Tree(), mine) && said.Contains("不是本程序装的"), said);
            File.WriteAllText(At("doorstop_config.ini"), "[UnityDoorstop]\nenabled=false\ntargetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\n");
            File.Delete(At("winhttp.dll"));
            File.Delete(At(@"BepInEx\core\MonoMod.Utils.dll"));
            mine = Tree();
            f.Install();
            Check("玩家的坏了就补好", f.Ready);
            f.Install();
            f.Remove();
            Check("补过的卸载时放回原样", Same(Tree(), mine));

            // 换到一半有文件被占用，要全部还原
            Start();
            f.Install();
            File.WriteAllText(At(@"BepInEx\core\BepInEx.dll"), "旧的");
            File.WriteAllText(At("winhttp.dll"), "");
            mine = Tree();
            using (File.Open(At(@"BepInEx\core\BepInEx.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Refused("文件被占用", "没有完成", () => f.Install());
            Check("失败后还原，不留临时文件", Same(Tree(), mine));
            using (File.Open(At(@"BepInEx\core\0Harmony.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Refused("卸到一半被占用", "没有完成", () => f.Remove());
            Check("卸载遇锁后原件不变", Same(Tree(), mine));
            said = f.Remove();
            retained = Directory.GetFiles(At("AliceGearAssistant-保留"));
            Check("解锁后保留两份修改并列出路径", retained.Length == 2 &&
                retained.Any(path => File.ReadAllText(path) == "旧的") && retained.Any(path => new FileInfo(path).Length == 0) &&
                retained.All(path => said.Contains(Path.GetFileName(path))), said);
            Check("加载目录没有剩下旧插件和失效引导", !Directory.Exists(At("BepInEx")) && !File.Exists(At("winhttp.dll")));

            foreach (var (what, word, act) in new (string, string, Action)[]
            {
                ("BepInEx 6", "BepInEx 6", () => Put(@"BepInEx\core\BepInEx.Core.dll", "6")),
                ("别的工具占着 winhttp.dll", "别的 mod 工具", () => { Put("winhttp.dll", "x"); File.WriteAllBytes(At("winhttp.dll"), Program.Pe(0x8664)); }),
                ("别的工具改了配置", "别的 mod 工具", () => Put("doorstop_config.ini", "[General]\ntarget_assembly = UnityModManager\\UnityModManager.dll\n")),
                ("32 位的 winhttp.dll", "32 位", () => { Put("winhttp.dll", "x"); File.WriteAllBytes(At("winhttp.dll"), Program.Pe(0x14C)); }),
            })
            {
                Start();
                act();
                mine = Tree();
                Refused(what, word, () => f.Install());
                Check(what + "时什么都不动", Same(Tree(), mine) && f.Conflict() != null);
            }
        }

        static List<string> Before;

        /// <summary>清空，只留假游戏本身。</summary>
        static List<string> Start()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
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
