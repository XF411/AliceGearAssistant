using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>领取任务窗三个页签里达成的奖励。</summary>
    public sealed class MissionClaimTask : DailyTask
    {
        public override string Id => "mission_claim";
        public override string Name => "领任务奖励";
        public override string Desc => "已达成的每日、通常、社交任务";
        public override int Order => 30;
        public override ApiGroup[] Needs => new[] { MissionWindow.Api, ScrollList.Api };
        /// <summary>第一次领，通常任务可能要一档一档领很多次。</summary>
        public override float TimeoutSeconds => 600;

        public override IEnumerator Run(TaskContext ctx)
        {
            ctx.Step("打开任务窗");
            yield return MissionWindow.Open();
            var balance = ScoutBalance.Read();
            var received = 0;
            var left = new List<string>();
            foreach (var tab in new[] { 0, 1, 2 })
            {
                if (!MissionWindow.TabOpen(tab) || MissionWindow.Claimable(tab).Count == 0) continue;
                yield return MissionWindow.SelectTab(tab);
                // 通常任务领完会冒出下一档，可能马上又能领，所以看领掉了哪几条，不看件数变化
                for (var i = 0; i < 30; i++)
                {
                    var before = MissionWindow.Claimable(tab);
                    if (before.Count == 0) break;
                    ctx.Step($"领取{MissionWindow.TabNames[tab]}任务 {before.Count} 件");
                    yield return MissionWindow.ClaimTab();
                    var got = before.Except(MissionWindow.Claimable(tab)).Count();
                    if (got == 0) break;
                    received += got;
                }
                var rest = MissionWindow.Claimable(tab).Count;
                if (rest > 0) left.Add($"{MissionWindow.TabNames[tab]} {rest} 件");
            }
            var daily = MissionWindow.ReadDaily(ctx.Round);
            yield return Windows.CloseAll();

            var open = daily.Cast<Dictionary<string, object>>().Count(m => (int)m["status"] == 0);
            var note = open > 0 ? $"；每日任务还有 {open} 条没达成" : "";
            var full = left.Count > 0 ? "没领成：" + string.Join("、", left) + "，多半是到了持有上限" : "";
            if (received > 0) ctx.Finish(left.Count > 0 ? Outcome.Blocked : Outcome.Done, $"领了 {received} 件，{ScoutBalance.Compare(balance, ScoutBalance.Read())}" + (full == "" ? "" : "；" + full) + note);
            else if (left.Count > 0) ctx.Finish(Outcome.Blocked, full + note);
            else ctx.Finish(Outcome.Nothing, "没有可领的" + note);
        }
    }
}
