using System;
using System.IO;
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
                Test("--run", "analyze_loop,inbox,free_gacha", "--exit", "--game", root);
                Program.Check("命令行结束的是本次启动的无窗口夹具", GameProcess.Find(root) == 0);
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
