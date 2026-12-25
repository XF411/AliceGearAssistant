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
    ///   hang 卡死　noplugin 插件没加载　blocked 要人处理　slow 每步慢一点　quitstuck 退不掉
    /// </summary>
    static class Program
    {
        static readonly string root = AppDomain.CurrentDomain.BaseDirectory;
        static readonly string runtime = Path.Combine(root, "BepInEx", "plugins", "AliceGearAssistant", "runtime");
        static string scenario;
        static IntPtr window;

        static void Main()
        {
            scenario = File.ReadAllText(Path.Combine(root, "scenario.txt")).Trim();
            var shown = new ManualResetEvent(false);
            new Thread(() => { window = FakeWindow.Create("UnityWndClass", "fake game", IntPtr.Zero); shown.Set(); FakeWindow.Pump(); }) { IsBackground = true }.Start();
            shown.WaitOne();
            if (scenario == "noplugin") { Thread.Sleep(20000); return; }
            Thread.Sleep(300);

            Directory.CreateDirectory(Path.Combine(runtime, "results"));
            var main = new MainThread();
            var quit = false;
            var runner = new Runner(FakeTask.All()) { ReadGem = () => 1500, Finished = Save };
            var api = new Api(runner)
            {
                Where = () => ("HomeTop", "game", true),
                SelfCheck = () => new List<object> { Api.Map("name", "主页", "ok", true, "detail", ""), Api.Map("name", "招募页", "ok", scenario != "selfcheck", "detail", "找不到按钮") },
                Quit = () => quit = scenario != "quitstuck",
            };
            var server = new HttpServer(r => main.Run(() => api.Handle(r)));
            server.Start();
            var session = Path.Combine(runtime, "session.json");
            File.WriteAllText(session, Json.Write(Api.Map("port", server.Port, "token", server.Token, "pid", Process.GetCurrentProcess().Id, "version", "0.1.0", "gameVersion", "1.109.1")));
            Log.Info("已启动，版本 0.1.0，游戏版本 1.109.1");

            var life = Stopwatch.StartNew();
            while (!quit && life.Elapsed.TotalMinutes < 3)
            {
                Clock.Advance(0.02);
                main.Pump();
                runner.Tick(Clock.Now);
                Thread.Sleep(5);
            }
            File.Delete(session);
        }

        static void Save(Round round)
        {
            round.DailyMissions = new List<object> { Api.Map("type", "daily", "id", 1, "progress", 1, "goal", 3, "endAt", 0, "status", 2) };
            File.WriteAllText(Path.Combine(runtime, "results", "20260101-" + DateTime.Now.Ticks + ".json"), Json.Write(round.ToJson()));
        }

        /// <summary>第一次返回 true，之后（包括重启后）都是 false。</summary>
        static bool Once()
        {
            var mark = Path.Combine(root, "once");
            if (File.Exists(mark)) return false;
            File.WriteAllText(mark, "");
            return true;
        }

        sealed class FakeTask : DailyTask
        {
            readonly string id, name, desc, detail;
            readonly Outcome outcome;
            readonly bool on;
            readonly int order;

            FakeTask(int order, string id, string name, string desc, Outcome outcome, string detail, bool on = true)
            { this.order = order; this.id = id; this.name = name; this.desc = desc; this.outcome = outcome; this.detail = detail; this.on = on; }

            public FakeTask() { }
            public override string Id => id;
            public override string Name => name;
            public override string Desc => desc;
            public override int Order => order;
            public override bool DefaultOn => on;
            public override bool StartsAtHome => false;
            public override bool StopsRoundOnFailure => id == "enter";

            public static List<DailyTask> All() => new List<DailyTask>
            {
                new FakeTask(10, "enter", "进主页", "从标题进到主页，关掉登录奖励和公告。遇到条款、维护、强制更新会停下等你处理。", Outcome.Done, "已进入主页"),
                new FakeTask(20, "inbox", "受取箱", "领取受取箱里的全部物品。超过持有上限的会留在箱子里。", Outcome.Done, "领取 12 件，剩 0 件"),
                new FakeTask(30, "mission_claim", "领任务奖励", "领取每日、通常、社交任务里已达成的奖励。会超过持有上限的不领。", Outcome.Done, "每日 2 项，通常 1 项"),
                new FakeTask(40, "free_gacha", "免费招募", "只点免费的那一次。", Outcome.Nothing, "今天的免费招募已经用过"),
                new FakeTask(50, "analyze", "解析", "收取完成的解析，再放上新的。", Outcome.Done, "收取 3 个，新放 3 个"),
                new FakeTask(60, "auto_battle", "用掉每日戦術計画書", "用指揮官モード打掉每日票。", Outcome.Locked, "第 3 章通关后开放"),
                new FakeTask(70, "extra", "新加的任务", "启动器还不认识的任务。", Outcome.Done, "好了"),
                new FakeTask(90, "verify", "核对每日任务", "逐条列出没完成的和原因。", Outcome.Done, "每日任务 7 条，领了 3 条。要你自己做：多人任务 5 次，还差 5"),
                new FakeTask(200, "story", "推主线", "给新号解锁功能，很慢。", Outcome.Done, "推了 1 章", false),
            };

            public override IEnumerator Run(TaskContext ctx)
            {
                for (var i = 1; i <= 3; i++)
                {
                    ctx.Step("第 " + i + " 步");
                    yield return scenario == "slow" ? 3f : 0.2f;
                    Runner.ThrowIfStopping();
                }
                if (id == "analyze")
                {
                    if (scenario == "crashloop" || scenario == "crash" && Once()) Process.GetCurrentProcess().Kill();
                    if (scenario == "restart" && Once()) throw TaskEnd.NeedsRestart("网络断开，游戏弹出了报错框");
                    if (scenario == "blocked") throw TaskEnd.Blocked("游戏要你同意服务条款，请自己看过再决定，本程序不会代点");
                    if (scenario == "hang") Thread.Sleep(60000);
                    if (scenario == "dialog" && Once())
                    {
                        var dialog = FakeWindow.Create("#32770", "エラー", window, "接続に失敗しました。");
                        while (!File.Exists(Path.Combine(root, "dismiss"))) { FakeWindow.PumpOnce(); Thread.Sleep(20); }
                        FakeWindow.DestroyWindow(dialog);
                    }
                }
                ctx.Info(detail);
                ctx.Finish(outcome, detail);
            }
        }
    }

    /// <summary>屏幕外、不会抢焦点、不上任务栏的窗口。</summary>
    static class FakeWindow
    {
        delegate IntPtr WndProc(IntPtr window, uint message, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WndClass { public uint Style; public WndProc Proc; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string Menu, Name; }

        [StructLayout(LayoutKind.Sequential)]
        struct Msg { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WndClass c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr window, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out Msg m, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg m);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int how);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr window);

        static readonly WndProc proc = DefWindowProc;

        public static IntPtr Create(string cls, string title, IntPtr owner, string text = null)
        {
            if (cls[0] != '#') { var c = new WndClass { Proc = proc, Name = cls }; RegisterClass(ref c); }
            var window = CreateWindowEx(0x08000000 | 0x80, cls, title, 0x80CA0000, -9000, -9000, 400, 200, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (text != null) CreateWindowEx(0, "Static", text, 0x50000000, 0, 0, 300, 40, window, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            ShowWindow(window, 4);
            return window;
        }

        public static void Pump() { while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m); }
        public static void PumpOnce() { while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1)) DispatchMessage(ref m); }
    }
}
