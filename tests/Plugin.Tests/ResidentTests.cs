using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Tests
{
    /// <summary>常驻功能的开关、让位、保护和检查频率。</summary>
    static class ResidentTests
    {
        static Action<string, bool> check;

        public static void Run(Action<string, bool> report)
        {
            check = report;
            Memo();
            Stocks();
            Switches();
            Loop();
            Assist();
        }

        static void Memo()
        {
            var frame = 1;
            var memo = new OncePerFrame<string, string>(() => frame, k => k + frame);
            check("同一帧只算一次", memo.Get("a") == "a1" && memo.Get("a") == "a1" && memo.Get("b") == "b1" && memo.Loads == 2);
            frame = 2;
            check("换一帧重新算，不拿旧的", memo.Get("a") == "a2" && memo.Loads == 3);
        }

        static void Stocks()
        {
            var s = ShellStock.From(new long[] { 0, 90, 100, 700 }, 3, 100);
            check("空槽：零和已经到点的算空，刚好到点的还不算", s.Empty == 2 && s.Wait == 0 && s.Shells == 3);
            s = ShellStock.From(new long[] { 400, 220 }, 3, 100);
            check("都在充电时给出最早的时间", s.Empty == 0 && s.Wait == 121);
            check("读不到槽或服务器时间就说不知道", ShellStock.From(new long[0], 1, 100).Empty == null && ShellStock.From(null, 1, 100).Empty == null && ShellStock.From(new long[] { 0 }, 1, null).Empty == null);
            check("剩余时间的写法", ShellStock.Left(1) == "1 分钟" && ShellStock.Left(600) == "10 分钟" && ShellStock.Left(3600) == "1 小时" && ShellStock.Left(5400) == "1 小时 30 分钟");
        }

        static void Switches()
        {
            var r = new Resident();
            string State(string name) => (string)((Dictionary<string, object>)r.ToJson()[name])["state"];
            check("默认：静音开，另外两个关", State("analyze") == "off" && State("battle") == "off" && State("mute") == "waiting");
            r.Set(new Dictionary<string, object> { ["analyze"] = true, ["以后才有的"] = 1 });
            check("只改带了的键，不认识的不管", State("analyze") == "waiting" && State("battle") == "off" && State("mute") == "waiting");
            var refused = false;
            try { r.Set(new Dictionary<string, object> { ["analyze"] = false, ["mute"] = 1.0 }); }
            catch (ArgumentException e) { refused = e.Message.Contains("mute"); }
            check("有一个不是布尔就全都不改", refused && State("analyze") == "waiting");
        }

        // ───── 循环解析 ─────

        static void Loop()
        {
            var d = new AnalysisDesk();
            d.Run(10);
            check("解析：关着什么也不做", d.State == "Off" && d.Opened == 0 && d.Looked == 0);
            d.Loop.Turn(true);
            d.Run(3);
            check("解析：有空槽有贝壳就动手", d.State == "Working" && d.Opened == 1 && d.Loop.Detail == "放");
            d.Run(8);
            check("解析：放完关窗，等下一个空槽", d.State == "Waiting" && d.Closed == 1 && d.Loop.Detail.Contains("还有 3 个贝壳") && d.Loop.Detail.Contains("10 分钟"));
            d.Run(300);
            check("解析：等的时候不开窗，也不扫场景", d.Opened == 1 && d.Asked == 1);
            var looked = d.Looked;
            d.Run(60);
            check("解析：两秒看一次，不是每帧", d.Looked - looked >= 28 && d.Looked - looked <= 31);
            d.Stock = new ShellStock { Shells = 3, Empty = 4 };
            d.Run(12);
            check("解析：充好了自己接着放，没有时间上限", d.Opened == 2 && d.Stock.Shells == 0);
            d.Run(5);
            check("解析：没有贝壳是等待，不是出错", d.State == "Waiting" && d.Loop.Detail.Contains("没有贝壳"));

            d = new AnalysisDesk { NotNow = "等你回到主页", Playing = true };
            d.Loop.Turn(true);
            d.Run(5);
            check("解析：玩家在操作就让开，连场景都不看", d.State == "Paused" && d.Asked == 0);
            d.Playing = false;
            d.Run(5);
            check("解析：不在主页就等", d.State == "Waiting" && d.Loop.Detail == "等你回到主页" && d.Opened == 0);
            d.Logged = false;
            d.Run(5);
            check("解析：没登录时说清楚", d.State == "Waiting" && d.Loop.Detail.Contains("进游戏"));
            d.Logged = true;
            d.NotNow = null;
            d.Daily = true;
            d.Run(5);
            check("解析：日常在跑就暂停", d.State == "Paused" && d.Opened == 0 && d.Loop.Detail.Contains("日常"));

            d = new AnalysisDesk();
            d.Loop.Turn(true);
            d.Run(3);
            d.Daily = true;
            d.Run(0.1);
            check("解析：正动手时日常来了，同一帧就让开", d.State == "Paused" && d.Cleaned == 1 && d.Closed == 0);
            d.Daily = false;
            d.Run(3);
            check("解析：日常完了接着做，先收拾上次留下的窗", d.State == "Working" && d.Opened == 2 && d.LeftOpen);

            d = new AnalysisDesk();
            d.Loop.Turn(true);
            d.Run(3);
            d.Pressed = true;
            d.Run(0.1);
            d.Pressed = false;
            check("解析：正动手时玩家点了鼠标，马上让开", d.State == "Paused" && d.Cleaned == 1);
            d.Run(50);
            check("解析：让开以后隔一分钟再来", d.Opened == 1 && d.State == "Paused");
            d.Run(15);
            check("解析：一分钟后接着做", d.Opened == 2 && d.LeftOpen);

            foreach (var empty in new[] { false, true })
                foreach (var pressAgain in new[] { false, true })
                {
                    d = new AnalysisDesk();
                    d.Loop.Turn(true);
                    d.Run(3);
                    // 后台刚收到最后一批放入成功，关窗前一帧玩家按了一次。
                    d.Stock = new ShellStock { Shells = empty ? 0 : 3, Empty = empty ? 1 : 0, Wait = 600 };
                    d.Press();
                    d.Run(30);
                    check("解析：刚让开时仍由玩家控制", d.Window && d.Closed == 0 && d.Opened == 1);
                    if (pressAgain) d.Press();
                    d.Run(50);
                    string what = empty ? "没有贝壳" : "没有空槽";
                    if (pressAgain)
                        check("解析：" + what + "，第二次输入后不再关玩家的窗", d.Window && d.Opened == 1 && d.Closed == 0);
                    else
                        check("解析：" + what + "，只关自己留下的窗，不新开", !d.Window && d.Opened == 1 && d.Closed == 1 && d.State == "Waiting");
                }

            d = new AnalysisDesk();
            d.Loop.Turn(true);
            d.Run(3);
            d.Press();
            d.Run(2);
            d.Press();
            d.Run(600);
            check("解析：让开以后玩家又按过，那扇窗就算他的，不去关", d.Opened == 1 && d.Window && d.State == "Waiting" && d.Loop.Detail == "有窗口开着");
            d.Window = false;
            d.Run(3);
            check("解析：玩家自己关掉以后接着做，不当成有窗要收", d.State == "Working" && d.Opened == 2 && !d.LeftOpen);

            d = new AnalysisDesk();
            d.Loop.Turn(true);
            d.Run(3);
            d.Loop.Turn(false);
            check("解析：正动手时关掉，先放完这一批", d.State == "Working" && !d.Loop.On);
            d.Run(20);
            check("解析：放完就停在关着，窗也关了", d.State == "Off" && d.Closed == 1 && d.Opened == 1);

            d = new AnalysisDesk();
            d.Loop.Turn(true);
            d.Run(3);
            d.Gem = 95;
            d.Run(1);
            check("解析：付费货币变少马上停，要人处理", d.State == "Blocked" && d.Loop.Detail.Contains("付费货币") && d.Closed == 0 && d.Cleaned == 1);
            d.Run(3600);
            check("解析：出了问题不自己反复试", d.Opened == 1);
            d.Loop.Turn(true);
            d.Run(3);
            check("解析：再打开一次就重新来过，之前花的不算", d.State == "Working" && d.Opened == 2);

            d = new AnalysisDesk();
            d.Loop.ReadGem = () => throw new InvalidOperationException("读不到");
            d.Loop.Turn(true);
            d.Run(5);
            check("解析：读不到余额也停", d.State == "Blocked" && d.Loop.Detail.Contains("余额"));

            IEnumerator Forever(TaskContext c) { c.Step("转圈"); while (true) yield return 1f; }
            d = new AnalysisDesk { Body = Forever };
            d.Loop.Turn(true);
            d.Run(AnalyzeLoop.WorkSeconds + 5);
            check("解析：做太久会超时，写明停在哪", d.State == "Blocked" && d.Loop.Detail.Contains("转圈"));

            IEnumerator Broken(TaskContext c) { yield return null; throw TaskEnd.Failed("点了没反应"); }
            d = new AnalysisDesk { Body = Broken };
            d.Loop.Turn(true);
            d.Run(600);
            check("解析：失败就停下写原因", d.State == "Blocked" && d.Loop.Detail.Contains("点了没反应") && d.Opened == 1);

            // 开窗之前就知道在维护
            IEnumerator Closed(TaskContext c) { d.Window = false; yield return null; throw TaskEnd.Maintenance("解析维护中"); }
            d = new AnalysisDesk { Body = Closed };
            d.Loop.Turn(true);
            d.Run(300);
            check("解析：维护时等着，十分钟才再试", d.State == "Waiting" && d.Loop.Detail == "解析维护中" && d.Opened == 1);
            d.Run(320);
            check("解析：十分钟后再试一次", d.Opened == 2);

            d = new AnalysisDesk { Trouble = TaskEnd.NeedsRestart("游戏弹出了网络报错框") };
            d.Loop.Turn(true);
            d.Run(5);
            check("解析：报错框要人处理", d.State == "Blocked" && d.Opened == 0);
            d.Trouble = null;
            d.Run(5);
            check("解析：报错框没了自己接着做", d.State == "Working");
            d.Trouble = TaskEnd.NeedsRestart("断线");
            d.Run(0.1);
            check("解析：动手途中弹了报错框，马上停", d.State == "Blocked" && d.Cleaned == 1);

            IEnumerator Nothing(TaskContext c) { yield return 1f; c.Finish(Outcome.Nothing, "没有空槽"); }
            d = new AnalysisDesk { Body = Nothing };
            d.Loop.Turn(true);
            d.Run(500);
            check("解析：开了窗却没得放，不会反复开窗", d.Opened == 1 && d.State == "Waiting");

            d = new AnalysisDesk { Stock = new ShellStock() };
            d.Body = c => Blind(c);
            IEnumerator Blind(TaskContext c) { yield return 1f; c.Finish(Outcome.Done, "解析了 1 个"); }
            d.Loop.Turn(true);
            d.Run(1700);
            check("解析：读不到槽时隔半小时才开窗看一次", d.Opened == 1);
            d.Stock = new ShellStock { Shells = 3, Empty = 1 };
            d.Run(5);
            check("解析：能读到了就不用再等", d.Opened >= 2);

            d = new AnalysisDesk { Stock = new ShellStock(), Body = c => Blind(c) };
            d.Loop.Turn(true);
            d.Run(0.5);
            d.Press();
            d.Run(65);
            check("解析：读不到槽时被打断，也是一分钟后接着做，不用等半小时", d.Opened == 2 && d.LeftOpen);
            d.Run(1700);
            check("解析：看过一遍才算，之后还是半小时一次", d.Opened == 2 && d.Closed == 1);
        }

        // ───── 战斗辅助 ─────

        /// <summary>编号在 after 之后的日志，“级别 内容”。</summary>
        static List<string> Lines(long after) => ((IEnumerable)Log.Read(after)["lines"]).Cast<Dictionary<string, object>>().Select(l => l["level"] + " " + l["text"]).ToList();

        static void Assist()
        {
            var f = new BattleField { Fight = new object() };
            f.Run(2);
            check("辅助：关着不动手，也不去看", f.State == "Off" && f.Turns == 0 && f.Looks == 0 && f.Hint == null);
            f.Press = true;
            f.Run(0.1);
            check("辅助：Ctrl+F8 打开，正在打的这场马上开始", f.Assist.On && f.State == "Working" && f.Turns == 1 && f.Hint.Contains("已打开"));
            f.Run(4);
            check("辅助：提示写清正在打", f.Turns > 3 && f.Hint.Contains("正在打"));
            var looks = f.Looks;
            f.Run(10);
            check("辅助：状态一秒看五次，不是每帧", f.Looks - looks >= 40 && f.Looks - looks <= 55);

            f.Click = true;
            f.Run(0.02);
            check("辅助：点鼠标当帧就交给玩家", f.State == "Paused" && f.Cleaned > 0 && f.Hint.Contains("交给你"));
            var turns = f.Turns;
            f.Daily = true;
            f.Run(0.02);
            f.Daily = false;
            f.Run(0.42);
            check("辅助：接管后同一战斗短暂切入日常也不抢回", f.Turns == turns && f.State == "Paused" && f.Assist.Detail.Contains("交给你"));
            f.Run(30);
            check("辅助：这一场不再动手", f.Turns == turns && f.Assist.On);
            f.Fight = new object();
            f.Run(0.42);
            check("辅助：接管后的全新实例能开工", f.Turns == turns + 1 && f.State == "Working");
            turns = f.Turns;
            f.Daily = f.Click = true;
            f.Run(0.02);
            f.Daily = false;
            f.Run(0.42);
            check("辅助：点击接手和日常在同一帧，仍然交给玩家", f.Turns == turns && f.State == "Paused" && f.Assist.Detail.Contains("交给你"));
            f.Fight = null;
            f.Run(1);
            check("辅助：战斗结束后等下一场", f.State == "Waiting" && f.Hint == null);
            f.Fight = new object();
            f.Run(1);
            check("辅助：下一场自动开始", f.State == "Working" && f.Turns > turns);

            turns = f.Turns;
            f.Hold = true;
            f.Assist.FailedWindow = () => f.Hold;
            f.Run(0.3);
            check("辅助：弹了窗口 0.3 秒内停手", f.State == "Waiting" && f.Cleaned > 1);
            turns = f.Turns;
            f.Click = true;
            f.Run(3);
            check("辅助：停手时点鼠标不算接手（在关窗口）", f.Turns == turns && f.State == "Waiting");
            f.Gem = 95;
            f.Hold = false;
            f.Run(1);
            check("辅助：窗口关了接着打，玩家自己续关花的不算我们的", f.State == "Working" && f.Turns > turns);
            f.Gem = 90;
            f.Run(0.3);
            check("辅助：动手时付费货币变少就停", f.State == "Blocked" && f.Assist.Detail.Contains("付费货币"));
            turns = f.Turns;
            f.Run(5);
            check("辅助：出问题的这一场不再动手", f.Turns == turns);
            f.Fight = null;
            f.Run(1);
            check("辅助：不在战斗里时提示收起来，状态还写着原因", f.State == "Blocked" && f.Hint == null);
            f.Daily = true;
            f.Run(1);
            f.Daily = false;
            f.Fight = new object();
            f.Run(1);
            check("辅助：余额出过问题，下一场也不自己接着打，写明要关掉再打开", f.State == "Blocked" && f.Turns == turns && f.Hint.Contains("付费货币") && f.Hint.Contains("关掉再打开"));
            f.Assist.Turn(true);
            f.Run(1);
            check("辅助：玩家再打开一次就继续，之前少的不再算", f.State == "Working" && f.Turns > turns);
            f.Assist.ReadGem = () => throw new InvalidOperationException("读不到");
            f.Run(0.3);
            f.Fight = new object();
            f.Run(1);
            check("辅助：读不到余额也一样", f.State == "Blocked" && f.Assist.Detail.Contains("余额"));
            f.Assist.ReadGem = () => f.Gem;
            f.Assist.Turn(false);
            f.Assist.Turn(true);
            f.Run(1);
            check("辅助：关掉再打开就好", f.State == "Working");

            f.Daily = true;
            f.Run(0.02);
            check("辅助：日常来了马上让开", f.State == "Paused" && f.Assist.Detail.Contains("日常"));
            f.Daily = false;
            f.Run(0.1);
            check("辅助：日常完了接着", f.State == "Working");
            f.Press = true;
            f.Run(0.02);
            check("辅助：再按一次关掉", !f.Assist.On && f.State == "Off" && f.Hint.Contains("已关闭"));
            f.Run(4);
            check("辅助：关掉以后提示会消失", f.Hint == null);

            foreach (var held in new[] { false, true })
            {
                f = new BattleField { Fight = new object() };
                f.Assist.Turn(true);
                f.Run(0.3);
                f.Act = held;
                f.Hold = held;
                f.Run(0.3);
                turns = f.Turns;
                f.Gem = 95;
                f.Act = true;
                f.Hold = false;
                f.Run(0.5);
                check("辅助：" + (held ? "普通暂停" : "演出") + "期间余额减少不能改用新余额", f.State == "Blocked"
                    && f.Assist.Detail.Contains("付费货币") && f.Turns == turns);
            }

            f = new BattleField { Fight = new object(), Ok = false };
            f.Assist.Turn(true);
            f.Run(20);
            check("辅助：联机和指挥官模式不动手，一场只问一次", f.Turns == 0 && f.State == "Waiting" && f.Asked == 1 && f.Hint == null);

            f = new BattleField { Fight = new object(), Act = false };
            f.Assist.Turn(true);
            f.Click = true;
            f.Run(5);
            check("辅助：还没轮到操作时不问类型，点鼠标跳演出也不算接手", f.Asked == 0 && f.State == "Waiting");
            f.Act = true;
            f.Run(1);
            check("辅助：能操作了就开始", f.State == "Working");
            f.Assist.Turn(true);
            check("辅助：重复打开不影响正在打的", f.State == "Working");
            f.Trouble = TaskEnd.NeedsRestart("断线");
            f.Run(0.3);
            check("辅助：弹了报错框停手", f.State == "Blocked");

            f = new BattleField { Fight = new object() };
            f.Assist.Turns = _ => throw new InvalidOperationException("坏了");
            f.Assist.Turn(true);
            f.Run(1);
            check("辅助：出错只停这一场，写明原因", f.State == "Blocked" && f.Assist.Detail.Contains("坏了") && f.Hint.Contains("坏了"));
            f.Assist.Turns = f.Turn;
            f.Daily = true;
            f.Run(0.02);
            f.Daily = false;
            f.Run(0.42);
            check("辅助：本场已停手，日常被挡后仍保留原来的原因", f.State == "Blocked" && f.Assist.Detail.Contains("坏了") && f.Turns == 0);
            f.Fight = new object();
            f.Run(1);
            check("辅助：下一场照常", f.State == "Working");

            f = new BattleField { Fight = new object() };
            f.Assist.Supported = () => throw new InvalidOperationException("关卡类型对不上");
            f.Assist.Turn(true);
            var from = (long)Log.Read(0)["next"];
            f.Run(3);
            var told = Lines(from);
            check("辅助：还没动手就出错，日志里也有原因和出错的位置，只记一次", f.State == "Blocked" && told.Count(l => l.StartsWith("warn ") && l.Contains("关卡类型对不上")) == 1 && told.Count(l => l.StartsWith("error ") && l.Contains(nameof(ResidentTests))) == 1 && told.Count == 2);
            f = new BattleField();
            f.Assist.Battle = () => throw new InvalidOperationException("读不到战斗");
            f.Assist.Turn(true);
            from = (long)Log.Read(0)["next"];
            f.Run(3);
            check("辅助：每帧都出错时不刷日志", Lines(from).Count == 2);

            f = new BattleField { Fight = new object() };
            f.Assist.Unavailable = () => "要等本程序更新：战斗操作缺 Battle.IsDemo";
            f.Press = true;
            f.Run(1);
            check("辅助：游戏更新后对不上就不动手", f.State == "Blocked" && f.Assist.Detail.Contains("缺 Battle.IsDemo") && f.Turns == 0);
            check("辅助：用不了时按 Ctrl+F8，说用不了和原因，不说已打开", f.Hint == "战斗辅助用不了：要等本程序更新");
            f.Press = true;
            f.Run(1);
            check("辅助：用不了时再按一次是关掉", !f.Assist.On && f.Hint.Contains("已关闭"));

            f = new BattleField { Fight = new object() };
            f.Assist.Turn(true);
            f.Run(1);
            f.Fight = null;
            f.Run(0.1);
            check("辅助：每场结束记一行耗时", Lines(0).Last().Contains("平均每帧") && Lines(0).Last().Contains("全场景查找"));
            check("手动辅助允许活动和调查", BattleAssist.Allowed(120, false, false) && BattleAssist.Allowed(140, false, false));
            check("手动辅助拒绝联机和指挥官", !BattleAssist.Allowed(230, false, false) && !BattleAssist.Allowed(120, true, false) && !BattleAssist.Allowed(140, false, true));
        }
    }
}
