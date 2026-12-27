using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>可选的无票补关。仅使用已核对的曜日关卡，从普通备战页出击，使用游戏提供的单人支援。</summary>
    public static class WeekdayBattle
    {
        public static readonly ApiGroup Api = new ApiGroup("曜日普通出击");
        static readonly GameType Briefing = Api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Main");
        static readonly GameMember data = Briefing.Member("backableData_g");
        static readonly GameMember open = Api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Main+BackableData").Member("openPrm");
        static readonly GameType Param = Api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.OpenParamQuest");
        static readonly GameMember section = Param.Member("data");
        static readonly GameMember difficulty = Param.Member("difficulty");
        static readonly GameType Base = Api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.OpenParam");
        static readonly GameMember quest = Base.Member("questType");
        static readonly GameMember state = Base.Member("playStatus");
        static readonly GameMember index = Api.Type("Pages.Frame.QuestTop.QuestType").Member("Index");
        static readonly GameMember sectionId = Api.Type("WebApi.Decoder.CommonQuestSectionType").Member("SectionId");
        static readonly GameMethod hash = Api.Type("StrId").Method("cnv", typeof(string));
        static readonly GameMember prev = Briefing.Member("partyPrevBtn_");
        static readonly GameMember next = Briefing.Member("partyNextBtn_");
        static readonly GameMember submit = Briefing.Member("submitButton_");
        static readonly GameType Battle = Api.Type("Battle");
        static readonly GameMember online = Battle.Member("IsOnlineMode");
        static readonly GameMember commander = Battle.Member("IsAutoBattleStyle");
        static readonly GameType Failed = Api.Type("BattleUI.Fx.BattleFailed");

        static readonly GameMember retire = Failed.Member("retireBtn_");
        static readonly GameMethod message = Api.Type("Configs").Method("getMessageStr", typeof(string));
        static readonly GameMember character = Api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Supporter.SupportData").Member("characterSetting");
        static readonly GameMember levels = Api.Type("UserData.Chara").Member("LvData");
        static readonly GameMember level = Api.Type("UserData.LvData").Member("Lv");

        public static int Level(object support) => support == null ? 0 : level.Get<short>(levels.Get(character.Get(support)));

        static readonly GameType Support = Api.Type("BattleUI.UnitIcons.BtnReserveSupporter");
        static readonly GameMember call = Support.Member("btn_");
        static readonly GameMember enabled = Support.Member("onRoot_");

        public static Component SupportButton()
        {
            if (!Api.Ok || !(Ui.Find(Support) is Component supporter)) return null;
            var button = call.Get<Component>(supporter);
            return enabled.Get<GameObject>(supporter).activeInHierarchy && Ui.Clickable(button) ? button : null;
        }

        static Component Page => GameState.SubPage;

        public static bool Matches(int type, int mode, int progress, uint actual, uint expected) =>
            type == 120 && mode == 0 && (progress == 0 || progress == 1) && actual != 0 && actual == expected;

        static void Check(Weekday stage)
        {
            if (!Briefing.Is(Page)) throw TaskEnd.Blocked("当前不是普通备战页");
            var p = open.Get(data.Get());
            if (!Param.Is(p) || !Matches(index.Get<int>(quest.Get(p)), Convert.ToInt32(difficulty.Get(p)),
                Convert.ToInt32(state.Get(p)), hash.Call<uint>(null, sectionId.Get<string>(section.Get(p))), stage.Id))
                throw TaskEnd.Blocked("普通备战关卡或通关状态与计划不符，未出击");
            var parties = PlayerParties.All();
            var current = PlayerParties.Current;
            if (AutoBattleTask.DailyTickets() != 0 || current < 0 || current >= parties.Count || !parties[current].Has.Contains("2/" + stage.Weapon))
                throw TaskEnd.Blocked("余票或武器与计划不符，未出击");
        }

        public static IEnumerator Play(TaskContext ctx, Weekday stage, List<DailyMission> missions, BattleWindow window, Action lostBattle)
        {
            if (!Api.Ok || !StoryTask.CombatApi.Ok) throw TaskEnd.Blocked("普通出击自检未通过，未补关");
            var selected = new[] { stage };
            window.CheckStages(selected);
            yield return Weekday.OpenStage(stage.Id, () => Briefing.Is(Page));
            yield return Quest.Settle();
            yield return StoryTask.SelectSupporter(true);
            var best = Weekday.BestParty(PlayerParties.All(), missions, PlayerParties.Current, stage.Weapon, ctx.Option("switchParty", true));
            if (best < 0) throw TaskEnd.Blocked("当前可用队伍缺少" + Weekday.Gun(stage.Weapon) + "，未出击");
            for (int i = 0; PlayerParties.Current != best; i++)
            {
                if (i >= PlayerParties.All().Count) throw TaskEnd.Blocked("无法切换到目标编队");
                var now = PlayerParties.Current;
                yield return Ui.Click("普通出击换队", () => (best > now ? next : prev).Get<Component>(Page), () => PlayerParties.Current != now);
                yield return 1f;
            }
            ctx.Step($"普通出击，第 {best + 1} 编队，{Weekday.Gun(stage.Weapon)}");
            void Validate()
            {
                window.CheckStages(selected);
                Check(stage);
                if (PlayerParties.Current != best) throw TaskEnd.Blocked("普通出击编队已变化，未出击");
            }
            yield return Ui.Click("普通出击", () => submit.Get<Component>(Page),
                () => Windows.Top() != null || !Briefing.Is(Page), once: true, beforePress: Validate);
            if (Windows.Top() != null)
            {
                yield return Ui.Wait("出击提示", () => Windows.Top()?.Ready == true);
                var dialog = Windows.Top().Body;
                if (!ctx.Option("evenIfFull", true) || !CapacityWarning.Known(dialog))
                    throw TaskEnd.Blocked("普通出击有提示，未确认：" + Windows.Text(dialog));
                ctx.Warn("超过容量的奖励将丢失：" + Windows.Text(dialog));
                yield return Windows.ConfirmChecked("允许容量溢出", dialog, Validate);
            }
            yield return Ui.Wait("载入单人战斗", () => Ui.Find(Battle) || Quest.OnResult, 150);
            var start = Clock.Now;
            var turn = 0;
            bool lost = false;
            ctx.Step("普通单人战斗，不重试、不续关");
            while (!Quest.OnResult)
            {
                Runner.ThrowIfStopping();
                if (!lost && Ui.Find(Failed) is Component failure)
                {
                    ctx.Step("普通战斗失败，放弃本场，不花费续关");
                    yield return Ui.Click("放弃失败场次", () => retire.Get<Component>(failure), () => Windows.Has(Windows.Dialog), once: true);
                    var prompt = Windows.Body(Windows.Dialog);
                    var expected = message.Call<string>(null, "BATTLE_MSG_RETIRE_WIN_NOTE");
                    if (Windows.Top()?.Body != prompt || Windows.Buttons(prompt).Count != 2
                        || string.IsNullOrWhiteSpace(expected) || Windows.Text(prompt) != expected.Replace("\n", " "))
                        throw TaskEnd.Blocked("未认出放弃确认框，停止操作，不续关");
                    yield return Windows.ConfirmChecked("放弃本场", prompt, null);
                    lost = true;
                    yield return Ui.Wait("退出失败结算", () => Quest.OnResult, 120);
                    continue;
                }
                if (Clock.Now - start > 600) throw TaskEnd.Failed("普通出击 10 分钟未见结算，已停手");
                if (Ui.Find(Battle) is Component b && StoryTask.CanAct && Windows.Top() == null)
                {
                    if (online.Get<bool>(b) || commander.Get<bool>(b)) throw TaskEnd.Blocked("不是普通单人战斗，停止操作");
                    yield return StoryTask.CombatTurn(++turn, single: true);
                }
                else yield return 0.25f;
            }
            yield return Quest.LeaveResult(ctx, true, () => Weekday.OnStages);
            if (lost) lostBattle();
        }
    }
}
