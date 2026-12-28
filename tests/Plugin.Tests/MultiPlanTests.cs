using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Tests
{
    /// <summary>单人联机选关、降档、连打次数和核对。</summary>
    static class MultiPlanTests
    {
        static readonly int[] week = { 10, 20, 40, 55 }, weekend = { 55, 55, 40, 20, 10 };

        /// <summary>
        /// 照任务里的顺序走一遍。levels 是当天的关卡，wins 说每一档打不打得赢，countLoss 是输的算不算次数，stuck 是服务器一直不记数。
        /// 返回每把打的等级，换房间的地方记 0。
        /// </summary>
        static (List<int> fights, MultiPlan plan, int left) Play(int left, int[] levels, Func<int, bool> wins, bool countLoss = true, bool stuck = false)
        {
            var plan = new MultiPlan(left);
            var log = new List<int>();
            for (var guard = 0; guard < 100; guard++)
            {
                var counted = 0;
                while (plan.More)
                {
                    if (!plan.Pick(levels)) return (log, plan, left);
                    log.Add(0);
                    bool again;
                    do
                    {
                        var won = wins(plan.Level);
                        log.Add(plan.Level);
                        if ((won || countLoss) && !stuck) counted++;
                        again = plan.Record(won);
                    } while (again);
                }
                left -= counted;
                if (plan.Verify(left) || plan.Stop != null) return (log, plan, left);
            }
            throw new InvalidOperationException("停不下来");
        }

        static string Join(List<int> fights) => string.Join(",", fights);

        public static void Run(Action<string, bool> check)
        {
            var (fights, plan, left) = Play(5, week, _ => true);
            check("联机：最高档同一间房连打五把", Join(fights) == "0,55,55,55,55,55" && left == 0 && plan.Fought == 5 && plan.Lost == 0);
            (fights, _, left) = Play(2, week, _ => true);
            check("联机：只补差的次数", Join(fights) == "0,55,55" && left == 0);

            (fights, plan, left) = Play(5, week, l => l <= 20);
            check("联机：输一把降一档，换房间，赢了就不再往上试", Join(fights) == "0,55,0,40,0,20,20,20" && left == 0 && plan.Lost == 2);
            (fights, _, _) = Play(5, weekend, l => l < 55);
            check("联机：周末两个最高档一样高，输一把就两个都不打", Join(fights) == "0,55,0,40,40,40,40");
            (fights, plan, left) = Play(5, week, l => l <= 20, countLoss: false);
            check("联机：输的不算次数，核对后按剩下的再打", Join(fights) == "0,55,0,40,0,20,20,20,0,20,20" && left == 0 && plan.Fought == 7);

            (fights, plan, left) = Play(5, week, _ => false);
            check("联机：一直输也打满五把，最低档输了留在原房间接着打", Join(fights) == "0,55,0,40,0,20,0,10,10" && plan.Stop == null && left == 0 && plan.Lost == 5);
            (fights, plan, left) = Play(4, week, _ => false);
            check("联机：只差 4 次时四档各输一把就够了", left == 0 && Join(fights) == "0,55,0,40,0,20,0,10");
            (fights, plan, left) = Play(5, new[] { 10 }, _ => false);
            check("联机：只有一档时输了接着打", Join(fights) == "0,10,10,10,10,10" && left == 0 && plan.Stop == null);
            (fights, plan, left) = Play(5, week, _ => false, countLoss: false);
            check("联机：一路输到最低档又都不计数，五把就停", Join(fights) == "0,55,0,40,0,20,0,10,10" && left == 5
                && plan.Stop.Contains("没有计入次数") && plan.Stop.Contains("最低难度") && !plan.More);
            (fights, plan, left) = Play(4, week, _ => false, countLoss: false);
            check("联机：最低档只试过一把但整批全输没涨，不再多打", Join(fights) == "0,55,0,40,0,20,0,10" && left == 4
                && plan.Stop.Contains("最低难度") && !plan.More);
            (fights, plan, left) = Play(2, new[] { 10 }, _ => false, countLoss: false);
            check("联机：仅有一档，没计数只打一批", Join(fights) == "0,10,10" && left == 2 && plan.Stop.Contains("最低难度"));

            (fights, plan, left) = Play(5, week, _ => true, stuck: true);
            check("联机：赢了次数却一点没涨就停", fights.Count(f => f > 0) == 5 && left == 5 && plan.Stop.Contains("一点没增加"));
            (fights, _, left) = Play(1, week, l => l <= 40, countLoss: false);
            check("联机：只差一次时输了不算，降档再打", Join(fights) == "0,55,0,40" && left == 0);

            // 每批只记一次：进度一直在涨，但总场次到顶就停
            plan = new MultiPlan(5);
            left = 5;
            while (true)
            {
                while (plan.More) { plan.Pick(week); while (plan.Record(true)) { } }
                if (plan.Stop != null) break;
                if (plan.Verify(--left) || plan.Stop != null) break;
            }
            check("联机：总场次有上限", plan.Fought == MultiPlan.MaxFights && plan.Stop.Contains("10 把"));

            plan = new MultiPlan(2);
            plan.Pick(week);
            plan.Record(true);
            plan.Record(true);
            check("联机：次数变多说明换日了，停", !plan.Verify(5) && plan.Stop.Contains("刷新时间"));
            plan = new MultiPlan(5);
            plan.Pick(week);
            while (plan.Record(true)) { }
            check("联机：全赢但打的途中过了零点，说是换日，不说没增加", !plan.Verify(5, newDay: true) && plan.Stop.Contains("零点") && !plan.Stop.Contains("一点没增加") && !plan.More);
            plan = new MultiPlan(1);
            plan.Pick(week);
            plan.Record(true);
            check("联机：跨日 5/5 不代表昨天完成，不能续打", !plan.Verify(0, newDay: true) && plan.Stop.Contains("零点") && !plan.More);
            check("联机：重跑读到当天 5/5 不建房", !new MultiPlan(0).More);
            check("联机：只读到无效档位不能建房", !new MultiPlan(2).Pick(new[] { -1, 0 }));
            check("联机：涨得比打的多，不当成功", new MultiPlan(5) is MultiPlan odd && odd.Pick(week) && !odd.Record(false) && !odd.Verify(2) && odd.Stop != null);
            check("联机：没有能打的关就不选", !new MultiPlan(5).Pick(new int[0]));
            // 任何一档赢或输的组合都要停得下来，而且不超过上限
            for (var mask = 0; mask < 16; mask++)
                foreach (var count in new[] { true, false })
                    for (var need = 1; need <= 5; need++)
                    {
                        var m = mask;
                        (fights, plan, left) = Play(need, week, l => (m & (1 << Array.IndexOf(week, l))) != 0, count);
                        if (plan.Fought > MultiPlan.MaxFights || (left > 0) != (plan.Stop != null && left > 0)) check($"联机：组合 {mask}/{count}/{need}", false);
                    }
            check("联机：所有输赢组合都停得下来", true);

            // 载入多久、之后有没有开打，收尾前等多久、说什么
            (double waited, string said) Settle(double loading, bool fight = false)
            {
                var from = Clock.Now;
                string why = null;
                var flow = new Flow(PrivateMultiTask.Settle(() => fight && Clock.Now - from >= loading, () => Clock.Now - from < loading, x => why = x));
                for (flow.Tick(Clock.Now); !flow.Done; flow.Tick(Clock.Now)) Clock.Advance(0.1);
                return (Clock.Now - from, why);
            }
            check("联机：停止时没在载入，不用等，直接收尾", Settle(0) == (0, null));
            var (waited, said) = Settle(12);
            check("联机：刚建好的房间等载入完再解散", waited < 13 && said == null);
            (waited, said) = Settle(12, fight: true);
            check("联机：载入完发现开打了，说清楚打完要自己解散", waited < 13 && said.Contains("战斗还没打完"));
            (waited, said) = Settle(100);
            check("联机：一直在载入，留出解散的时间，写明要自己回去看", waited > 19 && waited < 21 && said.Contains("还在载入") && said.Contains("解散"));
        }
    }
}
