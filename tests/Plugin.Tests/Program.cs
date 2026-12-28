using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEngine;

namespace AliceGearAssistant.Tests
{
    /// <summary>
    /// 离线测试，不需要开游戏。
    /// 可选参数：--game-types 目录（里面有能直接读取的 Assembly-CSharp.dll），用来核对反射用到的名字还在不在。
    /// </summary>
    static class Program
    {
        static int failed, passed;

        static void Check(string name, bool ok)
        {
            if (ok) { passed++; return; }
            failed++;
            Console.WriteLine("不对：" + name);
        }

        static T Throws<T>(Action act) where T : Exception
        {
            try { act(); }
            catch (T e) { return e; }
            catch (Exception e) { Console.WriteLine("异常类型不对：" + e); }
            return null;
        }

        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            AppDomain.CurrentDomain.UnhandledException += (_, e) => { var x = (Exception)e.ExceptionObject; Console.WriteLine(x.GetType() + ": " + x.Message + "\n" + x.StackTrace); };
            FlowTests();
            JsonTests();
            PointerTests();
            SafetyTests();
            RunnerTests();
            ServerTests();
            DayTests();
            ReflectionTests();
            var i = Array.IndexOf(args, "--game-types");
            if (i >= 0 && i + 1 < args.Length) GameTypeTests(args[i + 1]);
            else Console.WriteLine("没给 --game-types，跳过游戏类名核对");
            // 这些类的静态字段会去找游戏类，所以要排在上面的核对之后
            TaskTests();
            Console.WriteLine($"通过 {passed}，不对 {failed}");
            return failed == 0 ? 0 : 1;
        }

        // ───── 协程 ─────

        static void FlowTests()
        {
            var log = new List<string>();
            IEnumerator Inner(bool fail)
            {
                try { log.Add("里1"); yield return 1f; log.Add("里2"); if (fail) throw new InvalidOperationException("坏"); }
                finally { log.Add("里收尾"); }
            }
            IEnumerator Outer(bool fail)
            {
                try { log.Add("外1"); yield return Inner(fail); log.Add("外2"); yield return null; log.Add("外3"); }
                finally { log.Add("外收尾"); }
            }

            var f = new Flow(Outer(false));
            f.Tick(0);
            Check("嵌套立即开始", string.Join(",", log) == "外1,里1");
            f.Tick(0.9);
            Check("时间没到不走", log.Count == 2);
            f.Tick(1.1);
            Check("里层结束后外层接着走", string.Join(",", log) == "外1,里1,里2,里收尾,外2");
            f.Tick(1.1);
            Check("跑完", f.Done && log.Last() == "外收尾");

            log.Clear();
            f = new Flow(Outer(true));
            f.Tick(0);
            Check("异常传出来", Throws<InvalidOperationException>(() => f.Tick(2)) != null);
            f.Dispose();
            Check("每层都收尾", string.Join(",", log) == "外1,里1,里2,里收尾,外收尾");

            log.Clear();
            f = new Flow(Outer(false));
            f.Tick(0);
            f.Dispose();
            Check("中途放弃也收尾", string.Join(",", log) == "外1,里1,里收尾,外收尾" && f.Done);

            IEnumerator Empty() { yield break; }
            var turns = 0;
            IEnumerator Spin() { while (true) { turns++; yield return Empty(); } }
            f = new Flow(Spin());
            f.Tick(0);
            var once = turns;
            f.Tick(0);
            Check("漏写等待的循环不会卡死，下一帧接着走", once > 0 && turns > once && !f.Done);
        }

        // ───── JSON ─────

        static void JsonTests()
        {
            var text = "{\"a\":[1,-2.5,true,false,null],\"b\":{\"中文\":\"引号\\\"换行\\n斜杠\\\\\"},\"c\":\"\\u4e2d\"}";
            var map = (Dictionary<string, object>)Json.Parse(text);
            Check("数组", ((List<object>)map["a"]).SequenceEqual(new object[] { 1.0, -2.5, true, false, null }));
            Check("转义", (string)((Dictionary<string, object>)map["b"])["中文"] == "引号\"换行\n斜杠\\" && (string)map["c"] == "中");
            Check("写了再读一致", Json.Write(Json.Parse(Json.Write(map))) == Json.Write(map));
            Check("写类型", Json.Write(Api.Map("i", 1, "l", 2L, "u", 3u, "d", 0.25, "s", null, "x", "\u0001")) == "{\"i\":1,\"l\":2,\"u\":3,\"d\":0.25,\"s\":null,\"x\":\"\\u0001\"}");
            foreach (var bad in new[] { "", "{", "{\"a\"}", "[1,]", "tru", "\"abc", "{}x", "\"\\q\"", "01x", new string('[', 100) })
                Check("要报错：" + bad, Throws<FormatException>(() => Json.Parse(bad)) != null);
        }

        // ───── 虚拟指针 ─────

        static void PointerTests()
        {
            var frame = 100;
            VirtualPointer.Frame = () => frame;
            string Now() => $"{(VirtualPointer.Active ? "开" : "关")}{(VirtualPointer.Held ? "按" : "-")}{(VirtualPointer.PressedThisFrame ? "下" : "-")}{(VirtualPointer.ReleasedThisFrame ? "起" : "-")}";
            Check("平时不接管", Now() == "关---");
            VirtualPointer.Off();
            Check("没开时关掉也没事", Now() == "关---");

            VirtualPointer.Move(new Vector2(10, 20));
            Check("当帧不变", Now() == "关---");
            frame++;
            Check("下一帧接管", Now() == "开---" && VirtualPointer.Position == new Vector2(10, 20));
            VirtualPointer.Press();
            Check("按下当帧不变", Now() == "开---");
            frame++;
            Check("按下只有一帧算刚按下", Now() == "开按下-");
            frame++;
            Check("之后是按住", Now() == "开按--");
            VirtualPointer.Move(new Vector2(30, 40));
            Check("移动当帧不变", VirtualPointer.Position == new Vector2(10, 20));
            frame++;
            Check("按住移动不会重复按下", Now() == "开按--" && VirtualPointer.Position == new Vector2(30, 40));
            VirtualPointer.Off();
            frame++;
            Check("关掉前先松开", Now() == "开--起");
            frame++;
            Check("松开只有一帧", Now() == "开---");
            frame++;
            Check("然后交还", Now() == "关---");
            frame += 50;
            VirtualPointer.Move(new Vector2(1, 1));
            frame++;
            Check("能再次使用", Now() == "开---" && VirtualPointer.Position == new Vector2(1, 1));
            VirtualPointer.Press();
            frame++;
            VirtualPointer.Off();
            Check("刚按下就收尾，不能吞掉本帧按下", Now() == "开按下-");
            frame++;
            VirtualPointer.Move(new Vector2(2, 2));
            Check("松开的帧开始下一次移动，仍能读到松开", Now() == "开--起");
            frame++;
            Check("接着移动不重复发松开", Now() == "开---");
            VirtualPointer.Press();
            VirtualPointer.Off();
            frame++;
            Check("当帧内取消尚未生效的按下，不虚发按键", Now() == "开---");
            frame += 10;
        }

        // ───── 保护 ─────

        static void SafetyTests()
        {
            Check("付费确认窗", SafetyRules.IsDangerWindow("Common.CaratPaymentWin.Body", "CaratPaymentWindow(Clone)"));
            Check("商店", SafetyRules.IsDangerWindow("Common.GemShopWin.SubscFullWindow.PlanWin.Body", "x"));
            Check("付费招募", SafetyRules.IsDangerWindow("Pages.Frame.GachaTop.GachaPlayWin.Body", "GachaCaratPlayWindow(Clone)"));
            Check("名单里的每一个都拦", SafetyRules.Windows.All(t => SafetyRules.IsDangerWindow(t, "x")));
            Check("免费招募不拦", !SafetyRules.IsDangerWindow("Pages.Frame.GachaTop.GachaPlayWin.Body", "GachaPlayWindow(Clone)"));
            Check("普通窗不拦", new[] { "Common.InboxWin.Body", "Pages.Frame.HomeTop.AnalyzeWin.AnalyzeReserveWindow", "Pages.Frame.HomeTop.AnalyzeWin.ResultWindow.MultiBody", "Sub.UI.SimpleWindow.SimpleDialog", "" }
                .All(t => !SafetyRules.IsDangerWindow(t, "Window(Clone)")));
            Check("买货币按钮", SafetyRules.IsDangerButton("AddGemBtn") && SafetyRules.IsDangerButton("GemBtn"));
            Check("普通按钮不拦", !SafetyRules.IsDangerButton("TicketBtn") && !SafetyRules.IsDangerButton("GetAllBtn"));
            foreach (var name in new[] { "continueButton_", "openPartButton_", "sellButton_", "fullChargeBtn_" })
                Check("禁点名单里要有 " + name, SafetyRules.ButtonFields.Any(f => f[1] == name));

            var g = new GemGuard();
            Check("第一次读不报", g.Check(100) == null && g.Check(100) == null && g.Check(110) == null);
            Check("减少要报", g.Check(105) != null);
            Check("报过后以新值为准", g.Check(105) == null);
            Check("重新登录不误报", g.Check(null) == null && g.Check(5) == null);
        }

        // ───── 运行器 ─────

        static IEnumerator Good(TaskContext c) { c.Step("做"); yield return null; c.Finish(Outcome.Done, "好"); }
        static IEnumerator Silent(TaskContext c) { yield return null; }
        static IEnumerator Boom(TaskContext c) { c.Step("炸"); yield return null; throw new InvalidOperationException("坏了"); }
        static IEnumerator Locked(TaskContext c) { yield return null; throw TaskEnd.Locked("没开放"); }
        static IEnumerator Endless(TaskContext c) { c.Step("转圈"); while (true) yield return null; }
        static IEnumerator Polite(TaskContext c) { c.Step("等"); while (true) { Runner.ThrowIfStopping(); yield return 0.1f; } }

        static string Play(Runner r, IList<string> ids, Action<int> each = null, Dictionary<string, object> options = null)
        {
            r.Start(ids, options);
            for (var i = 0; r.Busy && i < 5000; i++) { each?.Invoke(i); r.Tick(i * 0.1); }
            Check("一轮能结束", !r.Busy);
            return string.Join(",", r.Round.Results.Select(x => x.Task + ":" + x.Outcome));
        }

        static void RunnerTests()
        {
            var finished = 0;
            var cleaned = 0;
            var saw = "";
            Runner Make(params DailyTask[] extra) => new Runner(new DailyTask[]
            {
                new Fake("good", Good), new Fake("silent", Silent), new Fake("boom", Boom), new Fake("locked", Locked), new Fake("endless", Endless), new Fake("polite", Polite),
                new Fake("opt", c => { saw = c.Option("n", 1) + "/" + c.Option("flag", false) + "/" + c.Option("bad", 7) + "/" + c.Option("none", "x"); return Good(c); }),
            }.Concat(extra)) { Finished = _ => finished++, Cleanup = () => cleaned++ };

            var r = Make();
            Check("结果照实记录", Play(r, new[] { "good", "silent", "boom", "locked", "good" }) == "good:Done,silent:Failed,boom:Failed,locked:Locked,good:Done");
            Check("出错写明停在哪", r.Round.Results[2].Detail.Contains("炸") && r.Round.Results[2].Detail.Contains("坏了"));
            Check("收尾次数", finished == 1 && cleaned == 5 && r.State == "idle" && r.Round.FinishedAt != null);

            Check("超时", Play(Make(), new[] { "endless", "good" }) == "endless:Failed,good:Done");

            r = Make();
            Check("停止", Play(r, new[] { "polite", "good" }, i => { if (i == 5) r.Stop(); }) == "polite:Skipped,good:Skipped");
            Check("停止后能再开始", Play(r, new[] { "good" }) == "good:Done");

            r = Make(new Fake("stuck", Endless2));
            Check("停不下来就强制放弃", Play(r, new[] { "stuck", "good" }, i => { if (i == 5) r.Stop(); }) == "stuck:Skipped,good:Skipped");

            // 收尾：停止、失败、出错、超时都要做，做的时候不再理会停止请求
            var tidied = 0;
            IEnumerator Tidy(TaskContext c) { c.Step("收拾"); yield return 1f; Runner.ThrowIfStopping(); tidied++; c.UndoNote = "，收拾好了"; }
            IEnumerator Bad(TaskContext c) { yield return null; throw TaskEnd.Failed("收拾不了"); }
            Fake Untidy(string id, Func<TaskContext, IEnumerator> body, Func<TaskContext, IEnumerator> undo) => new Fake(id, c => { c.Undo = () => undo(c); return body(c); });
            r = Make(Untidy("room", Polite, Tidy), Untidy("roomboom", Boom, Tidy), Untidy("roomlong", Endless, Tidy), Untidy("roomgood", Good, Tidy), Untidy("roombad", Locked, Bad), Untidy("roomhang", Locked, Endless));
            Check("按要求停止时先收尾再停", Play(r, new[] { "room", "good" }, i => { if (i == 5) r.Stop(); }) == "room:Skipped,good:Skipped" && tidied == 1 && r.Round.Results[0].Detail == "按要求停止，收拾好了");
            Check("出错和超时也收尾，结果不变", Play(r, new[] { "roomboom", "roomlong", "good" }) == "roomboom:Failed,roomlong:Failed,good:Done" && tidied == 3 && r.Round.Results[0].Detail.Contains("坏了"));
            Check("正常做完不收尾", Play(r, new[] { "roomgood" }) == "roomgood:Done" && tidied == 3);
            Check("收尾做不成写在说明里，后面照跑", Play(r, new[] { "roombad", "good" }) == "roombad:Locked,good:Done" && r.Round.Results[0].Detail == "没开放。收尾没做完：收拾不了");
            Check("收尾卡住也会放弃", Play(r, new[] { "roomhang", "good" }) == "roomhang:Locked,good:Done" && r.Round.Results[0].Seconds > 25 && r.Round.Results[0].Seconds < 40);
            long? money = 50;
            r.ReadGem = () => money;
            Check("付费货币减少时不收尾，立刻停", Play(r, new[] { "room", "good" }, i => money = i < 5 ? 50 : 45) == "room:Failed,good:Skipped" && tidied == 3);
            r = Make(Untidy("room", Polite, Tidy));
            TaskEnd error = null;
            r.Trouble = () => error;
            Check("弹了报错框不收尾", Play(r, new[] { "room" }, i => error = i < 5 ? null : TaskEnd.NeedsRestart("断线")) == "room:Blocked" && tidied == 3 && r.Round.Results[0].Restart);
            r = Make(Untidy("roomhang", Locked, Endless));
            r.Trouble = () => error;
            Check("收尾途中弹了报错框，带上重启标记", Play(r, new[] { "roomhang" }, i => error = i < 20 ? null : TaskEnd.NeedsRestart("断线")) == "roomhang:Locked" && r.Round.Results[0].Restart && r.Round.Results[0].Detail.Contains("断线"));

            r = Make(new Fake("home", Good) { Home = true });
            var visits = 0;
            r.GoHome = c => { visits++; return Silent(c); };
            Check("先回主页", Play(r, new[] { "home", "good" }) == "home:Done,good:Done" && visits == 1);
            r.GoHome = c => Locked(c);
            Check("回不了主页就停掉整轮", Play(r, new[] { "home", "good" }) == "home:Locked,good:Skipped");

            r = Make(new Fake("enter", Locked) { Required = true });
            Check("关键任务没成就停掉整轮", Play(r, new[] { "enter", "good" }) == "enter:Locked,good:Skipped");

            r = Make();
            TaskEnd trouble = null;
            r.Trouble = () => trouble;
            Check("弹了报错框马上停，后面的不跑", Play(r, new[] { "good", "endless", "good" }, i => trouble = i < 20 ? null : TaskEnd.NeedsRestart("断线")) == "good:Done,endless:Blocked,good:Skipped");
            Check("全局错误带整轮中断标志", r.Round.Interrupted && (bool)r.Round.ToJson()["interrupted"]);
            Check("报错框的结果带上重启标记", r.Round.Results.Select(x => x.Restart).SequenceEqual(new[] { false, true, false }) && r.Round.Results[1].Detail == "断线" && Json.Write(r.Round.ToJson()).Contains("\"restart\":true"));
            r = Make(new Fake("offline", c => throw TaskEnd.NeedsRestart("卡住了")));
            Check("要重启的任务后面也不跑", Play(r, new[] { "offline", "good" }) == "offline:Blocked,good:Skipped" && r.Round.Results[0].Restart);

            r = Make();
            r.Unavailable = t => t.Id == "good" ? "缺东西" : null;
            Check("自检没过的停用", Play(r, new[] { "good", "locked" }) == "good:Blocked,locked:Locked");
            Check("单项停用不算中断", !r.Round.Interrupted && !(bool)r.Round.ToJson()["interrupted"]);

            r = Make();
            long? gem = null;
            r.ReadGem = () => gem;
            Check("付费货币减少就停", Play(r, new[] { "endless", "good" }, i => gem = i < 3 ? (long?)null : i < 10 ? 50 : 45) == "endless:Failed,good:Skipped");
            Check("余额异常中断整轮", r.Round.Interrupted);
            Check("记下余额", r.Round.GemBefore == 50 && r.Round.GemAfter == 45);
            r.ReadGem = () => throw new InvalidOperationException("读不到");
            Check("读不到余额就停", Play(r, new[] { "endless", "good" }) == "endless:Skipped,good:Skipped" && r.Round.Results[0].Detail.Contains("余额"));
            r.ReadGem = () => gem;
            gem = 10;
            Check("两轮之间玩家自己花的不算，上一轮中断不影响新一轮", Play(r, new[] { "good" }) == "good:Done" && !r.Round.Interrupted);

            r = Make();
            var options = (Dictionary<string, object>)Json.Parse("{\"opt\":{\"n\":5,\"flag\":true,\"bad\":\"abc\"}}");
            Play(r, new[] { "opt" }, null, options);
            Check("选项", saw == "5/True/7/x");
            Check("任务名不对", Throws<ArgumentException>(() => r.Start(new[] { "nope" }, null)) != null && !r.Busy);
            Check("空列表", Throws<ArgumentException>(() => r.Start(new string[0], null)) != null);
            r.Start(new[] { "endless" }, null);
            Check("忙时不能再开始", Throws<InvalidOperationException>(() => r.Start(new[] { "good" }, null)) != null);

            var json = Json.Write(new Round { GemBefore = 1 }.ToJson());
            Check("记录能写成 JSON", json.Contains("\"gem\":{\"before\":1,\"after\":null}"));

            var all = Plugin.AllTasks();
            Check("自带任务", new[] { "enter", "inbox", "mission_claim" }.All(id => all.Any(t => t.Id == id)));
            Check("任务 id 不重复，说明都写了", all.Select(t => t.Id).Distinct().Count() == all.Count && all.All(t => t.Name != "" && t.Desc != ""));
        }

        // ───── 各任务里不碰游戏的判断 ─────

        static DailyMission Mission(DailyMission.Kind kind, long goal, double progress, int status, params string[] args)
        {
            var m = DailyMission.Create(goal, progress, status);
            m.Type = kind;
            m.Args = args;
            return m;
        }

        static void TaskTests()
        {
            var all = Plugin.AllTasks().ToDictionary(t => t.Id);
            var daily = new[] { "enter", "inbox", "mission_claim", "beginner_claim", "free_gacha", "gear_shop_free", "analyze", "auto_battle", "verify" };
            Check("每日任务齐全，按顺序排，默认开", all.Values.Where(t => t.DefaultOn).OrderBy(t => t.Order).Select(t => t.Id).SequenceEqual(daily));
            Check("推主线默认关", all.TryGetValue("story", out var story) && !story.DefaultOn);

            Check("还差几次", new[] { (3L, 0.333), (3L, 0.666), (5L, 0.2), (5L, 0.8), (10L, 0.0), (1L, 0.0) }.Select(x => DailyMission.Create(x.Item1, x.Item2, 0).Left).SequenceEqual(new[] { 2, 1, 4, 1, 10, 1 }));
            Check("达成了就不差", DailyMission.Create(3, 1, 1).Left == 0 && DailyMission.Create(3, 1, 2).Left == 0);
            Check("武器名", Mission(DailyMission.Kind.Weapon, 3, 0, 0, "2", "4").Text == "装备狙击枪通关 3 次" && Mission(DailyMission.Kind.Weapon, 5, 0, 0, "1", "1").Text == "装备双手剑通关 5 次"
                && Mission(DailyMission.Kind.Weapon, 5, 0, 0, "9").Text.Contains("指定武器"));

            var special = Mission(DailyMission.Kind.Event, 1, 0, 0);
            special.Original = "見本";
            Check("活动任务带上游戏里的说明，不然几条分不清", special.Text == "活动任务 見本" && Mission(DailyMission.Kind.Event, 1, 0, 0).Text == "活动任务");

            special.Original = "「見本」 阅读第1话";
            Check("活动说明中有标题时不重复加引号", special.Text == "活动任务 「見本」 阅读第1话");
            var rifle = Mission(DailyMission.Kind.Weapon, 3, 0, 0, "2", "1");
            var hammer = Mission(DailyMission.Kind.Weapon, 3, 0, 0, "1", "2");
            var multi = Mission(DailyMission.Kind.Multi, 5, 0, 0);
            PlayerParties Party(params string[] has) => new PlayerParties { Has = new HashSet<string>(has) };
            var parties = new[] { Party("1/1", "2/2"), Party("1/2"), Party("1/2", "2/1"), Party() };
            int Best(int now, params DailyMission[] m) => PlayerParties.Best(parties, m.ToList(), now);
            Check("编队：选能做最多的", Best(0, rifle, hammer, multi) == 2 && Best(0, hammer) == 1);
            Check("编队：一样多就不换", Best(2, hammer) == 2 && Best(0) == 0 && Best(1, multi) == 1);
            Check("编队：现在的是空队就换", Best(3) == 0);

            Check("单人联机默认关，循环解析不再是日常任务", !all["private_multi"].DefaultOn && !all.ContainsKey("analyze_loop"));
            // 启动器没连过插件时先显示自己存的一份，名字、说明和默认勾选要和这里一样
            var shown = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Source("../../src/Launcher/Core/Plan.cs")), "new TaskInfo { Id = \"(.*?)\", Name = \"(.*?)\", Desc = \"(.*?)\"(, DefaultOn = false)? }")
                .Cast<System.Text.RegularExpressions.Match>().Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, !m.Groups[4].Success)).ToList();
            Check("启动器先显示的任务列表和插件一致：" + string.Join("、", shown.Except(all.Values.Select(t => (t.Id, t.Name, t.Desc, t.DefaultOn))).Select(t => t.Item1)),
                new HashSet<(string, string, string, bool)>(all.Values.Select(t => (t.Id, t.Name, t.Desc, t.DefaultOn))).SetEquals(shown));
            bool Readable(int goal, int left, int status) => PrivateMultiTask.Readable(new DailyMission { Goal = goal, Left = left, Status = status });
            Check("联机进度读得懂才打", Readable(5, 2, 0) && Readable(5, 5, 0) && Readable(5, 0, 1) && Readable(5, 0, 2));
            Check("条件变了、没读到、状态和次数矛盾都不打", !Readable(3, 2, 0) && !Readable(5, 0, 0) && !Readable(5, 2, 1) && !Readable(5, 6, 0) && !PrivateMultiTask.Readable(null));
            MultiPlanTests.Run(Check);
            GestureTests.Run(Check);
            RoomStopTests.Run(Check);
            ResidentTests.Run(Check);
            Check("确认仅 ID 单人房主", PrivateMultiTask.Safe(2, false, false, true, 1));
            Check("公开和好友房间都不打", !PrivateMultiTask.Safe(0, false, false, true, 1)
                && !PrivateMultiTask.Safe(1, false, false, true, 1) && !PrivateMultiTask.Safe(2, true, false, true, 1)
                && !PrivateMultiTask.Safe(2, false, true, true, 1));
            Check("不是房主或人数异常就停止", !PrivateMultiTask.Safe(2, false, false, false, 1)
                && !PrivateMultiTask.Safe(2, false, false, true, 0) && !PrivateMultiTask.Safe(2, false, false, true, 2));
            var legacy = new AutoBattleTask();
            var legacyCtx = new TaskContext(legacy, new Round(), new Dictionary<string, object> { ["stage"] = "1-1" });
            var refused = Throws<TaskEnd>(() => legacy.Run(legacyCtx).MoveNext());
            Check("旧版指定主线参数在访问游戏前即停止", refused?.Outcome == Outcome.Blocked && refused.Message.Contains("stage"));
            Check("免费确认按运行中的本地化模板逐字核对", FreeGachaTask.MatchesConfirmation("「{0}」免费招募？", "甲", "「甲」免费招募？")
                && FreeGachaTask.MatchesConfirmation("無料で{0}をスカウト", "甲", "無料で甲をスカウト")
                && FreeGachaTask.MatchesConfirmation("现在免费招募【{0}】", "甲", "现在免费招募【甲】"));
            Check("新旧选拔用语都由当次模板核实", FreeGachaTask.MatchesConfirmation("免费选拔【{0}】", "甲", "免费选拔【甲】")
                && FreeGachaTask.MatchesConfirmation("免費招募【{0}】", "甲", "免費招募【甲】")
                && !FreeGachaTask.MatchesConfirmation("免费选拔【{0}】", "甲", "招募中")
                && !FreeGachaTask.MatchesConfirmation("免费选拔【{0}】", "甲", "免费招募【甲】"));
            Check("翻译缺参数、文案不符、格式损坏都不得确认", !FreeGachaTask.MatchesConfirmation("免费", "甲", "免费")
                && !FreeGachaTask.MatchesConfirmation("{0}免费", "甲", "甲付费") && !FreeGachaTask.MatchesConfirmation("{0}免费", "甲", "乙免费")
                && !FreeGachaTask.MatchesConfirmation("{1}", "甲", "甲") && !FreeGachaTask.MatchesConfirmation("", "甲", ""));
            WeekdayPlanTests.Run(Check);
            Check("关卡武器优先于每日武器", Weekday.BestParty(parties, new List<DailyMission> { rifle }, 2, 2, true) == 0);
            Check("关掉换队或无匹配不能误出击", Weekday.BestParty(parties, new List<DailyMission>(), 2, 2, false) == -1
                && Weekday.BestParty(parties, new List<DailyMission>(), 2, 3, true) == -1);
            Check("普通出击仅限目标活动、普通难度且未通关", WeekdayBattle.Matches(120, 0, 1, 8, 8)
                && !WeekdayBattle.Matches(110, 0, 1, 8, 8) && !WeekdayBattle.Matches(120, 1, 1, 8, 8)
                && !WeekdayBattle.Matches(120, 0, 2, 8, 8) && !WeekdayBattle.Matches(120, 0, 0, 9, 8));
            var queued = new List<Weekday> { new Weekday { Id = 5 }, new Weekday { Id = 7 } };
            Check("连打中断只在已通关和消耗一致时续排", Weekday.Confirmed(queued, new List<uint> { 5 }, 1)
                && !Weekday.Confirmed(queued, new List<uint> { 7 }, 1) && !Weekday.Confirmed(queued, new List<uint> { 5 }, 0)
                && !Weekday.Confirmed(queued, new List<uint> { 5 }, 2) && !Weekday.Confirmed(queued, new List<uint> { 5, 7 }, 1));
            var grouped = new object[] { 1, 10, 11, 12, 13, 50 };
            Check("选拔点转券时对照两个余额", ScoutBalance.Compare(new ScoutBalance { Points = 99, Tickets = 1 }, new ScoutBalance { Points = 3, Tickets = 2 })
                == "选拔点 99 → 3，选拔券 1 → 2" && ScoutBalance.Compare(null, null).Contains("待核对"));
            Check("解析同星成组", AnalyzeTask.Pick(grouped, x => (int)x, 4, false, x => (int)x / 10)
                .SequenceEqual(new object[] { 10, 11, 12, 13 }));
            var shells = new object[] { 60f, 5f, 300f, 15f, 5f };
            Check("贝壳：先挑充电快的", AnalyzeTask.Pick(shells, s => (float)s, 3, false).SequenceEqual(new object[] { 5f, 5f, 15f }));
            Check("贝壳：最后挑充电久的", AnalyzeTask.Pick(shells, s => (float)s, 2, true).SequenceEqual(new object[] { 300f, 60f }));

            var round = new Round();
            round.Results.Add(new TaskResult { Task = "auto_battle", Outcome = Outcome.Nothing, Detail = "没有每日戦術計画書" });
            var got = Mission(DailyMission.Kind.Analyze, 4, 1, 2);
            var (outcome, detail) = VerifyTask.Summary(new List<DailyMission> { got, multi }, round);
            Check("核对：联机奖励没领不可算完成", outcome == Outcome.Blocked && detail.Contains("2 条，领了 1 条") && detail.Contains("多人任务 5 次") && detail.Contains("要你自己做"));
            (outcome, detail) = VerifyTask.Summary(new List<DailyMission> { got, rifle, multi }, round);
            Check("核对：该做的没做完不算完成，写明原因", outcome == Outcome.Blocked && detail.Contains("步枪") && detail.Contains("还差 3") && detail.Contains("没有每日戦術計画書"));
            round.Results.Add(new TaskResult { Task = "auto_battle", Outcome = Outcome.Locked, Detail = "要继续推主线" });
            (outcome, detail) = VerifyTask.Summary(new List<DailyMission> { got, rifle }, round);
            Check("核对：未解锁时明确仍有缺口", outcome == Outcome.Blocked && detail.Contains("步枪") && detail.Contains("要继续推主线"));
            (outcome, detail) = VerifyTask.Summary(new List<DailyMission> { Mission(DailyMission.Kind.Enhance, 1, 1, 1) }, round);
            Check("核对：达成没领也不算完成", outcome == Outcome.Blocked && detail.Contains("没领到"));
        }

        /// <summary>仓库里的一个文件，按相对这个测试目录的位置找。</summary>
        static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here), relative);

        static IEnumerator Endless2(TaskContext c) { while (true) yield return 1f; }

        // ───── 本机接口 ─────

        static HttpServer server;

        static (int status, string body) Http(string method, string path, string body = null, string token = null, Action<HttpWebRequest> tweak = null)
        {
            var q = (HttpWebRequest)WebRequest.Create($"http://127.0.0.1:{server.Port}{path}");
            q.Method = method;
            q.Proxy = null;
            q.ServicePoint.Expect100Continue = false;
            if (token != "") q.Headers["X-Token"] = token ?? server.Token;
            tweak?.Invoke(q);
            if (method == "POST")
            {
                var data = Encoding.UTF8.GetBytes(body ?? "");
                q.ContentLength = data.Length;
                using (var s = q.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            HttpWebResponse p;
            try { p = (HttpWebResponse)q.GetResponse(); }
            catch (WebException e) when (e.Response != null) { p = (HttpWebResponse)e.Response; }
            using (p) using (var r = new StreamReader(p.GetResponseStream(), Encoding.UTF8)) return ((int)p.StatusCode, r.ReadToEnd());
        }

        static void ServerTests()
        {
            var main = new MainThread();
            var runner = new Runner(new DailyTask[] { new Fake("good", Good), new Fake("polite", Polite) });
            var quit = 0;
            var api = new Api(runner) { Where = () => ("页面", "game", true), Quit = () => quit++ };
            server = new HttpServer(q => main.Run(() => api.Handle(q), 1500));
            server.Start();
            var pumping = true;
            var paused = false;
            var time = 0.0;
            var loop = new Thread(() => { while (pumping) { if (!paused) { main.Pump(); runner.Tick(time += 0.01); } Thread.Sleep(5); } });
            loop.Start();

            Check("没令牌", Http("GET", "/status", token: "").status == 401);
            Check("错令牌", Http("GET", "/status", token: "abc").status == 401);
            Check("网页请求", Http("GET", "/status", tweak: q => q.Headers["Origin"] = "http://example.com").status == 403);
            Check("别的 Host", Http("GET", "/status", tweak: q => q.Host = "example.com:" + server.Port).status == 403);
            Check("没有的接口", Http("GET", "/nope").status == 404 && Http("POST", "/status").status == 404);

            var status = (Dictionary<string, object>)Json.Parse(Http("GET", "/status").body);
            Check("状态字段", new[] { "state", "page", "scene", "loggedIn", "current", "queue", "results", "selfCheck", "resident" }.All(status.ContainsKey));
            Check("空闲状态", (string)status["state"] == "idle" && status["current"] == null && (string)status["page"] == "页面" && (bool)status["loggedIn"]);
            Check("任务列表", ((List<object>)Json.Parse(Http("GET", "/tasks").body)).Count == 2);

            string Resident(Dictionary<string, object> all) => string.Join(",", new[] { "analyze", "battle", "mute" }.Select(k => { var x = (Dictionary<string, object>)all[k]; return x["on"] + ":" + x["state"] + ":" + (x["detail"] is string s && s != ""); }));
            Check("常驻状态", Resident((Dictionary<string, object>)status["resident"]) == "False:off:True,False:off:True,True:waiting:True");
            var changed = Http("POST", "/resident", "{\"analyze\":true,\"mute\":false}");
            Check("改常驻开关，返回同样的内容", changed.status == 200 && Resident((Dictionary<string, object>)Json.Parse(changed.body)) == "True:waiting:True,False:off:True,False:off:True");
            Check("空对象什么也不改", Resident((Dictionary<string, object>)Json.Parse(Http("POST", "/resident", "{}").body)) == "True:waiting:True,False:off:True,False:off:True");
            foreach (var bad in new[] { "", "x", "[]", "true", "{\"battle\":1}", "{\"battle\":null}", "{\"analyze\":false,\"battle\":\"true\"}" })
                Check("常驻开关内容不对：" + bad, Http("POST", "/resident", bad).status == 400);
            Check("内容不对时一个也没改", Resident((Dictionary<string, object>)((Dictionary<string, object>)Json.Parse(Http("GET", "/status").body))["resident"]) == "True:waiting:True,False:off:True,False:off:True");

            Check("请求内容不对", Http("POST", "/run", "{}").status == 400 && Http("POST", "/run", "x").status == 400 && Http("POST", "/run", "{\"tasks\":[1]}").status == 400);
            Check("没有的任务", Http("POST", "/run", "{\"tasks\":[\"nope\"]}").status == 400);
            Check("开始", Http("POST", "/run", "{\"tasks\":[\"polite\",\"good\"],\"options\":{}}").status == 200);
            Thread.Sleep(100);
            status = (Dictionary<string, object>)Json.Parse(Http("GET", "/status").body);
            var current = status["current"] as Dictionary<string, object>;
            Check("运行状态", (string)status["state"] == "running" && (string)current?["task"] == "polite" && (string)current["step"] == "等" && ((List<object>)status["queue"]).Count == 1);
            Check("忙时开始", Http("POST", "/run", "{\"tasks\":[\"good\"]}").status == 409);
            Check("忙时也能改常驻开关", Http("POST", "/resident", "{\"battle\":true}").status == 200);
            Check("忙时退出", Http("POST", "/quit").status == 409 && quit == 0);
            Check("停止", Http("POST", "/stop").status == 200);
            Thread.Sleep(300);
            status = (Dictionary<string, object>)Json.Parse(Http("GET", "/status").body);
            Check("停下来了", (string)status["state"] == "idle" && ((List<object>)status["results"]).Count == 2);
            Check("空闲时退出", Http("POST", "/quit").status == 200 && quit == 1);
            var flags = new HashSet<string>();
            var gate = new QuitGate(() => flags.Contains("busy"), () => !flags.Contains("unknown"),
                () => flags.Contains("error") ? throw new InvalidOperationException("读不到战斗") : flags.Contains("battle"),
                () => flags.Contains("room") ? "Pages.BattleRoom.Wait" : "Home", () => flags.Contains("terminal"));
            api.Quit = () => gate.Request(1);
            foreach (var reason in new[] { "battle", "room", "busy", "unknown", "error" })
            {
                flags.Add(reason);
                Check("请求时不安全就拒绝退出 " + reason, Http("POST", "/quit").status == 409);
                flags.Clear();
                Check("拒绝后不保留退出请求 " + reason, !gate.Tick(2));
                Check("安全时受理退出请求 " + reason, Http("POST", "/quit").status == 200 && !gate.Tick(1.49));
                flags.Add(reason);
                Check("退出前重新检查 " + reason, !gate.Tick(1.5));
                flags.Clear();
                Check("后来恢复安全不补退 " + reason, !gate.Tick(2));
            }
            Check("安全退出一次", Http("POST", "/quit").status == 200 && !gate.Tick(1.49) && gate.Tick(1.5) && !gate.Tick(2));

            flags.Add("terminal");
            flags.Add("battle");
            Check("只能回标题时收到重启请求", Http("POST", "/quit").status == 200);
            flags.Remove("terminal");
            Check("退出前报错已消失，重新保护战斗", !gate.Tick(1.5) && !gate.Tick(2));
            flags.Add("terminal");
            flags.Add("busy");
            Check("正在跑任务时不可绕过保护", Http("POST", "/quit").status == 409);
            flags.Remove("busy");
            Check("只能回标题时允许重启", Http("POST", "/quit").status == 200 && gate.Tick(1.5));
            flags.Clear();

            var log = (Dictionary<string, object>)Json.Parse(Http("GET", "/log?after=0").body);
            var next = (double)log["next"];
            Check("日志", ((List<object>)log["lines"]).Count > 0 && next > 0);
            Check("只取新的", ((List<object>)((Dictionary<string, object>)Json.Parse(Http("GET", "/log?after=" + next).body))["lines"]).Count == 0);
            Check("太大的请求", Http("POST", "/run", new string('x', 70000)).status == 413);

            paused = true;
            Thread.Sleep(50);
            Check("主线程卡住", Http("POST", "/run", "{\"tasks\":[\"good\"]}").status == 503);
            paused = false;
            Thread.Sleep(100);
            Check("超时的请求不会补做", ((Dictionary<string, object>)Json.Parse(Http("GET", "/status").body))["results"] is List<object> l && l.Count == 2);

            pumping = false;
            loop.Join();
            server.Stop();
        }

        static void ReflectionTests()
        {
            GameAssembly.Assembly = typeof(Program).Assembly;
            var g = new ApiGroup("样例");
            var t = g.Type("AliceGearAssistant.Tests.Sample");
            var hidden = t.Member("hidden");
            Check("基类私有字段、属性、静态、方法", hidden.Get<int>(new Sample()) == 7 && t.Member("Text").Get<string>(new Sample()) == "字"
                && t.Member("Count").Get<int>() == 3 && t.Method("Is", typeof(string)).Call<bool>(new Sample(), "字") && g.Ok);
            Check("对象没了取引用得到 null", t.Member("Text").Get<string>(null) == null);
            Check("对象没了取数字要报错", Throws<TaskEnd>(() => hidden.Get<int>(null))?.Outcome == Outcome.Failed);
            var lost = t.Member("nope");
            g.Type("Nope.Nope").Member("x");
            Check("缺的都列出来", !g.Ok && g.Missing == "AliceGearAssistant.Tests.Sample.nope、Nope.Nope");
            Check("用到缺的成员算要人处理", Throws<TaskEnd>(() => lost.Get(new Sample()))?.Outcome == Outcome.Blocked);
        }

        static void DayTests()
        {
            var jst = TimeSpan.FromHours(9);
            Check("15 点前算前一天", GameState.BusinessDay(new DateTimeOffset(2026, 1, 2, 14, 59, 59, jst)) == new DateTime(2026, 1, 1));
            Check("15 点起算当天", GameState.BusinessDay(new DateTimeOffset(2026, 1, 2, 15, 0, 0, jst)) == new DateTime(2026, 1, 2));
            Check("别的时区", GameState.BusinessDay(new DateTimeOffset(2026, 1, 2, 14, 0, 0, TimeSpan.FromHours(8))) == new DateTime(2026, 1, 2));
        }

        // ───── 游戏类名 ─────

        static void GameTypeTests(string dir)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
            {
                var path = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            GameAssembly.Assembly = Assembly.LoadFrom(Path.Combine(dir, "Assembly-CSharp.dll"));
            foreach (var g in ApiGroup.All()) Check($"{g.Name} 缺 {g.Missing}", g.Ok);
            foreach (var name in InputPatch.Required.Concat(InputPatch.Optional))
            {
                var type = GameAssembly.Find(name);
                var methods = type == null ? new List<MethodBase>() : InputPatch.MethodsReadingMouse(type).ToList();
                Check("找不到读鼠标的 " + name, methods.Count > 0);
                // 真正打补丁要在游戏的 Mono 里才行，这里只验证指令换干净了
                foreach (var m in methods)
                    Check("没换干净 " + name + "." + m.Name, InputPatch.Replace(HarmonyLib.PatchProcessor.GetOriginalInstructions(m)).All(c => InputPatch.Stand(c.operand) == null));
            }
            Check("找不到抢前台的函数", StayInBackground.Target() != null);
            // 代码里按数字或名字判断的枚举，游戏更新后意思变了要能发现
            foreach (var (type, name, value) in new[]
            {
                ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "WeaponUsed", 10), ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "Analyzed", 30),
                ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "ArmamentEnhanced", 40), ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "MultiPlayed", 50),
                ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "ActressCleared", 60), ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "BirthdayCleared1", 70),
                ("Common.MissionWin.OfbHolder.ElemInfo+DailyCategory", "BirthdayCleared2", 71), ("BattleUI.Fx.BattleFxCtrl+FxType", "Failed", 11),
                ("Common.MissionWin.OfbHolder.ElemInfo+WeaponCategory", "Short", 1), ("Common.MissionWin.OfbHolder.ElemInfo+WeaponCategory", "Long", 2),
                ("Common.MissionWin.OfbHolder.ElemInfo+WeaponType", "Hammer", 2), ("Common.MissionWin.OfbHolder.ElemInfo+WeaponType", "Sniper", 4),
                ("Common.BeginnerWin.MissionTab+MissionRewardStatus", "Achive", 1), ("Common.MissionWin.MissionTab+MissionRewardStatus", "Achive", 1),
                ("Common.MissionWin.MissionTab+MissionRewardStatus", "Recieved", 2), ("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Holder.ElemInfo+PlayStatus", "Clear", 2),
                ("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Holder.ElemInfo+PlayStatus", "Complete", 3), ("Auto_Battle_TicketTableAccessor+TicketType", "Daily", 1),
                ("Auto_Battle_TicketTableAccessor+TicketType", "LimitedTime", 2), ("Auto_Battle_TicketTableAccessor+TicketType", "Constant", 3),
                ("AutoBattle.QuestStatus", "Invalid", 0), ("AutoBattle.QuestStatus", "Always", 1),
                ("AutoBattle.QuestStatus", "NeedClear", 2), ("AutoBattle.QuestStatus", "NeedPlay", 3),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+SectionType", "Battle", 0),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+PlayStatus", "New", 0),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+PlayStatus", "Played", 1),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+PlayStatus", "Clear", 2),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+PlayStatus", "Complete", 3),
                ("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo+PlayStatus", "PriorNotice", 4),
                ("Pages.Frame.QuestTop.SubPages.StoryTop.Holder.ElemInfo+PlayStatus", "Clear", 2), ("Pages.Frame.QuestTop.SubPages.FestaChapList.Holder.ElemInfoBase+PlayStatus", "Clear", 2),
                ("Pages.Frame.QuestTop.SubPages.StorySecList.Holder.ElemInfo+PlayStatus", "Clear", 2), ("Pages.Frame.QuestTop.SubPages.StorySecList.Holder.ElemInfo+PlayStatus", "Complete", 3),
                ("Pages.Frame.QuestTop.SubPages.StorySecList.Holder.ElemInfo+SectionType", "Battle", 0), ("Pages.Frame.QuestTop.SubPages.StorySecList.Holder.ElemInfo+SectionType", "Scenario", 1),
                ("Pages.Frame.QuestTop.Difficulty", "Normal", 0), ("UserData.PlayerParty+Mode", "Normal", 0), ("Sub.UI.FastScrollHolder.HolderBase+ScrollDirectionType", "Vertical", 1),
                ("Pages.Frame.GachaTop.GachaManager+GachaInfo+Mode", "Select", 8), ("Pages.Frame.GachaTop.GachaManager+GachaInfo+Mode", "Retry", 5), ("Pages.Frame.GachaTop.GachaManager+GachaInfo+Mode", "Tutorial", 4),
            })
            {
                var e = GameAssembly.Find(type);
                Check($"枚举变了 {type}.{name}", e != null && Enum.IsDefined(e, name) && Convert.ToInt32(Enum.Parse(e, name)) == value);
            }
            var modes = GameAssembly.Find("Common.Suppression+Mode");
            foreach (var name in new[] { "Gacha", "GearShop", "Analyze", "BeginnerMission", "Quest", "Party" }) Check("没有这个维护开关 " + name, Enum.IsDefined(modes, name));
            foreach (var f in SafetyRules.ButtonFields)
                Check("找不到禁点按钮 " + f[0] + "." + f[1], GameType.HasMember(GameAssembly.Find(f[0]), f[1]));
        }
    }
}
