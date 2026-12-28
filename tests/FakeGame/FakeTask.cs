using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

using static AliceGearAssistant.FakeGame.Program;

namespace AliceGearAssistant.FakeGame
{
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
            new FakeTask(20, "inbox", "收件箱", "领取收件箱里的全部物品。超过持有上限的会留在箱子里。", Outcome.Done, "领取 12 件，剩 0 件"),
            new FakeTask(30, "mission_claim", "领任务奖励", "领取每日、通常、社交任务里已达成的奖励。会超过持有上限的不领。", Outcome.Done, "每日 2 项，通常 1 项"),
            new FakeTask(40, "free_gacha", "免费选拔", "只点免费的那一次。", Outcome.Nothing, "今天的免费选拔已经用过"),
            new FakeTask(50, "analyze", "解析", "收取完成的解析，再放上新的。", Outcome.Done, "收取 3 个，新放 3 个"),
            new FakeTask(60, "auto_battle", "用掉每日戦術計画書", "用指揮官モード打掉每日票。", Outcome.Locked, "第 3 章通关后开放"),
            new FakeTask(70, "extra", "新加的任务", "启动器还不认识的任务。", Outcome.Done, "好了"),
            new FakeTask(90, "verify", "核对每日任务", "逐条列出没完成的和原因。", Outcome.Blocked, "每日任务 7 条，领了 3 条。要你自己做：多人任务 5 次，还差 5"),
            new FakeTask(200, "story", "推主线", "给新号解锁功能，很慢。", Outcome.Done, "推了 1 章", false),
        }.Concat(scenario == "oldplugin" ? new[] { new FakeTask(65, "analyze_loop", "循环解析", "旧插件里还是任务。", Outcome.Done, "补了 3 个") } : new DailyTask[0]).ToList();

        public override IEnumerator Run(TaskContext ctx)
        {
            for (var i = 1; i <= 3; i++)
            {
                ctx.Step("第 " + i + " 步");
                yield return scenario == "slow" ? 3f : 0.2f;
                Runner.ThrowIfStopping();
            }
            if (id == "enter" && scenario == "blocked") throw TaskEnd.Blocked("游戏要你同意服务条款，请自己看过再决定，本程序不会代点");
            if (id == "verify" && (scenario == "restart" || scenario == "crash" || scenario == "dialog" || scenario == "failed"))
            {
                ctx.Finish(Outcome.Done, "每日任务已完成");
                yield break;
            }
            if (id == "inbox" && scenario == "capacity") throw TaskEnd.Blocked("领取 3 件，还有 1 件超过持有上限");
            if (id == "auto_battle" && scenario == "stars") throw TaskEnd.Blocked("已通关，星标未全");
            if (id == "auto_battle" && scenario == "maintenance") throw TaskEnd.Maintenance("活动维护中");
            if (id == "enter" && scenario == "battle") throw TaskEnd.Blocked("正在战斗中，等打完再运行");
            if (id == "enter" && scenario == "room") throw TaskEnd.Blocked("还在联机房间里，请先解散或离开房间");
            if (id == "enter" && scenario == "notentered") throw TaskEnd.Failed("进不了主页");
            if (id == "analyze")
            {
                if (scenario == "account") simulatedError = TaskEnd.Blocked("账号异常（InvalidAccount）");
                if (scenario == "clock") simulatedError = TaskEnd.Blocked("电脑时间不准");
                if (scenario == "disk") simulatedError = TaskEnd.Blocked("磁盘空间不足");
                if ((scenario == "terminal" || scenario == "retryable") && Once())
                {
                    battleLost = true;
                    simulatedError = TaskEnd.NeedsRestart("网络报错");
                }
                if (simulatedError != null) yield return 1f;
                if (scenario == "crashloop" || scenario == "crash" && Once()) Process.GetCurrentProcess().Kill();
                if (scenario == "failed") throw TaskEnd.Failed("模拟单项失败");
                if (scenario == "restartbattle" || scenario == "restart" && Once()) throw TaskEnd.NeedsRestart("网络断开，游戏弹出了报错框");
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
