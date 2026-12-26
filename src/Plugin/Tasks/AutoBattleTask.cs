using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>按活动关卡的实际达成状态使用每日票，不自动回退到主线。</summary>
    public sealed class AutoBattleTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("指揮官モード");

        static readonly GameType User = api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember items = User.Member("itemList");
        static readonly GameMethod amountOf = api.Type("UserData.Items").Method("getAmount", typeof(uint));
        static readonly GameType TicketTable = api.Type("Auto_Battle_TicketTableAccessor");
        static readonly GameMember ticketTable = TicketTable.Table();
        static readonly GameMember ticketIds = TicketTable.Member("HashKeys");
        static readonly GameMethod ticketType = TicketTable.Method("getTicketType", typeof(uint));

        static readonly GameType Window = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.Body");
        static readonly GameMember windowPage = Window.Member("currentPage_");
        static readonly GameMember planned = Window.Member("LapCount");
        static readonly GameType PickPage = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Root");
        static readonly GameMember pickList = PickPage.Member("holder_");
        static readonly GameMember pickDone = PickPage.Member("desideBtn_");
        static readonly GameType Stage = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Holder.ElemInfo");
        static readonly GameMember stageId = Stage.Member("id");
        static readonly GameMember queueId = api.Type("AutoBattle.QuestParam").Member("id");
        /// <summary>有一条为真就不能用指揮官モード打。</summary>
        static readonly GameMember[] stageBlocked = { Stage.Member("IsNotStart"), Stage.Member("IsAutoBattleInvalid"), Stage.Member("IsAutoBattleNeedClear"), Stage.Member("IsAutoBattleNeedPlay") };
        static readonly GameType Laps = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.SelectLapsWin.Body");
        static readonly GameMember laps = Laps.Member("nextLap_");
        static readonly GameMember lapsUp = Laps.Member("uBtn_");
        static readonly GameMember lapsDown = Laps.Member("dBtn_");
        static readonly GameMember lapsDone = Laps.Member("submitButton_");
        static readonly GameType PartyPage = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.MemberPage.Root");
        static readonly GameMember partyPicker = PartyPage.Member("party_");
        static readonly GameMember depart = PartyPage.Member("desideBtn_");
        static readonly GameType PartyPicker = api.Type("Pages.Frame.QuestTop.MiniPartyHolder.Root");
        static readonly GameMember partyBefore = PartyPicker.Member("partyPrevBtn_");
        static readonly GameMember partyAfter = PartyPicker.Member("partyNextBtn_");
        static readonly GameType GearOver = api.Type("Pages.Frame.QuestTop.SubPages.GearOverWin.Body");

        static readonly GameType Manager = api.Type("AutoBattle.Manager");
        static readonly GameMember manager = Manager.Singleton();
        static readonly GameMember queue = Manager.Member("QuestList");
        static readonly GameMember queueTicket = api.Type("AutoBattle.QuestParam").Member("autoBattleTicketId");
        static readonly GameType Battle = api.Type("Battle");
        static readonly GameType Skip = api.Type("Btl.AutoBattleStyle.UISkipButton");
        static readonly GameMember skipReady = Skip.Member("isEnable_");
        static readonly GameMember skipButton = Skip.Member("button_");

        const int DailyTicket = 1;

        public override string Id => "auto_battle";
        public override string Name => "曜日活动";
        public override string Desc => "只用每日票，按关卡武器选队，不打主线";
        public override int Order => 80;
        /// <summary>5 场，每场最久 3 分钟才能跳过，再加载入和结算。</summary>
        public override float TimeoutSeconds => 3600;
        public override ApiGroup[] Needs => new[] { api, CapacityWarning.Api, Weekday.Api, Quest.Api, ScrollList.Api, PlayerParties.Api, DailyMission.Api, MissionWindow.Api };

        /// <summary>手上的每日票，过期会作废。</summary>
        public static int DailyTickets() => ((uint[])ticketIds.Get(ticketTable.Get())).Where(IsDaily).Sum(t => (int)amountOf.Call<long>(items.Get(user.Get()), t));

        static bool IsDaily(uint ticket) => Convert.ToInt32(ticketType.Call<object>(ticketTable.Get(), ticket)) == DailyTicket;

        public override IEnumerator Run(TaskContext ctx)
        {
            if (ctx.Option("stage", "") != "") throw TaskEnd.Blocked("旧版指定主线关卡选项已停用，请清空 stage 后再打曜日活动");
            if (!GameState.IsOpen("Event")) throw TaskEnd.Maintenance("活动任务维护中");
            ctx.Step("核对每日武器任务");
            yield return MissionWindow.Open();
            var missions = DailyMission.From(MissionWindow.ReadDaily(ctx.Round)).Where(m => m.Left > 0).ToList();
            yield return Windows.CloseAll();

            var initial = DailyTickets();
            var balance = ScoutBalance.Read();
            int fought = 0, regular = 0;
            var notes = new List<string>();
            var pending = false;
            var lost = false;
            yield return Weekday.Open();
            var groups = Weekday.Groups();
            if (groups.Count == 0) throw TaskEnd.Blocked("特别任务中未识别到开放的曜日关卡，没有花票");
            foreach (var group in groups)
            {
                yield return Weekday.Enter(group);
                var stages = Weekday.Read(group);
                int tickets = DailyTickets();
                var picks = Weekday.Plan(stages, tickets);
                var name = Weekday.Label(group);
                ctx.Step($"{name} 余票 {tickets}，计划 {picks.Count} 场");
                while (picks.Any())
                {
                    var gun = picks.First().Weapon;
                    if (gun == 0 || picks.Any(p => p.Weapon != gun)) throw TaskEnd.Blocked(name + "武器条件不明，未出击");
                    var best = Weekday.BestParty(PlayerParties.All(), missions, -1, gun, true);
                    if (best < 0)
                    {
                        notes.Add(name + "缺少装备" + Weekday.Gun(gun) + "的可用编队，未出击");
                        break;
                    }
                    ctx.Info($"{name} 需要{Weekday.Gun(gun)}");
                    yield return Ui.Click("打开指挥官模式", Weekday.AutoButton, () => Windows.Has(Window));
                    yield return Ui.WaitIdle();
                    int n = 0;
                    foreach (var stage in picks)
                    {
                        ctx.Step($"{name} {stage.Difficulty} 排 1 场");
                        yield return Plan(stage.Id, ++n);
                    }
                    yield return Ui.Click("确定关卡", () => pickDone.Get<Component>(Page), () => PartyPage.Is(Page));
                    yield return Ui.WaitIdle();
                    best = Weekday.BestParty(PlayerParties.All(), missions, PlayerParties.Current, gun, ctx.Option("switchParty", true));
                    if (best < 0) throw TaskEnd.Blocked("未开启换队，当前队伍缺少" + Weekday.Gun(gun));
                    ctx.Info($"已选第 {best + 1} 编队");
                    yield return ChooseParty(ctx, best);
                    if (!PlayerParties.All()[PlayerParties.Current].Has.Contains("2/" + gun))
                        throw TaskEnd.Blocked("出击编队不符合武器条件，未花票");
                    yield return Depart(ctx, picks.Select(x => x.Id).ToList());
                    yield return Watch(ctx, fought + 1, fought + n);
                    var spent = tickets - DailyTickets();
                    stages = Weekday.Read(group);
                    var cleared = stages.Where(x => x.Status >= 2).Select(x => x.Id).ToList();
                    if (!Weekday.Confirmed(picks, cleared, spent))
                        throw TaskEnd.Failed($"{name} 计划 {n} 场，消耗 {spent} 张，票数与通关记录不符。没有重复出击");
                    fought += spent;
                    tickets = DailyTickets();
                    picks = Weekday.Plan(stages, tickets);
                    if (picks.Any()) ctx.Warn($"连打提前结束。已核实 {spent} 场通关，只排剩下的 {picks.Count} 场");
                }
                if (!lost && tickets == 0 && ctx.Option("regularBattle", false))
                {
                    // 只遍历一次初始缺口，不能因刷新未完成而重复选择同一关。
                    foreach (var stage in Weekday.Plan(stages, 4))
                    {
                        if (stage.Weapon == 0) throw TaskEnd.Blocked(name + "武器条件不明，未普通出击");
                        if (Weekday.BestParty(PlayerParties.All(), missions, -1, stage.Weapon, true) < 0)
                        {
                            notes.Add(name + "缺少装备" + Weekday.Gun(stage.Weapon) + "的可用编队，未普通出击");
                            break;
                        }
                        ctx.Step($"{name} {stage.Difficulty} 每日票已用完，按选项普通出击");
                        yield return WeekdayBattle.Play(ctx, stage, missions, () => lost = true);
                        stages = Weekday.Read(group);
                        if (lost)
                        {
                            notes.Add($"{name} {stage.Difficulty} 普通出击失败，已放弃本场，未续关。请加强编队后再试");
                            pending = true;
                            break;
                        }
                        if (DailyTickets() != 0 || !stages.Any(x => x.Id == stage.Id && x.Status >= 2))
                            throw TaskEnd.Blocked($"{name} {stage.Difficulty} 未核实通关或票数有变化，未重复出击");
                        regular++;
                        fought++;
                    }
                }
                var missed = stages.Where(x => x.Status < 2).Select(x => x.Difficulty).ToList();
                if (missed.Any() && DailyTickets() == 0 && !ctx.Option("regularBattle", false)) notes.Add("每日票已用完，未使用其他票，可在选项中开启普通出击补关");
                var partial = stages.Where(x => x.Status == 2).Select(x => x.Difficulty + x.Missing).ToList();
                notes.Add($"{name} 满星 {stages.Count(x => x.Status == 3)}/{stages.Count}"
                    + (partial.Any() ? "，已通关但星标未全 " + string.Join("/", partial) : "")
                    + (missed.Any() ? "，未通关 " + string.Join("/", missed) : ""));
                pending |= missed.Any() || partial.Any();
                if (group != groups.Last())
                {
                    yield return Quest.Back();
                    if (!Weekday.OnChapters) throw TaskEnd.Failed("未能回到特别任务列表，没有继续");
                }
            }
            ctx.Finish(pending ? Outcome.Blocked : fought > 0 ? Outcome.Done : Outcome.Nothing,
                $"本轮通关 {fought} 场（普通出击 {regular} 场），每日票 {initial} → {DailyTickets()}，{ScoutBalance.Compare(balance, ScoutBalance.Read())}。" + string.Join("；", notes));
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("指挥官模式窗口不见了");
        static Component Page => windowPage.Get<Component>(Body);

        static IEnumerator Plan(uint id, int expected)
        {
            var stage = ScrollList.Items(pickList.Get(Page)).SingleOrDefault(x => stageId.Get<uint>(x) == id);
            if (stage == null || stageBlocked.Any(b => b.Get<bool>(stage))) throw TaskEnd.Blocked("该难度尚不能使用指挥官模式，没有出击");
            const int count = 1;
            yield return ScrollList.Tap("选关卡", () => pickList.Get<Component>(Page), s => s == stage, () => Windows.Has(Laps));
            int Now() => laps.Get<int>(Windows.Body(Laps));
            for (var now = Now(); now != count; now = Now())
            {
                var button = now < count ? lapsUp : lapsDown;
                Component Button() => button.Get<Component>(Windows.Body(Laps));
                yield return Ui.Tap("改场次", Button, Button, () => Now() != now);
            }
            yield return Ui.Click("确定场次", () => lapsDone.Get<Component>(Windows.Body(Laps)), () => !Windows.Has(Laps));
            if (planned.Get<int>(Body) != expected) throw TaskEnd.Failed($"已选场次与预期 {expected} 不符，未出击");
        }

        static IEnumerator ChooseParty(TaskContext ctx, int best)
        {
            while (PlayerParties.Current is var now && now != best)
            {
                ctx.Step($"换到第 {best + 1} 编队（能完成指定武器或角色的每日任务）");
                yield return Ui.Click("换编队", () => (best > now ? partyAfter : partyBefore).Get<Component>(partyPicker.Get(Page)), () => PlayerParties.Current != now);
                yield return 1f;
            }
        }

        static IEnumerator Depart(TaskContext ctx, List<uint> expected)
        {
            var list = queue.Get<IEnumerable>(manager.Get()).Cast<object>().ToList();
            if (list.Count == 0 || list.Count > DailyTickets() || !list.All(q => IsDaily(queueTicket.Get<uint>(q)))
                || !list.Select(q => queueId.Get<uint>(q)).SequenceEqual(expected))
                throw TaskEnd.Blocked("实际队列关卡或票种不符，未出击");

            ctx.Step("出击");
            yield return Ui.Click("出击", () => depart.Get<Component>(Page), () => Windows.Has(Windows.Dialog) || Windows.Has(GearOver) || !Windows.Has(Window), once: true);
            if (Windows.Has(GearOver)) throw TaskEnd.Blocked("装备超过持有上限，不能出击，请先整理装备");
            if (!Windows.Has(Windows.Dialog)) yield break;

            var dialog = Windows.Body(Windows.Dialog);
            var text = Windows.Text(dialog);
            if (!CapacityWarning.Known(dialog)) throw TaskEnd.Blocked("不能确认是容量提示，未出击：" + text);
            if (!ctx.Option("evenIfFull", true)) throw TaskEnd.Blocked("持有上限满了，按设置没有出击：" + text);
            // 每日票当天作废，所以满了也打，超出上限的部分会丢掉
            ctx.Warn("有东西到了持有上限，超出的部分会丢掉：" + text);
            yield return Windows.Answer("仍然出击", true);
        }

        // ───── 战斗 ─────

        static bool SkipReady => Ui.Find(Skip) is Component s && skipReady.Get<bool>(s);

        /// <summary>看着连打：跳过按钮亮了就点，中间的结算游戏会自己翻，最后一场手动退出。</summary>
        static IEnumerator Watch(TaskContext ctx, int number, int last)
        {
            var fighting = false;
            var since = Clock.Now;
            while (true)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now - since > (fighting ? 900 : 240)) throw TaskEnd.Failed($"第 {number} 场{(fighting ? "打了 15 分钟还没完" : " 4 分钟没有开始")}");
                if (Quest.OnResult)
                {
                    if (fighting) { ctx.Info($"第 {number} 场打完"); fighting = false; number++; since = Clock.Now; }
                    // 游戏把连打清掉了，说明这是最后一场
                    if (manager.Get() == null) break;
                    if (Windows.Top() != null) yield return Windows.CloseTop();
                }
                else if (Ui.Find(Battle))
                {
                    if (!fighting) { fighting = true; since = Clock.Now; }
                    ctx.Step($"第 {number}/{last} 场战斗中");
                    if (SkipReady && Ui.Clickable(skipButton.Get<Component>(Ui.Find(Skip))))
                        yield return Ui.Click("跳过战斗", () => skipButton.Get<Component>(Ui.Find(Skip)), () => !SkipReady);
                }
                yield return 0.5f;
            }
            yield return Quest.LeaveResult(ctx, true, () => Weekday.OnStages);
        }
    }

}
