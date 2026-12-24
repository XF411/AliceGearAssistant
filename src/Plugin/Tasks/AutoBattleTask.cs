using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 用官方的指揮官モード打掉当天的每日票。票由游戏决定先用每日的，所以按每日票的张数排场次，不会用到别的票。
    /// 全程由游戏自己的 AI 打，不会输；跳过按钮要等游戏自己亮起来才点。
    /// </summary>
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

        static readonly GameType StageTable = api.Type("Story_Quest_SectionTableAccessor");
        static readonly GameMember stageTable = StageTable.Table();
        static readonly GameMember stageIds = StageTable.Member("HashKeys");
        static readonly GameMethod stageKey = StageTable.Method("getId", typeof(uint));
        static readonly GameMethod stageAuto = StageTable.Method("getUseAutoTicket", typeof(uint));
        static readonly GameMethod stageChapter = StageTable.Method("getChapterId", typeof(uint));
        static readonly GameMethod stagePart = StageTable.Method("getPartId", typeof(uint));

        static readonly GameMember partId = api.Type("Pages.Frame.QuestTop.SubPages.StoryTop.Holder.ElemInfo").Member("id");
        static readonly GameType Chapter = api.Type("Pages.Frame.QuestTop.SubPages.StoryChapList.Holder.ElemInfo");
        static readonly GameMember chapterId = Chapter.Member("chapId");
        static readonly GameMember chapterClosed = Chapter.Member("IsNotStart");
        static readonly GameMember chapterIsMap = Chapter.Member("isFrontier");
        static readonly GameMember openAuto = Quest.StagePage.Member("autoBtlBtn_");

        static readonly GameType Window = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.Body");
        static readonly GameMember windowPage = Window.Member("currentPage_");
        static readonly GameMember planned = Window.Member("LapCount");
        static readonly GameType PickPage = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Root");
        static readonly GameMember pickList = PickPage.Member("holder_");
        static readonly GameMember pickDone = PickPage.Member("desideBtn_");
        static readonly GameType Stage = api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.SelSecPage.Holder.ElemInfo");
        static readonly GameMember stageId = Stage.Member("id");
        static readonly GameMember stageStatus = Stage.Member("playStatus");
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
        public override string Name => "用掉每日戦術計画書";
        public override string Desc => "用指揮官モード打主线关卡，只用每日票。有指定武器的每日任务时换到带着那种武器的编队。";
        public override int Order => 80;
        /// <summary>5 场，每场最久 3 分钟才能跳过，再加载入和结算。</summary>
        public override float TimeoutSeconds => 3600;
        public override ApiGroup[] Needs => new[] { api, Quest.Api, ScrollList.Api, PlayerParties.Api, DailyMission.Api, MissionWindow.Api };

        /// <summary>手上的每日票，过期会作废。</summary>
        public static int DailyTickets() => ((uint[])ticketIds.Get(ticketTable.Get())).Where(IsDaily).Sum(t => (int)amountOf.Call<long>(items.Get(user.Get()), t));

        static bool IsDaily(uint ticket) => Convert.ToInt32(ticketType.Call<object>(ticketTable.Get(), ticket)) == DailyTicket;

        public override IEnumerator Run(TaskContext ctx)
        {
            if (!GameState.IsOpen("Quest")) throw TaskEnd.Maintenance("主线任务维护中");
            var tickets = DailyTickets();
            if (tickets == 0) throw TaskEnd.Nothing("没有每日戦術計画書");

            if (ctx.Round.DailyMissions == null)
            {
                ctx.Step("看今天的每日任务");
                yield return MissionWindow.Open();
                MissionWindow.ReadDaily(ctx.Round);
                yield return Windows.CloseAll();
            }
            var missions = DailyMission.From(ctx.Round.DailyMissions).Where(m => m.Left > 0).ToList();

            var fought = 0;
            yield return Quest.Open();
            // 一般一次连打完。中途到了持有上限，游戏会停掉剩下的场次，那就接着再排
            while (tickets > 0)
            {
                yield return OpenWindow(ctx);
                yield return Plan(ctx, tickets);
                yield return ChooseParty(ctx, missions);
                yield return Depart(ctx);
                yield return Watch(ctx, fought + 1, fought + tickets);
                var left = DailyTickets();
                if (left >= tickets) throw TaskEnd.Failed("打完了，但每日票没有减少");
                fought += tickets - left;
                tickets = left;
            }
            ctx.Finish(Outcome.Done, $"打了 {fought} 场，每日票用完了");
        }

        // ───── 选关 ─────

        /// <summary>打开含有可用关卡的那一章，再打开指揮官モード窗。从最新的往回找。</summary>
        static IEnumerator OpenWindow(TaskContext ctx)
        {
            ctx.Step("找能用指揮官モード的关卡");
            // 打完一次会停在关卡列表，直接再开就行
            if (Quest.StagePage.Is(GameState.SubPage))
            {
                yield return OpenWindowHere();
                if (Usable(ctx).Any()) yield break;
                yield return Windows.CloseAll();
                while (!Quest.PartPage.Is(GameState.SubPage)) yield return Quest.Back();
            }

            var stages = Candidates(ctx);
            var parts = new HashSet<uint>(stages.Select(s => stagePart.Call<uint>(stageTable.Get(), s)));
            var chapters = new HashSet<uint>(stages.Select(s => stageChapter.Call<uint>(stageTable.Get(), s)));
            var tried = new HashSet<uint>();
            for (var i = 0; ; i++)
            {
                // 返回上一层后列表会重建，所以按 ID 记
                var part = Quest.Parts().Where(p => parts.Contains(partId.Get<uint>(p))).Skip(i).FirstOrDefault();
                if (part == null) throw TaskEnd.Locked("还没有能用指揮官モード的关卡，要继续推主线");
                yield return Quest.OpenPart(part);
                while (Quest.Chapters().FirstOrDefault(c => !chapterIsMap.Get<bool>(c) && !chapterClosed.Get<bool>(c)
                    && chapters.Contains(chapterId.Get<uint>(c)) && !tried.Contains(chapterId.Get<uint>(c))) is object chapter)
                {
                    tried.Add(chapterId.Get<uint>(chapter));
                    yield return Quest.OpenChapter(chapter);
                    yield return OpenWindowHere();
                    if (Usable(ctx).Any()) yield break;
                    yield return Windows.CloseAll();
                    yield return Quest.Back();
                }
                yield return Quest.Back();
            }
        }

        /// <summary>表里标成随时能用指揮官モード的主线关卡；指定了 stage 选项就只留那一关。</summary>
        static List<uint> Candidates(TaskContext ctx)
        {
            var wanted = ctx.Option("stage", "");
            var table = stageTable.Get();
            var list = ((uint[])stageIds.Get(table)).Where(s => stageAuto.Call<byte>(table, s) != 0 && (wanted == "" || stageKey.Call<string>(table, s) == wanted)).ToList();
            return list.Count > 0 ? list : throw TaskEnd.Blocked($"选项 stage 写的关卡 {wanted} 不存在，或不能用指揮官モード");
        }

        static IEnumerator OpenWindowHere()
        {
            yield return Ui.Click("打开指揮官モード", () => openAuto.Get<Component>(GameState.SubPage), () => Windows.Has(Window));
            yield return Ui.WaitIdle();
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("指揮官モード窗口不见了");
        static Component Page => windowPage.Get<Component>(Body);

        /// <summary>
        /// 窗口里现在就能打的关卡，通关过的在前，再按新旧。每日任务只看出击次数和装备，和选哪一关无关，
        /// 所以有打过的就不碰没打过的，免得替玩家推进主线。
        /// </summary>
        static IEnumerable<object> Usable(TaskContext ctx)
        {
            var wanted = new HashSet<uint>(Candidates(ctx));
            return ScrollList.Items(pickList.Get(Page)).Where(s => wanted.Contains(stageId.Get<uint>(s)) && !stageBlocked.Any(b => b.Get<bool>(s)))
                .OrderBy(s => Convert.ToInt32(stageStatus.Get(s)) is int status && (status == 2 || status == 3) ? 0 : 1);
        }

        static IEnumerator Plan(TaskContext ctx, int count)
        {
            var stage = Usable(ctx).First();
            ctx.Step($"{stageKey.Call<string>(stageTable.Get(), stageId.Get<uint>(stage))} 排 {count} 场");
            yield return ScrollList.Tap("选关卡", () => pickList.Get<Component>(Page), s => s == stage, () => Windows.Has(Laps));
            int Now() => laps.Get<int>(Windows.Body(Laps));
            for (var now = Now(); now != count; now = Now())
            {
                var button = now < count ? lapsUp : lapsDown;
                Component Button() => button.Get<Component>(Windows.Body(Laps));
                yield return Ui.Tap("改场次", Button, Button, () => Now() != now);
            }
            yield return Ui.Click("确定场次", () => lapsDone.Get<Component>(Windows.Body(Laps)), () => !Windows.Has(Laps));
            if (planned.Get<int>(Body) != count) throw TaskEnd.Failed($"要排 {count} 场，实际排了 {planned.Get<int>(Body)} 场");
            yield return Ui.Click("确定关卡", () => pickDone.Get<Component>(Page), () => PartyPage.Is(Page));
            yield return Ui.WaitIdle();
        }

        // ───── 编队和出击 ─────

        /// <summary>换到能完成最多“指定武器”“指定角色”任务的编队；没有更合适的就不换。</summary>
        static IEnumerator ChooseParty(TaskContext ctx, List<DailyMission> missions)
        {
            if (!ctx.Option("switchParty", true)) yield break;
            var parties = PlayerParties.All();
            var current = PlayerParties.Current;
            var best = PlayerParties.Best(parties, missions, current);
            while (PlayerParties.Current is var now && now != best)
            {
                ctx.Step($"换到第 {best + 1} 编队（能完成指定武器或角色的每日任务）");
                yield return Ui.Click("换编队", () => (best > now ? partyAfter : partyBefore).Get<Component>(partyPicker.Get(Page)), () => PlayerParties.Current != now);
                yield return 1f;
            }
            foreach (var m in missions.Where(m => m.Type == DailyMission.Kind.Weapon && !parties.Any(p => p.Meets(m))))
                ctx.Warn($"没有编队装备着需要的武器，每日任务“{m.Text}”做不了");
        }

        static IEnumerator Depart(TaskContext ctx)
        {
            // 出击前最后核对一遍：排进去的每一场用的都必须是每日票
            var list = queue.Get<IEnumerable>(manager.Get()).Cast<object>().Select(q => queueTicket.Get<uint>(q)).ToList();
            if (list.Count == 0 || !list.All(IsDaily)) throw TaskEnd.Failed("排好的场次会用到每日票以外的票，没有出击");

            ctx.Step("出击");
            yield return Ui.Click("出击", () => depart.Get<Component>(Page), () => Windows.Has(Windows.Dialog) || Windows.Has(GearOver) || !Windows.Has(Window), once: true);
            if (Windows.Has(GearOver)) throw TaskEnd.Blocked("装备超过持有上限，不能出击，请先整理装备");
            if (!Windows.Has(Windows.Dialog)) yield break;

            var dialog = Windows.Body(Windows.Dialog);
            var text = Windows.Text(dialog);
            if (Windows.Buttons(dialog).Count == 1) throw TaskEnd.Blocked("不能出击：" + text);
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
            yield return Quest.LeaveResult(ctx);
        }
    }

    /// <summary>玩家的编队，只读。</summary>
    public sealed class PlayerParties
    {
        public static readonly ApiGroup Api = new ApiGroup("编队");
        static readonly GameType User = Api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember setting = User.Member("partySetting");
        static readonly GameMember groups = Api.Type("UserData.PlayerParty").Member("parties");
        static readonly GameMember units = Api.Type("UserData.Party").Member("Units");
        static readonly GameMember character = Api.Type("UserData.Unit").Member("Character");
        static readonly GameType Chara = Api.Type("UserData.Chara");
        static readonly GameMember actress = Chara.Member("ActressId");
        static readonly GameMember melee = Chara.Member("WepShort");
        static readonly GameMember shot = Chara.Member("WepLong");
        static readonly GameMember weaponId = Api.Type("UserData.Wep").Member("Id");
        static readonly GameType WeaponTable = Api.Type("Weapon_BaseTableAccessor");
        static readonly GameMember weaponTable = WeaponTable.Table();
        static readonly GameMethod weaponType = WeaponTable.Method("getType", typeof(uint));
        static readonly GameType Editor = Api.Type("Pages.Frame.PartyTop.PartyEditManager");
        static readonly GameMember editor = Editor.Singleton();
        static readonly GameMember shown = Editor.Member("showingNormalPartyIdx");
        static readonly GameMethod hash = Api.Type("StrId").Method("cnv", typeof(string));

        /// <summary>队里有的：武器写成“1/3”（近战或射击/种类），角色写成 ID。</summary>
        public HashSet<string> Has = new HashSet<string>();

        /// <summary>现在选中的编队序号，从 0 开始。</summary>
        public static int Current => shown.Get<int>(editor.Get());

        public bool Meets(DailyMission m) => m.Type == DailyMission.Kind.Weapon
            ? m.Args.Length == 2 && Has.Contains(m.Args[0] + "/" + m.Args[1])
            : m.NeedsActress && m.Args.Length > 0 && Has.Contains(hash.Call<uint>(null, m.Args[0]).ToString());

        /// <summary>能完成最多任务的编队；一样多时优先现在这个。空编队不算。</summary>
        public static int Best(IList<PlayerParties> parties, List<DailyMission> missions, int current)
        {
            int Score(int i) => parties[i].Has.Count == 0 ? -1 : missions.Count(parties[i].Meets);
            var best = current;
            for (var i = 0; i < parties.Count; i++) if (Score(i) > Score(best)) best = i;
            return best;
        }

        public static List<PlayerParties> All()
        {
            foreach (DictionaryEntry group in groups.Get<IDictionary>(setting.Get(user.Get())))
                if (group.Key.ToString() == "Normal" && group.Value is IDictionary all)
                    return all.Keys.Cast<int>().OrderBy(i => i).Select(i => Read(all[i])).ToList();
            throw TaskEnd.Failed("读不到编队");
        }

        static PlayerParties Read(object party)
        {
            var result = new PlayerParties();
            foreach (var unit in units.Get<IDictionary>(party).Values)
            {
                var c = unit == null ? null : character.Get(unit);
                if (c == null) continue;
                result.Has.Add(actress.Get<uint>(c).ToString());
                AddWeapon("1", melee.Get(c));
                AddWeapon("2", shot.Get(c));
            }
            return result;

            void AddWeapon(string slot, object weapon)
            {
                if (weapon != null) result.Has.Add(slot + "/" + weaponType.Call<byte>(weaponTable.Get(), weaponId.Get<uint>(weapon)));
            }
        }
    }
}
