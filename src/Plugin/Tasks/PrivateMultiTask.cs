using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>只从曜日协力列表创建仅限 ID 的房间。每次回主页核对计数，绝不加入已有房间。</summary>
    public sealed class PrivateMultiTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("单人联机");
        static readonly GameType Top = api.Type("Pages.Frame.QuestTop.SubPages.UpdateTop.Main");
        static readonly GameMember chapters = Top.Member("holder_");
        static readonly GameType Sections = api.Type("Pages.Frame.QuestTop.SubPages.UpdateSecList.Main");
        static readonly GameMember stages = Sections.Member("holder_");
        static readonly GameType Chapter = api.Type("Pages.Frame.QuestTop.SubPages.UpdateTop.Holder.ElemInfo");
        static readonly GameMember chapId = Chapter.Member("chapId");
        static readonly GameMember questType = Chapter.Member("questType");
        static readonly GameMember table = api.Type("Pages.Frame.QuestTop.QuestType").Member("ChapTbl");
        static readonly GameMethod name = api.Type("Quest_ChapterTableAccessor").Method("getName", typeof(uint));
        static readonly GameType Stage = api.Type("Pages.Frame.QuestTop.SubPages.UpdateSecList.Holder.ElemInfo");
        static readonly GameMember stageId = Stage.Member("id");
        static readonly GameMember playable = Stage.Member("isPlayable");
        static readonly GameMember closed = Stage.Member("IsNotStart");
        static readonly GameMember level = Stage.Member("recomLv");
        static readonly GameType Rooms = api.Type("Common.RoomListWin.Body");
        static readonly GameMember create = Rooms.Member("createRoomButton_");
        static readonly GameType Config = api.Type("Pages.Frame.BattleRoom.RoomConfigWin.Body");
        static readonly GameMember access = Config.Member("entryLvBtn_");
        static readonly GameMember submit = Config.Member("submitBtn_");
        static readonly GameType Select = api.Type("Pages.Frame.BattleRoom.RoomConfigWin.SelectBtnLst");
        static readonly GameMember buttons = Select.Member("buttons_");
        static readonly GameMember index = Select.Member("Index");

        static readonly GameType Room = api.Type("Pages.Frame.BattleRoom.MainPage");
        static readonly GameMember joined = Room.Member("isJoined_");
        static readonly GameMember controller = Room.Member("BRCtrl");
        static readonly GameMember ready = Room.Member("submitBtn_");
        static readonly GameMember button = api.Type("Pages.Frame.BattleRoom.SubmitBtn").Member("body_");
        static readonly GameMember leave = Room.Member("roomOutButton_");
        static readonly GameMember dissolution = Room.Member("roomOutDialog_");
        static readonly GameType Controller = api.Type("Pages.Frame.BattleRoom.BattleRoomController");
        static readonly GameMember host = Controller.Member("IsRoomHost");
        static readonly GameMember section = Controller.Member("SectionId");
        static readonly GameMember setting = Controller.Member("RoomSetting");
        static readonly GameMember started = Controller.Member("IsReadyCheck");
        static readonly GameType Setting = api.Type("Pages.Frame.BattleRoom.RoomConfigWin.Body+Setting");
        static readonly GameMember range = Setting.Member("entryLvRange");
        static readonly GameMember random = Setting.Member("visRndMatch");
        static readonly GameMember friends = Setting.Member("visFrndMatch");
        static readonly GameType Server = api.Type("WebSocketServer");
        static readonly GameMember server = Server.Member("Instance");
        static readonly GameMember members = Server.Member("MemberList");
        static readonly GameMember connected = Server.Member("IsInRoom");
        static readonly GameType Battle = api.Type("Battle");
        static readonly GameMember online = Battle.Member("IsOnlineMode");
        static readonly GameType Result = api.Type("Pages.Frame.StageResult.SubPages.Multi.Main");
        static readonly GameMember next = Result.Member("nextButton_");
        static readonly GameType Reward = api.Type("Pages.Frame.StageResult.SubPages.Reward.Main");
        static readonly GameMember exit = Reward.Member("exitButton_");

        public override string Id => "private_multi";
        public override string Name => "单人联机";
        public override string Desc => "自建仅限 ID 房间，按每日进度补次数";
        public override bool DefaultOn => false;
        public override int Order => 85;
        public override float TimeoutSeconds => 3600;
        public override ApiGroup[] Needs => new[] { api, CapacityWarning.Api, DailyMission.Api, MissionWindow.Api, ScrollList.Api, Quest.Api, StoryTask.CombatApi };

        static Component Page => GameState.SubPage;
        static Component Current => Ui.Find(Room);
        static bool InRoom => Current && joined.Get<bool>(Current);
        static object Access => access.Get(Windows.Body(Config));
        static int AccessLevel => index.Get<int>(Access);
        static Component Chapters() => chapters.Get<Component>(Page);
        static Component Stages() => stages.Get<Component>(Page);

        public static bool Safe(int entry, bool visibleRandom, bool visibleFriends, bool owner, int count) =>
            entry == 2 && !visibleRandom && !visibleFriends && owner && count == 1;

        // 先用任务页判断是否还需出击。跨日、计数跳变或不一致时都要停，包括最后一场。
        public static bool Expected(DailyMission daily, int previous) =>
            daily != null && daily.Goal == 5 && daily.Left >= 0 && daily.Left <= 5
            && (daily.Status == 0 ? daily.Left > 0 : (daily.Status == 1 || daily.Status == 2) && daily.Left == 0)
            && (previous == -1 || previous - daily.Left == 1);

        static void Check(uint id)
        {
            if (!InRoom) throw TaskEnd.Blocked("未进入自建房间，已停手");
            var ctrl = controller.Get(Current);
            var cfg = setting.Get(ctrl);
            var socket = server.Get();
            if (cfg == null || section.Get<uint>(ctrl) != id || socket == null || !connected.Get<bool>(socket)
                || !Safe(range.Get<int>(cfg), random.Get<bool>(cfg), friends.Get<bool>(cfg), host.Get<bool>(ctrl), members.Get<IList>(socket)?.Count ?? 0))
                throw TaskEnd.Blocked("无法确认仅 ID、本人房主且只有一人，已停手。请检查房间");
        }

        static bool IsDaily(object chapter)
        {
            var key = chapId.Get<uint>(chapter);
            if (key == 0) return false;
            var label = name.Call<string>(table.Get(questType.Get(chapter)), key);
            return new[] { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" }.Any(day => label == "MULTI_QUEST_MSG_NAME_DAILY_" + day);
        }

        public override IEnumerator Run(TaskContext ctx)
        {
            if (!GameState.IsOpen("Multi")) throw TaskEnd.Maintenance("联机维护中");
            var window = new BattleWindow(ctx.Round);
            int first = -1, previous = -1;
            while (true)
            {
                window.Check();
                ctx.Step("读取每日联机次数");
                yield return MissionWindow.Open();
                var daily = DailyMission.From(MissionWindow.ReadDaily(ctx.Round)).SingleOrDefault(m => m.Type == DailyMission.Kind.Multi);
                yield return Windows.CloseAll();
                window.Check();
                if (daily == null) throw TaskEnd.Blocked("未识别到每日联机任务，没有创建房间");
                int left = daily.Left;
                if (!Expected(daily, previous)) throw TaskEnd.Blocked($"联机条件或进度异常，任务页显示还差 {left} 次，未继续出击");
                ctx.Info($"任务页确认联机 {5 - left}/5");
                if (first < 0) first = left;
                if (left == 0)
                {
                    ctx.Finish(first == 0 ? Outcome.Nothing : Outcome.Done, $"联机 5/5，已核对任务页，本轮补了 {first} 次");
                    yield break;
                }
                previous = left;
                ctx.Step($"第 {6-left}/5 次，打开曜日协力");
                yield return Ui.Click("打开联机", () => Home.Menu("tm_multi"), () => Top.Is(Page));
                yield return Quest.Settle(true);
                var target = ScrollList.Items(Chapters()).FirstOrDefault(IsDaily);
                if (target == null) throw TaskEnd.Blocked("没有找到曜日协力入口，没有参与匹配");
                yield return ScrollList.Tap("打开曜日协力", Chapters, x => x == target, () => Sections.Is(Page));
                yield return Quest.Settle();
                var stage = ScrollList.Items(Stages()).Where(x => playable.Get<bool>(x) && !closed.Get<bool>(x))
                    .OrderBy(x => level.Get<int>(x)).FirstOrDefault();
                if (stage == null) throw TaskEnd.Locked("曜日协力未开放");
                var id = stageId.Get<uint>(stage);
                ctx.Step($"打开推荐等级 {level.Get<int>(stage)} 的自建房入口");
                yield return ScrollList.Tap("打开房间列表", Stages, x => x == stage, () => Windows.Has(Rooms));
                yield return Ui.Click("打开创建房间", () => create.Get<Component>(Windows.Body(Rooms)), () => Windows.Has(Config));
                if (buttons.Get<Array>(Access).Length != 3) throw TaskEnd.Blocked("房间权限选项已变，未建房");
                if (AccessLevel != 2)
                    yield return Ui.Click("仅限 ID 搜索", () => (Component)buttons.Get<Array>(Access).GetValue(2), () => AccessLevel == 2);
                ctx.Step("仅限 ID 搜索，创建房间");
                yield return Ui.Click("创建私房", () => submit.Get<Component>(Windows.Body(Config)),
                    () => !Windows.Has(Config), once: true, beforePress: () =>
                    {
                        window.Check();
                        if (AccessLevel != 2) throw TaskEnd.Blocked("房间权限已变化，未创建房间");
                    });
                yield return Ui.Wait("进入自建房间", () => InRoom, 60);
                yield return Ui.WaitIdle();
                Check(id);
                ctx.Step($"第 {6-left}/5 次，确认仅限 ID、单人、自己是房主");
                void Validate() { window.Check(); Check(id); }
                yield return Ui.Click("单人准备", () => button.Get<Component>(ready.Get(Current)),
                    () => !InRoom || started.Get<bool>(controller.Get(Current)) || Windows.Top() != null, once: true, beforePress: Validate);
                if (Windows.Top() != null)
                {
                    yield return Ui.Wait("准备提示显示", () => Windows.Top()?.Ready == true);
                    var dialog = Windows.Top().Body;
                    var text = Windows.Text(dialog);
                    if (!ctx.Option("evenIfFull", true) || !CapacityWarning.Known(dialog))
                        throw TaskEnd.Blocked("准备时出现提示，未确认：" + text);
                    ctx.Warn("出击容量提示：" + text);
                    yield return Windows.ConfirmChecked("允许容量溢出", dialog, Validate);
                }
                yield return Ui.Wait("单人联机开始", () => Ui.Find(Battle), 120);
                yield return Fight(ctx);
                yield return Ui.Wait("返回自建房", () => InRoom, 60);
                yield return Ui.WaitIdle();
                Check(id);
                ctx.Step("解散自己的单人房间");
                yield return Ui.Click("解散", () => { Check(id); return leave.Get<Component>(Current); }, () => Windows.Has(Windows.Dialog));
                Check(id);
                var confirm = Windows.Top();
                if (confirm?.Frame != dissolution.Get<Component>(Current) || confirm?.Body == null)
                    throw TaskEnd.Blocked("未识别到解散本房间的确认框");
                yield return Windows.ConfirmChecked("解散单人房", confirm.Body, () => Check(id));
                yield return Ui.Wait("离开单人房", () => !InRoom, 60);
                yield return Home.Go(ctx);
            }
        }

        static IEnumerator Fight(TaskContext ctx)
        {
            ctx.Step("单人战斗，等待结算，不点续关");
            var since = Clock.Now;
            var turns = 0;
            while (!Result.Is(Page) && !Reward.Is(Page))
            {
                Runner.ThrowIfStopping();
                if (Clock.Now - since > 480) throw TaskEnd.Failed("8 分钟未看到联机结算，未重复开战");
                if (Ui.Find(Battle) is Component b && online.Get<bool>(b) && Windows.Top() == null && StoryTask.CanAct)
                {
                    if (members.Get<IList>(server.Get())?.Count != 1) throw TaskEnd.Blocked("无法确认场内只有本人，已停止操作");
                    yield return StoryTask.CombatTurn(++turns);
                }
                else yield return 0.3f;
            }
            ctx.Step("核对联机结算");
            while (!InRoom)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now - since > 640) throw TaskEnd.Failed("未能离开联机结算页");
                if (Windows.Top() != null) yield return Windows.CloseTop();
                else if (Result.Is(Page)) yield return Ui.Click("联机成绩", () => next.Get<Component>(Page), () => !Result.Is(Page) || Windows.Top() != null, timeout: 60);
                else if (Reward.Is(Page)) yield return Ui.Click("离开联机结算", () => exit.Get<Component>(Page), () => !Reward.Is(Page) || Windows.Top() != null, timeout: 60);
                else yield return 0.3f;
            }
        }
    }
}
