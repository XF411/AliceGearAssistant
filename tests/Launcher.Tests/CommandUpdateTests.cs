using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>调用实际的应用入口，固定启动路径为本次无窗口夹具。保持开关开启，检查所有命令都不会查询版本。</summary>
    static class CommandUpdateTests
    {
        public static void Run(string root, Action<string> fresh)
        {
            fresh("wire");
            var target = Path.Combine(root, "alice_main.exe");
            if (Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET") != target
                || File.ReadAllText(Path.Combine(root, "scenario.txt")) != "wire")
                throw new InvalidOperationException("测试启动路径不符");
            var saved = new Settings { GameDir = root, CheckUpdates = true, Minimize = false, Restart = false };
            saved.Save();
            var get = UpdateCheck.Fetch;
            var open = UpdateCheck.Browse;
            var originalOut = Console.Out;
            var originalError = Console.Error;
            var requests = 0;
            try
            {
                UpdateCheck.Fetch = _ => { Interlocked.Increment(ref requests); return Task.FromResult("[]"); };
                UpdateCheck.Browse = _ => Interlocked.Increment(ref requests);
                void Test(params string[] args)
                {
                    var main = typeof(CommandLine).Assembly.EntryPoint;
                    var exit = (int)main.Invoke(null, new object[] { args });
                    Program.Check(args[0] + " 成功且没有检查更新或打开网页", exit == 0 && requests == 0, $"退出码 {exit}，请求 {requests} 次");
                }
                Test("--check", "--game", root);
                Test("--install", "--game", root);
                var mainEntry = typeof(CommandLine).Assembly.EntryPoint;
                var path = Path.Combine(Settings.LocalDir, "settings.json");
                var initial = File.ReadAllText(path);
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var args = new[] { "--run", "inbox", "--exit", "--game", root };
                    var result = (int)mainEntry.Invoke(null, new object[] { args });
                    Program.Check("设置被占用时命令行也不能用默认配置开跑", result == RunReport.NotStarted && GameProcess.Find(root) == 0
                        && !File.Exists(Path.Combine(root, "quit.log")) && requests == 0, result.ToString());
                    Test("--check", "--game", root);
                }
                Program.Check("拒绝后设置未变", File.ReadAllText(path) == initial);
                var dll = Path.Combine(root, @"BepInEx\plugins\AliceGearAssistant\AliceGearAssistant.dll");
                using (File.Open(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var args = new[] { "--run", "inbox", "--exit", "--game", root };
                    var result = (int)mainEntry.Invoke(null, new object[] { args });
                    var last = RunReport.Last();
                    Program.Check("插件被占用时以 4 退出，说明原因且没有运行或联网", result == RunReport.NotStarted
                        && last?.Problem.Contains("占用") == true && last.Count("skipped") == 1 && GameProcess.Find(root) == 0
                        && !File.Exists(Path.Combine(root, "quit.log")) && requests == 0, result + " " + last?.Problem);
                }
                Test("--run", "analyze_loop,inbox,free_gacha", "--exit", "--game", root);
                Program.Check("命令行结束的是本次启动的无窗口夹具", GameProcess.Find(root) == 0);
                var damaged = File.ReadAllBytes(path);
                File.WriteAllText(path, "{\"gameDir\":" + Json.Write(root) + ",\"checkUpdates\":\"x\"}");
                var original = File.ReadAllBytes(path);
                var before = Directory.GetFiles(Settings.LocalDir, "settings.json*.bad");
                for (int i = 0; i < 3; i++) Test("--check");
                Program.Check("只读检查不新建副本、不改原件、不联网", before.SequenceEqual(Directory.GetFiles(Settings.LocalDir, "settings.json*.bad"))
                    && File.ReadAllBytes(path).SequenceEqual(original) && requests == 0);
                File.WriteAllText(path, "{设置有误");
                Test("--run", "inbox", "--exit", "--game", root);
                Program.Check("损坏时命令行仍可运行，留下原件且不联网", Directory.GetFiles(Settings.LocalDir, "settings.json*.bad")
                    .Any(f => File.ReadAllText(f) == "{设置有误")
                    && requests == 0 && GameProcess.Find(root) == 0);
                File.WriteAllBytes(path, damaged);
                Test("--uninstall", "--game", root);
                Test("--help");
                Thread.Sleep(200);
                Program.Check("没有迟到的更新请求，原开关不变", requests == 0 && Settings.Load().CheckUpdates);
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
                UpdateCheck.Fetch = get;
                UpdateCheck.Browse = open;
            }
        }
    }
}
