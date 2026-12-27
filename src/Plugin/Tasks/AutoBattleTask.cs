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
        static readonly GameMember stageProgress = Stage.Member("playStatus");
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
        /// <summary>包含每日票、可选普通补关、跨组切换和结算。</summary>
        public override float TimeoutSeconds => 3600;
        public override ApiGroup[] Needs => new[] { api, CapacityWarning.Api, Weekday.Api, Quest.Api, ScrollList.Api, PlayerParties.Api, DailyMission.Api, MissionWindow.Api };

        /// <summary>手上的每日票，过期会作废。</summary>
        public static int DailyTickets() => ((uint[])ticketIds.Get(ticketTable.Get())).Where(IsDaily).Sum(t => (int)amountOf.Call<long>(items.Get(user.Get()), t));

        static int TicketKind(uint ticket) => Convert.ToInt32(ticketType.Call<object>(ticketTable.Get(), ticket));
        static bool IsDaily(uint ticket) => TicketKind(ticket) == DailyTicket;

        public override IEnumerator Run(TaskContext ctx)
        {
            if (ctx.Option("stage", "") != "") throw TaskEnd.Blocked("旧版指定主线关卡选项已停用，请清空 stage 后再打曜日活动");
            if (!GameState.IsOpen("Event")) throw TaskEnd.Maintenance("活动任务维护中");
            var window = new BattleWindow(ctx.Round);
            ctx.Step("核对每日武器任务");
            yield return MissionWindow.Open();
            var missions = DailyMission.From(MissionWindow.ReadDaily(ctx.Round)).Where(m => m.Left > 0).ToList();
            yield return Windows.CloseAll();

            var tickets = DailyTickets();
            var initial = tickets;
            var balance = ScoutBalance.Read();
            var change = ctx.Option("switchParty", true);
            var allowRegular = ctx.Option("regularBattle", false);
            int fought = 0, regular = 0, page = 0;
            var notes = new List<string>();
            var all = new Dictionary<int, List<Weekday>>();
            var empty = new List<Weekday>();
            var lost = false;

            // 特别任务总表没有各难度的状态。每组只读一次，保留最后的页面，后续仅为实际出击切组。
            yield return Weekday.Open();
            var groups = Weekday.Groups();
            if (groups.Count == 0) throw TaskEnd.Blocked("特别任务中未识别到开放的曜日关卡，没有花票");
            IEnumerator Visit(int group)
            {
                window.Check();
                if (page != 0)
                {
                    yield return Quest.Back();
                    if (!Weekday.OnChapters || !Weekday.Groups().Contains(group))
                        throw TaskEnd.Blocked("曜日活动列表发生变化，停止出击");
                }
                yield return Weekday.Enter(group);
                page = group;
                var read = Weekday.Read(group);
                if (all.TryGetValue(group, out var prior) && !WeekdayPlan.Consistent(prior, read, empty))
                    throw TaskEnd.Blocked("曜日进度已变化，未沿用原计划，请重新核对");
                all[group] = read;
            }

            IEnumerable<Weekday> Stages() => groups.SelectMany(group => all[group]);
            foreach (var group in groups)
            {
                ctx.Step("核对" + Weekday.Label(group) + "开放难度和武器");
                yield return Visit(group);
            }
            if (Stages().Select(s => s.Id).Distinct().Count() != Stages().Count())
                throw TaskEnd.Blocked("不同活动出现相同关卡，未出击");

            bool justMoved = false;
            while (!lost)
            {
                Runner.ThrowIfStopping();
                var now = window.Check();
                if (DailyTickets() != tickets) throw TaskEnd.Blocked("每日票数量意外变化，请重新核对");
                var selected = WeekdayPlan.Select(Stages(), tickets, allowRegular, PlayerParties.All(), missions,
                    PlayerParties.InitialIndex, change, now);
                if (selected.Count == 0) break;
                var picks = WeekdayPlan.Batch(selected, page, tickets);
                var stage = picks[0];
                if (page != stage.Group)
                {
                    if (justMoved) throw TaskEnd.Blocked("切组后可出击的关卡再次变化，为避免反复切组已暂停");
                    yield return Visit(stage.Group);
                    justMoved = true;
                    // 以刚进入的列表为准，不直接执行缓存的选择。
                    continue;
                }
                justMoved = false;
                var name = Weekday.Label(page);
                window.CheckStages(picks);
                if (tickets > 0)
                {
                    ctx.Step($"每日票 {tickets} 张，跨组优先高难度，本组 {name} 排 {picks.Count} 场");
                    yield return Delegate(ctx, picks, missions, window, tickets, fought);
                }
                else
                {
                    ctx.Step($"{name} {stage.Difficulty} 每日票已用完，按选项普通出击");
                    yield return WeekdayBattle.Play(ctx, stage, missions, window, () => lost = true);
                }

                window.Check();
                var after = DailyTickets();
                var read = Weekday.Read(page);
                if (!WeekdayPlan.Consistent(all[page], read, picks))
                    throw TaskEnd.Blocked("结算后关卡进度与计划不符，未重复出击");
                all[page] = read;
                if (lost)
                {
                    notes.Add($"{name} {stage.Difficulty} 普通出击失败，已放弃本场，未续关。请加强编队后再试");
                    break;
                }
                var cleared = read.Where(x => x.Status == 2 || x.Status == 3).Select(x => x.Id).ToList();
                var spent = tickets - after;
                if (tickets == 0)
                {
                    if (after != 0 || !cleared.Contains(stage.Id))
                        throw TaskEnd.Blocked($"{name} {stage.Difficulty} 未核实通关或票数有变化，未重复出击");
                    regular++;
                    fought++;
                }
                else
                {
                    if (!Weekday.Confirmed(picks, cleared, spent))
                        throw TaskEnd.Failed($"{name} 计划 {picks.Count} 场，消耗 {spent} 张，票数与通关记录不符。没有重复出击");
                    fought += spent;
                    tickets = after;
                    if (spent < picks.Count) ctx.Warn($"连打提前结束，已核实 {spent} 场通关，按剩余票和全部未过关卡重排");
                }
            }

            var parties = PlayerParties.All();
            var current = PlayerParties.InitialIndex;
            var end = window.Check();
            foreach (var group in groups)
            {
                var name = Weekday.Label(group);
                var stages = all[group];
                foreach (var s in stages.Where(x => x.Unfinished || x.Status == 4))
                {
                    if (!s.Available(end)) notes.Add(name + s.Difficulty + "未开放或已到期");
                    else if (s.Weapon == 0) notes.Add(name + s.Difficulty + "武器条件不明");
                    else if (Weekday.BestParty(parties, missions, current, s.Weapon, change) < 0)
                        notes.Add(name + (change ? "无可用编队装备" : "关闭了换队，当前编队缺少") + Weekday.Gun(s.Weapon));
                    else if (!s.CanDelegate && tickets > 0) notes.Add(name + s.Difficulty + "当前不支持指挥官模式");
                    else if (!allowRegular && tickets == 0) notes.Add("每日票已用完，未使用其他票，可在选项中开启普通出击补关");
                }
                notes.Add(WeekdayPlan.Summary(group, stages));
            }
            foreach (var mission in missions.Where(m => m.Type == DailyMission.Kind.Weapon))
            {
                if (!parties.Where((p, i) => change || i == current).Any(p => p.Meets(mission)
                    && Stages().Any(s => s.Weapon > 0 && p.Has.Contains("2/" + s.Weapon))))
                    notes.Add("没有编队能同时满足关卡武器和每日任务「" + mission.Text + "」，请核对任务页");
            }
            ctx.Finish(WeekdayPlan.Result(Stages(), fought, lost),
                $"本轮通关 {fought} 场（普通出击 {regular} 场），每日票 {initial} → {tickets}，{ScoutBalance.Compare(balance, ScoutBalance.Read())}。" + string.Join("；", notes.Distinct()));
        }

        static IEnumerator Delegate(TaskContext ctx, List<Weekday> picks, List<DailyMission> missions, BattleWindow window, int tickets, int fought)
        {
            yield return Ui.Click("打开指挥官模式", Weekday.AutoButton, () => Windows.Has(Window));
            yield return Ui.WaitIdle();
            int n = 0;
            foreach (var stage in picks)
            {
                ctx.Step($"{Weekday.Label(stage.Group)} {stage.Difficulty} 排 1 场");
                yield return Plan(stage.Id, ++n);
            }
            yield return Ui.Click("确定关卡", () => pickDone.Get<Component>(Page), () => PartyPage.Is(Page));
            yield return Ui.WaitIdle();
            var gun = picks[0].Weapon;
            var best = Weekday.BestParty(PlayerParties.All(), missions, PlayerParties.Current, gun, ctx.Option("switchParty", true));
            if (best < 0) throw TaskEnd.Blocked("当前可用编队缺少" + Weekday.Gun(gun) + "，未消费每日票");
            yield return ChooseParty(ctx, best);
            ctx.Info($"已选第 {best + 1} 编队，核对{Weekday.Gun(gun)}和每日票");
            yield return Depart(ctx, picks, window, tickets, best);
            yield return Watch(ctx, fought + 1, fought + n);
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("指挥官模式窗口不见了");
        static Component Page => windowPage.Get<Component>(Body);

        static IEnumerator Plan(uint id, int expected)
        {
            var stage = ScrollList.Items(pickList.Get(Page)).SingleOrDefault(x => stageId.Get<uint>(x) == id);
            var status = stage == null ? -1 : Convert.ToInt32(stageProgress.Get(stage));
            if ((status != 0 && status != 1) || stageBlocked.Any(b => b.Get<bool>(stage)))
                throw TaskEnd.Blocked("指挥官列表中的通关状态或委托条件已变化，没有出击");
            const int count = 1;
            yield return ScrollList.Tap("选关卡", () => pickList.Get<Component>(Page), s => s == stage, () => Windows.Has(Laps));
            int Now() => laps.Get<int>(Windows.Body(Laps));
            for (var now = Now(); now != count; now = Now())
            {
                if (now < 0 || now > DailyTickets()) throw TaskEnd.Blocked("指挥官模式场次异常，未出击");
                var button = now < count ? lapsUp : lapsDown;
                Component Button() => button.Get<Component>(Windows.Body(Laps));
                yield return Ui.Tap("改场次", Button, Button, () => Now() != now);
                if (Math.Abs(Now() - count) >= Math.Abs(now - count)) throw TaskEnd.Blocked("场次未按预期调整，未出击");
            }
            yield return Ui.Click("确定场次", () => lapsDone.Get<Component>(Windows.Body(Laps)), () => !Windows.Has(Laps));
            if (planned.Get<int>(Body) != expected) throw TaskEnd.Failed($"已选场次与预期 {expected} 不符，未出击");
        }

        static IEnumerator ChooseParty(TaskContext ctx, int best)
        {
            for (int i = 0; PlayerParties.Current != best; i++)
            {
                if (i >= PlayerParties.All().Count) throw TaskEnd.Blocked("编队切换未到达目标页，未出击");
                var now = PlayerParties.Current;
                ctx.Step($"换到第 {best + 1} 编队");
                yield return Ui.Click("换编队", () => (best > now ? partyAfter : partyBefore).Get<Component>(partyPicker.Get(Page)), () => PlayerParties.Current != now);
                yield return 1f;
            }
        }

        static IEnumerator Depart(TaskContext ctx, List<Weekday> picks, BattleWindow window, int tickets, int party)
        {
            void Validate()
            {
                window.CheckStages(picks);
                var entries = queue.Get<IEnumerable>(manager.Get()) ?? throw TaskEnd.Blocked("无法读取指挥官队列，未出击");
                var list = entries.Cast<object>().ToList();
                var ids = list.Select(q => queueId.Get<uint>(q)).ToList();
                var kinds = list.Select(q => TicketKind(queueTicket.Get<uint>(q))).ToList();
                if (DailyTickets() != tickets || !WeekdayPlan.QueueMatches(picks, tickets, ids, kinds))
                    throw TaskEnd.Blocked("实际队列关卡、票数或票种不符，未出击");
                var parties = PlayerParties.All();
                if (PlayerParties.Current != party || party < 0 || party >= parties.Count || !parties[party].Has.Contains("2/" + picks[0].Weapon))
                    throw TaskEnd.Blocked("出击编队或武器发生变化，未出击");
            }

            ctx.Step("出击");
            yield return Ui.Click("出击", () => depart.Get<Component>(Page),
                () => Windows.Has(Windows.Dialog) || Windows.Has(GearOver) || !Windows.Has(Window), once: true, beforePress: Validate);
            if (Windows.Has(GearOver)) throw TaskEnd.Blocked("装备超过持有上限，不能出击，请先整理装备");
            if (!Windows.Has(Windows.Dialog)) yield break;

            var dialog = Windows.Body(Windows.Dialog);
            var text = Windows.Text(dialog);
            if (!CapacityWarning.Known(dialog)) throw TaskEnd.Blocked("不能确认是容量提示，未出击：" + text);
            if (!ctx.Option("evenIfFull", true)) throw TaskEnd.Blocked("持有上限满了，按设置没有出击：" + text);
            // 每日票当天作废，所以满了也打，超出上限的部分会丢掉
            ctx.Warn("有东西到了持有上限，超出的部分会丢掉：" + text);
            yield return Windows.ConfirmChecked("仍然出击", dialog, Validate);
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
