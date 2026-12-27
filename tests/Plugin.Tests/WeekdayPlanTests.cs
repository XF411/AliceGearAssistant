using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Tests
{
    /// <summary>用真实任务的分票、分批和结算检查，重放两个曜日组，不连接游戏。</summary>
    static class WeekdayPlanTests
    {
        static List<Weekday> Sunday() => new[] { 1, 2 }.SelectMany(group => Enumerable.Range(1, 4)
            .Select(level => new Weekday
            {
                Group = group, Level = level, Id = (uint)(group * 10 + level), Weapon = group,
                Status = 1, CanDelegate = true, OpenNow = true,
            })).ToList();

        public static void Run(Action<string, bool> check)
        {
            PlayerParties Party(params string[] values) => new PlayerParties { Has = new HashSet<string>(values) };
            var parties = new List<PlayerParties> { Party("2/1"), Party("2/2"), Party() };
            var daily = new DailyMission { Type = DailyMission.Kind.Weapon, Args = new[] { "2", "2" }, Left = 3, Goal = 3 };
            var missions = new List<DailyMission> { daily };
            var stages = Sunday();
            List<Weekday> Select(int count, bool regular = false, int current = 0, bool change = true) =>
                WeekdayPlan.Select(stages, count, regular, parties, missions, current, change, 100);
            string Ids(IEnumerable<Weekday> rows) => string.Join(",", rows.Select(s => s.Id));
            var five = Select(5);
            check("周日八关五票：两组高难全选，第五张兼顾火箭筒每日", Ids(five) == "24,14,23,13,22");
            check("分票与入口排列无关", Ids(WeekdayPlan.Select(stages.AsEnumerable().Reverse(), 5, false, parties, missions, 0, true, 100)) == Ids(five));
            check("分批保留同组高难顺序，不抢其他组名额", Ids(WeekdayPlan.Batch(five, 1, 5)) == "14,13"
                && Ids(WeekdayPlan.Batch(five, 2, 5)) == "24,23,22");
            check("仅一票和两票", Ids(Select(1)) == "24" && Ids(Select(2)) == "24,14");
            check("开启补关也必须先按票规划", Ids(Select(5, true)) == Ids(five));
            check("不换队时只用当前队，空队不出击", Ids(Select(5, false, 0, false)) == "14,13,12,11"
                && Select(5, false, 2, false).Count == 0);
            check("没有票且未授权补关不动", Select(0).Count == 0 && Select(-1, true).Count == 0);
            check("无票补关只打一场再查状态", Ids(WeekdayPlan.Batch(Select(0, true), 2, 0)) == "21");
            daily.Args[1] = "1";
            check("每日武器换步枪，第五张给金币", Ids(Select(5)) == "14,24,13,23,12");
            stages = Sunday();
            // 周日实测记录中，能量首次展开是未玩，金币剩余两关是玩过未过。
            // 从同样的武器条件回放五票，先保留当前能量页，执行后再按剩余票重算。
            foreach (var s in stages.Where(s => s.Group == 2)) s.Status = 0;
            var energy = WeekdayPlan.Batch(Select(5), 2, 5);
            check("步枪每日，先下发能量 V-HARD、HARD", Ids(energy) == "24,23"
                && WeekdayPlan.QueueMatches(energy, 5, new uint[] { 24, 23 }, new[] { 1, 1 }));
            foreach (var s in energy) s.Status = 3;
            var gold = WeekdayPlan.Batch(Select(3), 2, 3);
            check("余三票切金币组，三场步枪兼顾每日", Ids(gold) == "14,13,12"
                && WeekdayPlan.QueueMatches(gold, 3, new uint[] { 14, 13, 12 }, new[] { 1, 1, 1 }));
            foreach (var s in gold) s.Status = 3;
            check("关闭普通补关立即停，开启则只补三关", !Select(0).Any() && Ids(Select(0, true)) == "11,21,22");
            stages = Sunday();
            stages[0].Status = stages[1].Status = 3;
            foreach (var s in stages.Skip(4)) s.Status = 0;
            parties[1] = Party();
            check("实测三票残局，缺队留一张", Ids(Select(3)) == "14,13");
            stages[2].Status = stages[3].Status = 3;
            parties[1] = Party("2/2");
            check("补齐火箭筒只剩一票时保留最高难度", Ids(Select(1)) == "24");
            stages = Sunday();
            daily.Args[1] = "2";
            parties.Add(Party("2/1", "2/2"));
            check("强队能兼顾每日，优先于当前队", Weekday.BestParty(parties, missions, 0, 1, true) == 3
                && Weekday.BestParty(parties, missions, 0, 1, false) == 0);
            parties.RemoveAt(3);
            parties[1] = Party();
            check("无火箭筒队不浪费名额，余票不刷主线", Ids(Select(5)) == "14,13,12,11");
            parties[1] = Party("2/2");
            stages = Sunday().Take(4).ToList();
            check("单组够票只用四张，缺票只选最高难度", Ids(Select(5)) == "14,13,12,11" && Ids(Select(1)) == "14");
            stages = Sunday();
            stages[3].Weapon = 0;
            stages[6].Weapon = 3;
            stages[7].OpenNow = false;
            stages[5].Expires = 100;
            stages[1].CanDelegate = false;
            check("武器条件未知、缺队、未开放、过期和不能委托均不分票", Ids(Select(5)) == "13,21,11");
            check("不支持指挥官的已开放关卡仅在无票补关时进入", Select(0, true).Any(x => x.Id == 12)
                && !Select(0, true).Any(x => x.Id == 22 || x.Id == 24));
            check("需先玩、需先通关及未知规则", !WeekdayPlan.TicketAllowed(3, 0) && WeekdayPlan.TicketAllowed(3, 1)
                && !WeekdayPlan.TicketAllowed(2, 1) && !WeekdayPlan.TicketAllowed(0, 0)
                && !WeekdayPlan.TicketAllowed(99, 1) && WeekdayPlan.TicketAllowed(1, 0));
            stages = Sunday();
            stages[3].Weapon = 2;
            check("同组条件不同也分开排队", Ids(WeekdayPlan.Batch(Select(8), 1, 8)) == "14");
            stages = Sunday();
            var before = Sunday();
            stages[7].Status = 3;
            stages[6].Status = 2;
            stages[6].Missing = "（缺 无人倒下并通关）";
            check("连打仅完成前两场就中断", WeekdayPlan.Consistent(before, stages, five)
                && Weekday.Confirmed(WeekdayPlan.Batch(five, 2, 5), new List<uint> { 24, 23 }, 2));
            check("崩溃后按最新记录及剩余三票重算，不重打未满星", Ids(Select(3)) == "14,13,22");
            check("未授权的通关变化导致旧计划失效", !WeekdayPlan.Consistent(before, stages, new List<Weekday>()));
            check("未满星报告含缺口", WeekdayPlan.Summary(2, stages.Skip(4).ToList()).Contains("无人倒下"));
            stages[2].Status = stages[3].Status = stages[5].Status = 3;
            check("五票已耗尽时只补余下 EASY 和 NORMAL", Ids(Select(0, true)) == "21,11,12" && Select(0).Count == 0);
            foreach (var s in stages.Where(s => s.Unfinished)) s.Status = 3;
            check("全部已通关即使有余票也不打", !Select(5).Any() && !Select(0, true).Any());
            check("普通出击只通关没满星，本轮和再次运行都不能报完成", WeekdayPlan.Result(stages, 8, false) == Outcome.Blocked
                && WeekdayPlan.Result(stages, 0, false) == Outcome.Blocked);
            stages[6].Status = 3;
            check("全满星区分本次通关和此前已满，战败不能报成功", WeekdayPlan.Result(stages, 8, false) == Outcome.Done
                && WeekdayPlan.Result(stages, 0, false) == Outcome.Nothing && WeekdayPlan.Result(stages, 1, true) == Outcome.Blocked);
            stages = Sunday();
            stages[4].Status = 0;
            check("重读列表时可由新关变已读，进度不能倒退", WeekdayPlan.Consistent(stages, before, five)
                && !WeekdayPlan.Consistent(before, stages, five));
            stages[4].Status = 1;
            stages[4].Expires = 111;
            check("同名关卡更换到期时间不能接着用旧计划", !WeekdayPlan.Consistent(before, stages, five));
            stages = Sunday();
            foreach (var s in stages.Take(4)) s.Status = 3;
            check("实测旧版残局，金币全过还有一票，能量应改打 V-HARD", Ids(Select(1)) == "24");
            daily.Left = 0;
            stages = Sunday();
            check("已完成每日不抢同难度的票", Ids(Select(5)) == "14,24,13,23,12");
            daily.Left = 3;
            var batch = WeekdayPlan.Batch(five, 1, 5);
            var ids = new uint[] { 14, 13 };
            check("只允许全每日票队列", WeekdayPlan.QueueMatches(batch, 2, ids, new[] { 1, 1 })
                && !WeekdayPlan.QueueMatches(batch, 1, ids, new[] { 1, 1 })
                && !WeekdayPlan.QueueMatches(batch, 2, ids, new[] { 1, 2 })
                && !WeekdayPlan.QueueMatches(batch, 2, ids, new[] { 3, 1 })
                && !WeekdayPlan.QueueMatches(batch, 2, ids.Reverse().ToList(), new[] { 1, 1 }));
            check("重复关卡和多余场次不得通过", !WeekdayPlan.QueueMatches(new List<Weekday> { batch[0], batch[0] }, 2, new uint[] { 14, 14 }, new[] { 1, 1 })
                && !WeekdayPlan.QueueMatches(batch, 5, new uint[] { 14, 13, 12 }, new[] { 1, 1, 1 }));
            check("单次连打不跨组", !WeekdayPlan.QueueMatches(five, 5, five.Select(s => s.Id).ToArray(), Enumerable.Repeat(1, 5).ToArray()));
            stages = Sunday().Take(4).ToList();
            foreach (var s in stages) { s.Group = 3; s.Weapon = 3; }
            check("解析电池关要求双枪，缺队不能拿火箭筒代替", !Select(4).Any() && !Select(0, true).Any());
            parties.Add(Party("2/3", "2/2"));
            check("解析电池关可由双枪和每日火箭筒同队兼顾", Select(4).Count == 4
                && Weekday.BestParty(parties, missions, 0, 3, true) == 3);
            parties.RemoveAt(3);
            var start = new DateTimeOffset(2026, 12, 26, 14, 59, 59, TimeSpan.Zero);
            check("日服零点和15点丢弃旧计划", !DailyWindow.Same(start, start.AddSeconds(1))
                && !DailyWindow.Same(start.AddHours(15), start.AddHours(15).AddSeconds(1))
                && DailyWindow.Same(start.AddSeconds(1), start.AddHours(2)));
            check("每日任务只在零点换，15 点不换", !DailyWindow.SameDay(start, start.AddSeconds(1))
                && DailyWindow.SameDay(start.AddHours(15), start.AddHours(15).AddSeconds(1)));

            // 穷举所有通关组合及 0～5 张余票。模拟结算后程序重启，每次只记住游戏里已经达成的状态。
            var safe = true;
            for (int mask = 0; mask < 256; mask++)
            for (int tickets = 0; tickets <= 5; tickets++)
            {
                stages = Sunday();
                for (int i = 0; i < 8; i++) if ((mask & (1 << i)) != 0) stages[i].Status = 2 + i % 2;
                var open = stages.Where(s => s.Unfinished).ToList();
                var expected = open.OrderByDescending(x => x.Level).Take(tickets).Select(x => x.Level).ToArray();
                var actual = new List<Weekday>();
                var page = 2;
                var left = tickets;
                while (left > 0 && actual.Count < 8)
                {
                    var next = WeekdayPlan.Batch(Select(left), page, left);
                    if (!next.Any()) break;
                    page = next[0].Group;
                    safe &= next.All(s => s.Unfinished && s.Group == page && s.Weapon == next[0].Weapon);
                    actual.AddRange(next);
                    var idsInBatch = next.Select(x => x.Id).ToList();
                    safe &= WeekdayPlan.QueueMatches(next, left, idsInBatch, Enumerable.Repeat(1, next.Count).ToArray());
                    foreach (var s in next) s.Status = 3;
                    left -= next.Count;
                    safe &= Weekday.Confirmed(next, stages.Where(s => !s.Unfinished).Select(s => s.Id).ToList(), next.Count);
                }
                safe &= left >= 0 && actual.Select(x => x.Level).OrderByDescending(x => x).SequenceEqual(expected)
                    && actual.Select(s => s.Id).Distinct().Count() == actual.Count
                    && Select(left, true).Count == open.Count - actual.Count && !Select(left, false).Any();
                var supplemental = new List<Weekday>();
                while (left == 0 && supplemental.Count < 8)
                {
                    var next = WeekdayPlan.Batch(Select(left, true), page, left);
                    if (!next.Any()) break;
                    safe &= next.Count == 1 && next[0].Unfinished;
                    page = next[0].Group;
                    supplemental.Add(next[0]);
                    next[0].Status = 2;
                }
                safe &= actual.Concat(supplemental).Select(s => s.Id).OrderBy(id => id).SequenceEqual(open.Select(s => s.Id).OrderBy(id => id))
                    && !Select(left, true).Any() && (!supplemental.Any() || WeekdayPlan.Result(stages, actual.Count + supplemental.Count, false) == Outcome.Blocked);
            }
            check("1536 种残局的全局难度最优、票数、去重及普通补关", safe);
        }
    }
}
