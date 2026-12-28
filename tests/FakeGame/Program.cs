using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AliceGearAssistant.FakeGame
{
    /// <summary>
    /// 假游戏，给启动器测试用：有同名进程、同类名的窗口、真的插件接口，任务只是做做样子。
    /// 同目录的 scenario.txt 决定演哪一出：
    ///   normal 都正常　crash 第一次跑到解析时闪退　crashloop 每次都闪退　restart 第一次报断线　dialog 弹系统消息框直到出现 dismiss 文件
    ///   hang 卡死　noplugin 插件没加载　blocked 要人处理　slow 每步慢一点　quitstuck 退不掉　oldplugin 没有常驻功能的旧插件
    /// </summary>
    static class Program
    {
        internal static readonly string root = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string runtime = Path.Combine(root, "BepInEx", "plugins", "AliceGearAssistant", "runtime");
        internal static string scenario;
        internal static TaskEnd simulatedError;
        internal static bool battleLost;
        internal static IntPtr window;

        static void Main()
        {
            scenario = File.ReadAllText(Path.Combine(root, "scenario.txt")).Trim();
            // 常驻开关的接口测试只走本机回环，不需要创建或显示游戏窗口。
            if (scenario.StartsWith("wire-", StringComparison.Ordinal)) scenario = scenario.Substring(5);
            else if (scenario != "wire")
            {
                var shown = new ManualResetEvent(false);
                new Thread(() => { window = FakeWindow.Create("UnityWndClass", "fake game", IntPtr.Zero); shown.Set(); FakeWindow.Pump(); }) { IsBackground = true }.Start();
                shown.WaitOne();
            }
            if (scenario == "noplugin") { Thread.Sleep(20000); return; }
            Thread.Sleep(300);

            Directory.CreateDirectory(Path.Combine(runtime, "results"));
            var main = new MainThread();
            var quit = false;
            var runner = new Runner(FakeTask.All()) { ReadGem = () => 1500, Finished = Save };
            runner.Trouble = () => simulatedError;
            var resident = new FakeResident();
            var gate = new QuitGate(() => runner.Busy, () => true,
                () => scenario == "battle" || scenario == "restartbattle" || scenario == "latebattle" || battleLost,
                () => scenario == "room" ? "Pages.BattleRoom.Create" : "HomeTop",
                () => runner.Round?.Interrupted == true && runner.Round.Results.Exists(r => r.Restart) && battleLost && scenario == "terminal");
            var api = new Api(runner)
            {
                Resident = resident.All,
                Where = () => ("HomeTop", "game", true),
                SelfCheck = () => new List<object> { Api.Map("name", "主页", "ok", true, "detail", ""), Api.Map("name", "选拔页", "ok", scenario != "selfcheck", "detail", "找不到按钮") },
                Quit = () => gate.Request(Clock.Now),
            };
            var server = new HttpServer(r => main.Run(() => Answer(api, r)));
            server.Start();
            var session = Path.Combine(runtime, "session.json");
            var version = FileVersionInfo.GetVersionInfo(typeof(Runner).Assembly.Location).ProductVersion.Split('+')[0];
            File.WriteAllText(session, Json.Write(Api.Map("port", server.Port, "token", server.Token, "pid", Process.GetCurrentProcess().Id, "version", version, "gameVersion", "1.109.1")));
            Log.Info("已启动，版本 0.1.0，游戏版本 1.109.1");

            var life = Stopwatch.StartNew();
            while (!quit && life.Elapsed.TotalMinutes < 3)
            {
                Clock.Advance(0.02);
                main.Pump();
                resident.Tick(runner.Busy);
                runner.Tick(Clock.Now);
                if (gate.Tick(Clock.Now)) quit = scenario != "quitstuck";
                Thread.Sleep(5);
            }
            File.Delete(session);
        }

        /// <summary>接口用插件真正的那份，这里只多做两件事：把收到的常驻设置记在同目录的 resident.log；演旧插件时去掉常驻功能。</summary>
        static object Answer(Api api, HttpRequest r)
        {
            var old = scenario == "oldplugin";
            if (r.Path == "/quit") File.AppendAllText(Path.Combine(root, "quit.log"), "quit" + Environment.NewLine);
            if (r.Path == "/resident")
            {
                if (old) throw new HttpError(404, "没有这个接口：" + r.Method + " " + r.Path);
                File.AppendAllText(Path.Combine(root, "resident.log"), r.Body + "\n");
            }
            var answer = api.Handle(r);
            if (old && r.Path == "/status") ((Dictionary<string, object>)answer).Remove("resident");
            if (scenario == "otherround" && r.Path == "/status" && answer is Dictionary<string, object> state
                && state["results"] is List<object> rows && rows.Count > 0)
                ((Dictionary<string, object>)rows[0])["task"] = "wrong";
            if (scenario == "oldstatus" && r.Path == "/status") ((Dictionary<string, object>)answer).Remove("interrupted");
            return answer;
        }

        static void Save(Round round)
        {
            round.DailyMissions = new List<object> { Api.Map("type", "daily", "id", 1, "progress", 1, "goal", 3, "endAt", 0, "status", 2) };
            File.WriteAllText(Path.Combine(runtime, "results", "20260101-" + DateTime.Now.Ticks + ".json"), Json.Write(round.ToJson()));
        }

        /// <summary>第一次返回 true，之后（包括重启后）都是 false。</summary>
        internal static bool Once()
        {
            var mark = Path.Combine(root, "once");
            if (File.Exists(mark)) return false;
            File.WriteAllText(mark, "");
            return true;
        }
    }
}
