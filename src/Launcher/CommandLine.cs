using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AliceGearAssistant.Launcher
{
    /// <summary>命令行用法。结果 JSON 写到标准输出，过程写到标准错误，好坏看退出码。</summary>
    public static class CommandLine
    {
        const string Help = @"用法：
  AliceGearAssistant.exe --run [任务id,任务id…] [--exit] [--game 游戏目录]
      启动游戏并跑任务。不写任务就跑界面里勾选的那些。--exit 表示跑完关掉游戏。
  AliceGearAssistant.exe --check [--game 游戏目录]
      只检查游戏目录、BepInEx 和插件，不启动游戏。
  AliceGearAssistant.exe --install [--game 游戏目录]
      安装或更新游戏目录里的插件（只写本项目自己的文件）。
退出码：
  0 全部完成   1 有失败或没跑完   2 有要人处理的   3 维护中
  4 没能开始   5 游戏里已经有一轮在跑   64 参数不对
这是窗口程序，要等它跑完并取退出码：
  cmd         start /wait AliceGearAssistant.exe --run --exit
  PowerShell  (Start-Process AliceGearAssistant.exe '--run --exit' -Wait -PassThru).ExitCode
  取 JSON     AliceGearAssistant.exe --run --exit | ConvertFrom-Json";

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] static extern int GetFileType(IntPtr handle);

        public static int Run(string[] args)
        {
            var piped = GetFileType(GetStdHandle(-11)) != 0;
            if (!piped) AttachConsole(-1);
            var utf8 = new UTF8Encoding(false);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), piped ? utf8 : Console.OutputEncoding) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), piped ? utf8 : Console.OutputEncoding) { AutoFlush = true });

            string command = null, tasks = null;
            var exit = false;
            var settings = LoadSettings();
            for (var i = 0; i < args.Length; i++)
            {
                var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--");
                switch (args[i])
                {
                    case "--run": command = "run"; if (hasValue) tasks = args[++i]; break;
                    case "--check": case "--install": case "--help": command = args[i].Substring(2); break;
                    case "--exit": exit = true; break;
                    case "--game" when hasValue: settings.GameDir = args[++i]; break;
                    default: Console.Error.WriteLine("不认识的参数：" + args[i] + "\n" + Help); return RunReport.BadArguments;
                }
            }

            void Print(object result)
            {
                var json = Json.Write(result);
                // 被别的程序读取时只用 ASCII，对方按什么编码读都不会乱码
                Console.WriteLine(piped ? Regex.Replace(json, "[^\x00-\x7f]", m => "\\u" + ((int)m.Value[0]).ToString("x4")) : json);
            }

            switch (command)
            {
                case "run":
                    var report = Wait(() => RunTasks(settings, tasks, exit));
                    Print(report.ToJson());
                    return report.ExitCode;
                case "check": return Check(settings, Print);
                case "install":
                    try { (settings.Folder() ?? throw new UserError("找不到游戏目录，请用 --game 指定")).InstallPlugin(); }
                    catch (UserError e) { Console.Error.WriteLine(e.Message); return RunReport.NotStarted; }
                    return Check(settings, Print);
                case "help": Console.WriteLine(Help); return 0;
                default: Console.Error.WriteLine(Help); return RunReport.BadArguments;
            }
        }

        static Settings LoadSettings()
        {
            try { return Settings.Load(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return new Settings(); }
        }

        static async Task<RunReport> RunTasks(Settings settings, string tasks, bool exit)
        {
            var log = new Journal("-cli");
            log.Added += line => Console.Error.WriteLine(line);
            var ids = tasks?.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).ToList();
            var link = new GameLink(settings.Folder, log);
            var done = false;
            var watching = link.Watch(() => done);
            var report = await new DailyRun(link, settings, log).Go(known => ids ?? Plan.Daily(known, settings.IsOn), exit);
            done = true;
            await watching;
            try { report.Save(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { log.Warn("结果没有存下来：" + e.Message); }
            return report;
        }

        static int Check(Settings settings, Action<object> print)
        {
            var folder = settings.Folder();
            var loader = folder?.LoaderProblem();
            var plugin = folder?.Plugin();
            var ok = folder != null && loader == null && plugin == PluginState.Ready;
            print(new Dictionary<string, object>
            {
                ["ok"] = ok, ["gameDir"] = folder?.Root, ["gameRunning"] = folder != null && GameProcess.Find(folder.Root) != 0,
                ["loaderProblem"] = folder == null ? "找不到游戏目录" : loader,
                ["plugin"] = plugin?.ToString().ToLowerInvariant(), ["pluginVersion"] = folder?.InstalledVersion, ["bundledVersion"] = GameFolder.VersionOf(GameFolder.Bundled),
            });
            return ok ? RunReport.Ok : RunReport.NotStarted;
        }

        /// <summary>在当前线程上跑完一个异步流程。所有代码都在这一个线程上，不用加锁。</summary>
        public static T Wait<T>(Func<Task<T>> work)
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();
            var task = work();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return task.GetAwaiter().GetResult();
        }
    }
}
