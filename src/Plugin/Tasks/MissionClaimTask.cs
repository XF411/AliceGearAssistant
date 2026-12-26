using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>任务窗。查每日任务状态的任务也可以用。</summary>
    public static class MissionWindow
    {
        public static readonly ApiGroup Api = new ApiGroup("任务窗");

        static readonly GameType Window = Api.Type("Common.MissionWin.Body");
        static readonly GameMember tabs = Window.Member("tabObject_");
        static readonly GameMember tabBar = Window.Member("tabBtn_");
        static readonly GameMember currentTab = Window.Member("nowTab_");
        static readonly GameMember loading = Window.Member("apiHandle_");
        static readonly GameMember getAll = Window.Member("getAllBtn_");
        static readonly GameMember socialLock = Window.Member("lock_");
        static readonly GameMember tabButtons = Api.Type("Common.UI.TabButton.Root").Member("elements_");
        static readonly GameMember dailyHolder = Api.Type("Common.MissionWin.MissionTab").Member("ofbHolder_");
        static readonly GameMember normalHolder = Api.Type("Common.MissionWin.AchieveTab").Member("challengeHolder_");
        static readonly GameMember socialHolder = Api.Type("Common.MissionWin.SocialTab").Member("socialChallengeHolder_");
        static readonly GameMember dailyMissions = Api.Type("Common.MissionWin.OfbHolder.ScrollHolder").Member("Elements");

        static readonly GameType Mission = Api.Type("Common.MissionWin.OfbHolder.ElemInfo");
        static readonly GameMember missionType = Mission.Member("type");
        static readonly GameMember missionId = Mission.Member("missionUid");
        static readonly GameMember missionText = Mission.Member("desc");
        static readonly GameMember missionProgress = Mission.Member("progress");
        static readonly GameMember missionGoal = Mission.Member("goal");
        static readonly GameMember missionEnd = Mission.Member("endAt");
        static readonly GameMember missionStatus = Mission.Member("RewardStatus");
        static readonly GameType Achievement = Api.Type("Common.MissionWin.AchvHolder.ElemInfo");
        static readonly GameMember achievementId = Achievement.Member("MissionUid");
        static readonly GameMember achievementStatus = Achievement.Member("RewardStatus");

        public static readonly string[] TabNames = { "每日", "通常", "社交" };

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("任务窗不见了");

        public static IEnumerator Open()
        {
            yield return Ui.Click("打开任务窗", () => Home.Header("missionBtn_"), () => Windows.Has(Window));
            // 通常和社交两页是开窗后另外取的
            yield return Ui.Wait("任务列表", () => loading.Get(Body) == null, 60);
            yield return Ui.WaitIdle();
        }

        /// <summary>这一页达成了、还没领的，用任务的 ID 表示。</summary>
        public static HashSet<uint> Claimable(int tab)
        {
            var holder = (tab == 0 ? dailyHolder : tab == 1 ? normalHolder : socialHolder).Get(tabs.Get<Array>(Body).GetValue(tab));
            GameMember id = tab == 0 ? missionId : achievementId, status = tab == 0 ? missionStatus : achievementStatus;
            return new HashSet<uint>(ScrollList.Items(holder).Where(m => Convert.ToInt32(status.Get(m)) == 1).Select(m => id.Get<uint>(m)));
        }

        /// <summary>社交页要先开放邀请功能。</summary>
        public static bool TabOpen(int tab) => tab != 2 || !socialLock.Get<GameObject>(Body).activeSelf;

        public static IEnumerator SelectTab(int tab)
        {
            // 标签页直接读指针，不是按钮
            yield return Ui.Tap("切到" + TabNames[tab], () => tabButtons.Get<Array>(tabBar.Get(Body)).GetValue(tab) as Component,
                () => tabBar.Get<Component>(Body), () => currentTab.Get<int>(Body) == tab);
            yield return 0.6f;
        }

        /// <summary>点当前页的一键领取，关掉结果提示。</summary>
        public static IEnumerator ClaimTab()
        {
            yield return Ui.Click("一键领取", () => getAll.Get<Component>(Body), () => Windows.Has(Windows.Dialog), once: true, timeout: 30);
            yield return Windows.CloseUntil(Window);
        }

        /// <summary>
        /// 每日任务的当前状态，也写进本轮记录。status：0 没达成，1 达成没领，2 领了。
        /// id 是主数据表 daily_mission 或 event_mission 的键的哈希。text 是游戏里的说明，只给人看，不能拿来判断。endAt 是到期时间（Unix 秒）。
        /// </summary>
        public static List<object> ReadDaily(Round round)
        {
            var list = new List<object>();
            foreach (var m in dailyMissions.Get<IEnumerable>(dailyHolder.Get(tabs.Get<Array>(Body).GetValue(0))))
            {
                list.Add(new Dictionary<string, object>
                {
                    ["type"] = missionType.Get(m).ToString().ToLowerInvariant(),
                    ["id"] = missionId.Get<uint>(m),
                    ["text"] = (missionText.Get<string>(m) ?? "").Replace("\n", " "),
                    ["progress"] = missionProgress.Get<int>(m) / 1000.0,
                    ["goal"] = missionGoal.Get<long>(m),
                    ["endAt"] = missionEnd.Get<long>(m),
                    ["status"] = Convert.ToInt32(missionStatus.Get(m)),
                });
            }
            round.DailyMissions = list;
            return list;
        }
    }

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
