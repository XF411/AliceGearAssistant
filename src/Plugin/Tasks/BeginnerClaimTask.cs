using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>新手任务没有一键领取，要逐条打开详情来领；整页做完后还有一份总奖励，领了才开放第二页。</summary>
    public sealed class BeginnerClaimTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("新手任务窗");
        static readonly GameType Window = api.Type("Common.BeginnerWin.Body");
        static readonly GameMember tabs = Window.Member("tabObject_");
        static readonly GameMember tabBar = Window.Member("tabBtn_");
        static readonly GameMember secondLock = Window.Member("lock_");
        static readonly GameType TabBar = api.Type("Common.UI.TabButton.Root");
        static readonly GameMember tabButtons = TabBar.Member("elements_");
        static readonly GameMember currentTab = TabBar.Member("selectedIndex");
        static readonly GameMember list = api.Type("Common.BeginnerWin.MissionTab").Member("ofbHolder_");

        static readonly GameType Info = api.Type("Common.BeginnerWin.Holder.ElemInfo");
        static readonly GameMember id = Info.Member("missionUid");
        static readonly GameMember status = Info.Member("RewardStatus");
        static readonly GameMember isTotal = Info.Member("isCompMission");
        static readonly GameMethod overflows = Info.Method("isOverFlow");
        static readonly GameType Row = api.Type("Common.BeginnerWin.Holder.Elem");
        static readonly GameMember mission = Row.Member("mission_");
        static readonly GameMember total = Row.Member("comp_");
        static readonly GameMember openDetail = api.Type("Common.BeginnerWin.Holder.Elem+Mission").Member("doneBtn");
        static readonly GameMember claimTotal = api.Type("Common.BeginnerWin.Holder.Elem+Comp").Member("doneBtn");

        static readonly GameType Detail = api.Type("Common.BeginnerDetailWin.Body");
        static readonly GameMember receive = Detail.Member("receiveBtn_");
        static readonly GameType User = api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember allDone = User.Member("IsCompBeginnerMission");

        public override string Id => "beginner_claim";
        public override string Name => "领新手任务";
        public override string Desc => "已达成的新手任务";
        public override int Order => 40;
        /// <summary>第一次领可能有二三十条。</summary>
        public override float TimeoutSeconds => 900;
        public override ApiGroup[] Needs => new[] { api, ScrollList.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            if (allDone.Get<bool>(user.Get())) throw TaskEnd.Nothing("新手任务已经全部领完");
            if (!GameState.IsOpen("BeginnerMission")) throw TaskEnd.Maintenance("新手任务维护中");

            ctx.Step("打开新手任务");
            yield return Ui.Click("打开新手任务", () => Home.Header("beginnerMissionBtn_"), () => Windows.Has(Window));
            yield return Ui.WaitIdle();

            int claimed = 0, full = 0;
            // 领完第一页的总奖励才会解锁第二页，所以按顺序
            for (var tab = 0; tab < 2; tab++)
            {
                if (tab == 1 && secondLock.Get<GameObject>(Body).activeSelf) break;
                if (!Claimable(tab).Any()) continue;
                yield return SelectTab(tab);
                while (Claimable(tab).FirstOrDefault(m => !overflows.Call<bool>(m)) is object next)
                {
                    ctx.Step($"领取第 {claimed + 1} 条");
                    yield return Claim(tab, next);
                    claimed++;
                }
                full += Claimable(tab).Count();
            }
            yield return Windows.CloseAll();

            var rest = full > 0 ? $"{full} 条会超过持有上限，没有领" : "";
            if (claimed > 0) ctx.Finish(full > 0 ? Outcome.Blocked : Outcome.Done, $"领了 {claimed} 条" + (full > 0 ? "；" + rest : ""));
            else if (full > 0) ctx.Finish(Outcome.Blocked, rest);
            else ctx.Finish(Outcome.Nothing, "没有可领的");
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("新手任务窗不见了");
        static Component Holder(int tab) => list.Get<Component>(tabs.Get<Array>(Body).GetValue(tab));

        /// <summary>达成了还没领的。</summary>
        static IEnumerable<object> Claimable(int tab) => ScrollList.Items(Holder(tab)).Where(m => Convert.ToInt32(status.Get(m)) == 1);

        static IEnumerator SelectTab(int tab)
        {
            Component Bar() => tabBar.Get<Component>(Body);
            yield return Ui.Tap("切到第 " + (tab + 1) + " 页", () => tabButtons.Get<Array>(Bar()).GetValue(tab) as Component, Bar, () => currentTab.Get<int>(Bar()) == tab);
            yield return 0.6f;
        }

        static IEnumerator Claim(int tab, object target)
        {
            var key = id.Get<uint>(target);
            // 领完后这一条会换成新的数据，所以按 ID 找
            bool Same(object m) => id.Get<uint>(m) == key;
            Component RowOf() => ScrollList.Find(Holder(tab), Same);
            yield return ScrollList.Show("找到要领的任务", () => Holder(tab), Same);
            if (isTotal.Get<bool>(target))
                yield return Ui.Click("领取总奖励", () => claimTotal.Get<Component>(total.Get(RowOf())), () => !Window.Is(Windows.Top()?.Body), once: true);
            else
            {
                yield return Ui.Click("打开任务详情", () => openDetail.Get<Component>(mission.Get(RowOf())), () => Windows.Has(Detail));
                yield return Ui.Click("领取", () => receive.Get<Component>(Windows.Body(Detail)), () => !Detail.Is(Windows.Top()?.Body), once: true);
                // 换券时详情窗可能自己退出，只保留任务列表，随后按任务 ID 复核。
            }
            yield return Windows.CloseUntil(Window);
            if (Claimable(tab).Any(Same)) throw TaskEnd.Failed("点了领取，但这一条还是没领的状态");
        }
    }
}
