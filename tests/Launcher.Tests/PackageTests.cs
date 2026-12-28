using System;
using System.IO;
using System.Linq;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>从实际安装目录回读 DLL 的 ProductVersion，不改文件版本。只在新建的临时目录写入。</summary>
    static class PackageTests
    {
        public static void Run(string previous, string current, string configDir, string expectedGame)
        {
            var root = Path.Combine(Path.GetTempPath(), "aga-packages-" + Guid.NewGuid().ToString("N"));
            var f = new GameFolder(root);
            var path = Path.Combine(f.PluginDir, "AliceGearAssistant.dll");
            var bundle = GameFolder.Bundled;
            var local = Settings.LocalDir;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "alice_main_Data"));
                File.WriteAllText(Path.Combine(root, "alice_main.exe"), "占位");
                Directory.CreateDirectory(f.PluginDir);
                File.Copy(current, path);
                GameFolder.Bundled = previous;
                Program.Check("读取真实 DLL 并识别降级", ReleaseVersion.Newer(f.InstalledVersion, GameFolder.BundledVersion));
                Settings.LocalDir = configDir;
                var report = RunReport.Last();
                Program.Check("读回上次运行历史", report?.ExitCode == 2 && report.Restarts == 1 && report.Problem == "测试历史"
                    && report.NameOf("auto_battle") == "星期任务");
                var settings = Settings.Load();
                var cached = settings.Known.Single(t => t.Id == "free_gacha");
                Program.Check("历史名称、勾选值保留，新版显示选拔", report?.NameOf("free_gacha") == "免费招募"
                    && cached.Name == "免费招募" && !settings.IsOn(cached) && Plan.ForDisplay(cached).Name == "免费选拔");
                Program.Check("旧循环解析转入常驻且不再列为日常", settings.Resident.Flag("analyze") && !settings.Resident.Flag("battle")
                    && !settings.Resident.Flag("mute") && !settings.Tasks.ContainsKey("analyze_loop")
                    && settings.Option("enter", "muteMinimized") == null && settings.Known.All(t => t.Id != "analyze_loop"));
                Program.Check("保留关闭版本提示和无关参数", !settings.CheckUpdates && settings.Option("enter", "fullDownload") is false);
                Program.Check("便携版非默认设置与中文路径", settings.GameDir == expectedGame && !settings.Minimize && !settings.Restart
                    && settings.Navigator == 3 && settings.ScheduleTime == "05:39" && !settings.ScheduleOn);
                Program.Check("便携版任务选择和参数", !settings.IsOn(new TaskInfo { Id = "auto_battle" })
                    && settings.IsOn(new TaskInfo { Id = "private_multi", DefaultOn = false })
                    && settings.Option("auto_battle", "switchParty") is false && settings.Option("auto_battle", "regularBattle") is true
                    && settings.Option("auto_battle", "evenIfFull") is false);
            }
            finally
            {
                GameFolder.Bundled = bundle;
                Settings.LocalDir = local;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
