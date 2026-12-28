using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>只接受三个常规星期任务的消息键。译文、排列和星期都不用于猜关卡。</summary>
    public sealed class Weekday
    {
        public static readonly ApiGroup Api = new ApiGroup("星期任务");
        static readonly GameMember open = Quest.PartPage.Member("toEventButton_");
        static readonly GameType Chapter = Api.Type("Pages.Frame.QuestTop.SubPages.EventChapList.Main");
        static readonly GameMember chapterList = Chapter.Member("holder_");
        static readonly GameType Item = Api.Type("Pages.Frame.QuestTop.SubPages.EventChapList.Holder.ElemInfo");
        static readonly GameMember chapId = Item.Member("chapId");
        static readonly GameMember locked = Item.Member("IsNotStart");
        static readonly GameMember folder = Item.Member("IsFolder");
        static readonly GameType Section = Api.Type("Pages.Frame.QuestTop.SubPages.EventSecList.Main");
        static readonly GameMember stageList = Section.Member("holder_");
        static readonly GameMember autoButton = Section.Member("autoBtlBtn_");
        static readonly GameType Stage = Api.Type("Pages.Frame.QuestTop.SubPages.EventSecList.Holder.ElemInfo");
        static readonly GameMember id = Stage.Member("id");
        static readonly GameMember status = Stage.Member("playStatus");
        static readonly GameMember future = Stage.Member("IsNotStart");
        static readonly GameMember expires = Stage.Member("expireAt");
        static readonly GameMember kind = Stage.Member("SecType");
        static readonly GameMember raw = Stage.Member("rawData");
        static readonly GameMember levelData = Api.Type("WebApi.Decoder.CommonQuestSectionType").Member("Normal");
        static readonly GameMember stars = Api.Type("WebApi.Decoder.CommonQuestLevelType").Member("Missions");
        static readonly GameType Type = Api.Type("Pages.Frame.QuestTop.QuestType");
        static readonly GameMember events = Type.Member("SingleEvent");
        static readonly GameMember chapters = Type.Member("ChapTbl");
        static readonly GameMember sections = Type.Member("SecTbl");
        static readonly GameMember levels = Type.Member("LvTbl");
        static readonly GameMethod chapterName = Api.Type("Quest_ChapterTableAccessor").Method("getName", typeof(uint));
        static readonly GameType Table = Api.Type("Quest_SectionTableAccessor");
        static readonly GameMethod stageName = Table.Method("getName", typeof(uint));
        static readonly GameMethod useTicket = Table.Method("getUseAutoTicket", typeof(uint));
        static readonly GameMethod playable = Api.Type("Pages.Frame.QuestTop.SelectAutoBattleWin.Body").Method("checkPlayableSection",
            Type.Type, Api.Type("WebApi.Decoder.CommonQuestSectionType").Type, typeof(bool));
        static readonly GameMethod normal = Table.Method("getNormal", typeof(uint));
        static readonly GameMethod hash = Api.Type("StrId").Method("cnv", typeof(string));
        static readonly GameType LevelTable = Api.Type("Quest_LevelTableAccessor");
        static readonly GameMethod[] goals = Enumerable.Range(1, 3).Select(i => LevelTable.Method("getStageMission" + i, typeof(uint))).ToArray();
        static readonly GameMethod message = Api.Type("Configs").Method("getMessageStr", typeof(string));
        static readonly GameType Conditions = Api.Type("Stage_MissionTableAccessor");
        static readonly GameMember conditions = Conditions.Table();
        static readonly GameMethod conditionName = Conditions.Method("getName", typeof(uint));

        public uint Id;
        public int Group, Level, Status, Weapon;
        public long Expires;
        public bool OpenNow, CanDelegate;
        public bool Unfinished => Status == 0 || Status == 1;
        public bool Available(long now) => OpenNow && Unfinished && (Expires == 0 || Expires > now);
        public string Missing = "";
        public string Difficulty => new[] { "", "EASY", "NORMAL", "HARD", "V-HARD" }[Level];
        public static string Label(int group) => new[] { "", "金币", "能量", "解析电池" }[group];
        public static string Gun(int gun) => new[] { "", "步枪", "火箭筒", "双枪", "狙击枪" }[gun];
        public static bool OnChapters => Chapter.Is(GameState.SubPage);
        public static bool OnStages => Section.Is(GameState.SubPage);
        public static Component AutoButton() => autoButton.Get<Component>(GameState.SubPage);
        static Component List() => chapterList.Get<Component>(GameState.SubPage);

        public static IEnumerator Open()
        {
            yield return Quest.Open();
            // 只记录当前任务页的调查入口状态，不进入调查或选择地图。
            var frontier = Peek.Get<Component>(GameState.SubPage, "toFrontierButton_");
            if (frontier) Log.Info("调查入口" + (Ui.Enabled(frontier) ? "可用" : "当前不可用") + "，未进入");
            if (!Ui.Enabled(open.Get<Component>(GameState.SubPage))) throw TaskEnd.Locked("活动入口未开放，请先推进主线");
            yield return Ui.Click("打开特别任务", () => open.Get<Component>(GameState.SubPage), () => Chapter.Is(GameState.SubPage));
            yield return Quest.Settle(true);
        }

        static int ChapterGroup(object c)
        {
            var key = chapId.Get<uint>(c);
            if (key == 0 || folder.Get<bool>(c) || locked.Get<bool>(c) || Peek.Get<bool>(c, "isFrontier") || Peek.Get<bool>(c, "isLvSelFrontier")) return 0;
            var name = chapterName.Call<string>(chapters.Get(events.Get()), key);
            return Enumerable.Range(1, 3).FirstOrDefault(i => name == $"SINGLE_EVENT_MSG_NAME_CHAP_{i:000}");
        }

        public static List<int> Groups() => ScrollList.Items(List()).Select(ChapterGroup).Where(i => i != 0).Distinct().ToList();

        public static IEnumerator Enter(int group)
        {
            yield return ScrollList.Tap("打开" + Label(group), List, x => ChapterGroup(x) == group, () => OnStages);
            yield return Quest.Settle(true);
        }

        public static IEnumerator OpenStage(uint key, Func<bool> ready) =>
            ScrollList.Tap("选择曜日普通关卡", () => stageList.Get<Component>(GameState.SubPage), x => id.Get<uint>(x) == key, ready);

        public static List<Weekday> Read(int group)
        {
            var table = sections.Get(events.Get());
            var result = new List<Weekday>();
            foreach (var item in ScrollList.Items(stageList.Get(GameState.SubPage)))
            {
                var key = id.Get<uint>(item);
                var name = stageName.Call<string>(table, key);
                int level = Enumerable.Range(1, 4).FirstOrDefault(n => name == $"SINGLE_EVENT_MSG_NAME_SEC_{group:000}_{n:00}");
                int state = Convert.ToInt32(status.Get(item));
                if (key == 0 || level == 0 || state < 0 || state > 4 || result.Any(x => x.Level == level || x.Id == key))
                    throw TaskEnd.Blocked("曜日关卡或状态异常，未继续出击：" + name + "/" + state);
                var openNow = !future.Get<bool>(item) && kind.Get(item)?.ToString() == "Battle";
                if (!openNow && state != 2 && state != 3)
                {
                    result.Add(new Weekday { Group = group, Id = key, Level = level, Status = state, Expires = expires.Get<long>(item) });
                    continue;
                }
                uint levelId = hash.Call<uint>(null, normal.Call<string>(table, key));
                var requirement = goals[0].Call<uint>(levels.Get(events.Get()), levelId);
                var condition = conditionName.Call<string>(conditions.Get(), requirement);
                int gun = Enumerable.Range(1, 4).FirstOrDefault(n => condition == $"STMS_MSG_040_002_{n:00}");
                Log.Info($"{Label(group)} {level} 状态 {state}，武器条件 {condition}");
                var missing = "";
                if (state == 2)
                {
                    var achieved = stars.Get<IList<bool>>(levelData.Get(raw.Get(item)));
                    if (achieved != null && achieved.Count >= goals.Length)
                    {
                        var text = new List<string>();
                        for (var i = 0; i < goals.Length; i++)
                        {
                            if (achieved[i]) continue;
                            var goal = goals[i].Call<uint>(levels.Get(events.Get()), levelId);
                            var label = conditionName.Call<string>(conditions.Get(), goal);
                            text.Add(message.Call<string>(null, label)?.Replace("\n", " ") ?? $"第 {i + 1} 星");
                        }
                        if (text.Count > 0) missing = "（缺 " + string.Join("、", text) + "）";
                    }
                }
                var canDelegate = openNow && WeekdayPlan.TicketAllowed(useTicket.Call<byte>(table, key), state)
                    && playable.Call<bool>(null, events.Get(), raw.Get(item), false);
                result.Add(new Weekday
                {
                    Group = group, Id = key, Level = level, Status = state, Weapon = gun, Missing = missing,
                    OpenNow = openNow, Expires = expires.Get<long>(item), CanDelegate = canDelegate,
                });
            }
            if (result.Count != 4) throw TaskEnd.Blocked($"{Label(group)} 只识别到 {result.Count} 个难度，未继续出击");
            return result;
        }

        public static bool Confirmed(List<Weekday> picks, List<uint> cleared, int spent) =>
            spent > 0 && spent <= picks.Count && picks.Take(spent).All(x => cleared.Contains(x.Id))
            && !picks.Skip(spent).Any(x => cleared.Contains(x.Id));

        public static int BestParty(IList<PlayerParties> parties, List<DailyMission> missions, int current, int gun, bool change) =>
            Enumerable.Range(0, parties.Count).Where(i => (change || i == current) && parties[i].Has.Contains("2/" + gun))
                .OrderByDescending(i => missions.Count(m => m.Type == DailyMission.Kind.Weapon && m.Left > 0 && parties[i].Meets(m)))
                .ThenByDescending(i => missions.Count(m => m.Left > 0 && parties[i].Meets(m)))
                .ThenByDescending(i => i == current).DefaultIfEmpty(-1).First();
    }
}
