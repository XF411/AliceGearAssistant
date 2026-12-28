using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 补每日联机次数：自建仅限 ID 的房间，一个人从最高档连打，打够再解散、核对任务页。绝不加入已有房间，绝不点续关。
    ///
    /// 从游戏代码里核实过的（1.109.1）：
    /// 输赢看 UserStatus.btlResult.isCleared。这个对象一直是同一个，收到结算才换上新的 endBattle；没换就是没收到，不能把上一把的输赢当这一把的。
    /// 打完会带着 isAlreadyJoined 回到同一间房，客户端没有连开次数的限制。回来时会请求把准备状态和主状态归零，
    /// 但要等下一次同步才生效，准备按钮也要等上一把的对局编号清掉才亮。这之前按下去没有反应，所以先等状态归位。
    /// 房主在房间里 120 秒没动静（战斗和准备中不算）只会被标成离开：停止招人，盖一层要拖一下才消的遮罩，不会解散。连打的间隔只有几秒，碰不到。
    /// 关卡到期（换日）后回房间，游戏会自己退房。
    /// isPlayable 是说这个客户端版本认得这一关的数据，和玩家等级无关。recomLv 是关卡表里的推荐等级，曜日协力是 10、20、40、55 四档，最高档有三到四个区域，每个限时 300 秒。
    /// </summary>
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
        static readonly GameMember idle = Controller.Member("IsNotReady");
        static readonly GameMember departed = Controller.Member("IsEnded");
        static readonly GameType Setting = api.Type("Pages.Frame.BattleRoom.RoomConfigWin.Body+Setting");
        static readonly GameMember range = Setting.Member("entryLvRange");
        static readonly GameMember random = Setting.Member("visRndMatch");
        static readonly GameMember friends = Setting.Member("visFrndMatch");
        static readonly GameType Server = api.Type("WebSocketServer");
        static readonly GameMember server = Server.Member("Instance");
        static readonly GameMember members = Server.Member("MemberList");
        static readonly GameMember connected = Server.Member("IsInRoom");
        static readonly GameType User = api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember battleResult = User.Member("btlResult");
        static readonly GameMember cleared = api.Type("BattleResult").Member("isCleared");
        static readonly GameMember settled = api.Type("BattleResult").Member("endBattle");
        static readonly GameType Result = api.Type("Pages.Frame.StageResult.SubPages.Multi.Main");
        static readonly GameMember next = Result.Member("nextButton_");
        static readonly GameType Reward = api.Type("Pages.Frame.StageResult.SubPages.Reward.Main");
        static readonly GameMember exit = Reward.Member("exitButton_");

        public override string Id => "private_multi";
        public override string Name => "单人联机";
        public override string Desc => "自建仅限 ID 房间，从最高难度连打，补满每日次数";
        public override bool DefaultOn => false;
        public override int Order => 85;
        public override float TimeoutSeconds => 2 * 3600;
        public override ApiGroup[] Needs => new[] { api, CapacityWarning.Api, DailyMission.Api, MissionWindow.Api, ScrollList.Api, Quest.Api, Combat.Api };

        /// <summary>最高档四个区域，每个限时 300 秒，再加上过场。</summary>
        const double FightSeconds = 1500;

        static Component Page => GameState.SubPage;
        static Component Current => Ui.Find(Room);
        static bool InRoom => Current && joined.Get<bool>(Current);
        static object Access => access.Get(Windows.Body(Config));
        static int AccessLevel => index.Get<int>(Access);
        static Component Chapters() => chapters.Get<Component>(Page);
        static Component Stages() => stages.Get<Component>(Page);

        public static bool Safe(int entry, bool visibleRandom, bool visibleFriends, bool owner, int count) =>
            entry == 2 && !visibleRandom && !visibleFriends && owner && count == 1;

        /// <summary>任务页读到的是认得的样子：一共 5 次，还差的次数和达成状态对得上。</summary>
        public static bool Readable(DailyMission daily) =>
            daily != null && daily.Goal == 5 && daily.Left <= 5
            && (daily.Status == 0 ? daily.Left > 0 : (daily.Status == 1 || daily.Status == 2) && daily.Left == 0);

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
            int left = 0;
            uint room = 0;
            yield return ReadLeft(ctx, n => left = n);
            if (MultiPlan.AlreadyDone(left, window.NewDay)) { ctx.Finish(Outcome.Nothing, "联机 5/5，今天已经够了"); yield break; }
            var plan = new MultiPlan(left);
            ctx.Undo = () => Undo(ctx, room);
            while (true)
            {
                while (plan.More)
                {
                    yield return Create(ctx, plan, window, id => room = id);
                    bool again;
                    do
                    {
                        ctx.Step($"第 {plan.Fought + 1} 把，推荐等级 {plan.Level}，还差 {plan.Need} 次");
                        yield return Depart(ctx, room, window);
                        var won = false;
                        yield return Fight(ctx, plan.Fought + 1, x => won = x);
                        Check(room);
                        again = plan.Record(won);
                        ctx.Info($"第 {plan.Fought} 把{(won ? "赢了" : "输了")}" + (again || !plan.More ? "" : "，下一把降一档"));
                    } while (again);
                    yield return Dissolve(ctx, room);
                    room = 0;
                }
                yield return Home.Go(ctx);
                yield return ReadLeft(ctx, n => left = n);
                var score = $"联机 {5 - left}/5，打了 {plan.Fought} 把，输 {plan.Lost} 把";
                if (plan.Verify(left, window.NewDay)) { ctx.Finish(Outcome.Done, score + "，已核对任务页"); yield break; }
                if (plan.Stop != null) throw TaskEnd.Blocked(score + "。" + plan.Stop);
                ctx.Info(score + "，接着打剩下的");
            }
        }

        static IEnumerator ReadLeft(TaskContext ctx, Action<int> got)
        {
            ctx.Step("读取每日联机次数");
            yield return MissionWindow.Open();
            var daily = DailyMission.From(MissionWindow.ReadDaily(ctx.Round)).SingleOrDefault(m => m.Type == DailyMission.Kind.Multi);
            yield return Windows.CloseAll();
            if (daily == null) throw TaskEnd.Blocked("没认出每日联机任务，没有建房间");
            if (!Readable(daily)) throw TaskEnd.Blocked($"每日联机任务的条件或进度不对（{daily.Text}，还差 {daily.Left} 次），没有继续打");
            ctx.Info($"任务页：联机 {5 - daily.Left}/5");
            got(daily.Left);
        }

        /// <summary>选当天能打的最高一档，建一间仅限 ID 的房间。</summary>
        static IEnumerator Create(TaskContext ctx, MultiPlan plan, BattleWindow window, Action<uint> created)
        {
            yield return Home.Go(ctx);
            window.Check();
            ctx.Step("打开曜日协力");
            yield return Ui.Click("打开联机", () => Home.Menu("tm_multi"), () => Top.Is(Page));
            yield return Quest.Settle(true);
            var target = ScrollList.Items(Chapters()).FirstOrDefault(IsDaily);
            if (target == null) throw TaskEnd.Blocked("没有找到曜日协力入口，没有参与匹配");
            yield return ScrollList.Tap("打开曜日协力", Chapters, x => x == target, () => Sections.Is(Page));
            yield return Quest.Settle();
            var open = ScrollList.Items(Stages()).Where(x => playable.Get<bool>(x) && !closed.Get<bool>(x) && stageId.Get<uint>(x) != 0).ToList();
            if (!plan.Pick(open.Select(x => level.Get<int>(x)))) throw TaskEnd.Locked("曜日协力没有能打的关卡");
            var stage = open.First(x => level.Get<int>(x) == plan.Level);
            var id = stageId.Get<uint>(stage);
            ctx.Step($"建房间，推荐等级 {plan.Level}");
            yield return ScrollList.Tap("打开房间列表", Stages, x => x == stage, () => Windows.Has(Rooms));
            yield return Ui.Click("打开创建房间", () => create.Get<Component>(Windows.Body(Rooms)), () => Windows.Has(Config));
            if (buttons.Get<Array>(Access).Length != 3) throw TaskEnd.Blocked("房间权限选项已变，未建房");
            if (AccessLevel != 2)
                yield return Ui.Click("仅限 ID 搜索", () => (Component)buttons.Get<Array>(Access).GetValue(2), () => AccessLevel == 2);
            created(id);
            yield return Ui.Click("创建私房", () => submit.Get<Component>(Windows.Body(Config)),
                () => !Windows.Has(Config), once: true, beforePress: () =>
                {
                    window.Check();
                    if (AccessLevel != 2) throw TaskEnd.Blocked("房间权限已变化，未创建房间");
                });
            yield return Ui.Wait("进入自建房间", () => InRoom, 60);
            yield return Ui.WaitIdle();
        }

        /// <summary>在房间里按准备。只有自己一个人，按下就开打。</summary>
        static IEnumerator Depart(TaskContext ctx, uint id, BattleWindow window)
        {
            void Validate() { window.Check(); Check(id); }
            bool Waiting()
            {
                var ctrl = controller.Get(Current);
                return InRoom && idle.Get<bool>(ctrl) && !started.Get<bool>(ctrl) && !departed.Get<bool>(ctrl);
            }
            Validate();
            yield return Ui.Wait("房间回到待命", Waiting, 60);
            yield return Ui.Click("单人准备", () => button.Get<Component>(ready.Get(Current)),
                () => !InRoom || started.Get<bool>(controller.Get(Current)) || Windows.Top() != null, once: true, timeout: 60, beforePress: Validate);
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
            yield return Ui.Wait("单人联机开始", () => GameState.Battle, 120);
        }

        static object LastResult => battleResult.Get(user.Get());

        /// <summary>打完一把，回到自己的房间，报告输赢。</summary>
        static IEnumerator Fight(TaskContext ctx, int number, Action<bool> finished)
        {
            var before = settled.Get(LastResult);
            var since = Clock.Now;
            var turns = 0;
            while (GameState.Battle)
            {
                Runner.ThrowIfStopping();
                var minutes = (int)(Clock.Now - since) / 60;
                ctx.Step($"第 {number} 把战斗中" + (minutes > 0 ? $"，{minutes} 分钟" : "") + "，不点续关");
                if (Clock.Now - since > FightSeconds) throw TaskEnd.Failed("打了 25 分钟还没结束，已停手");
                if (Combat.CanAct && !Combat.Held)
                {
                    if (!Combat.Online || members.Get<IList>(server.Get())?.Count != 1) throw TaskEnd.Blocked("无法确认场内只有本人，已停止操作");
                    yield return Combat.Turn(++turns);
                }
                else if (Windows.Top() != null) yield return Windows.CloseTop();
                else yield return 0.3f;
            }
            ctx.Step("核对联机结算");
            yield return BackToRoom();
            if (settled.Get(LastResult) == before) throw TaskEnd.Failed("没有收到这一把的结算，已停手");
            finished(cleared.Get<bool>(LastResult));
        }

        /// <summary>翻过结算页，回到自己的房间，关掉奖励窗。结算页 30 秒不点也会自己回去。</summary>
        static IEnumerator BackToRoom()
        {
            var limit = Clock.Now + 160;
            while (!InRoom)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now > limit) throw TaskEnd.Failed("没能从联机结算回到房间");
                if (Windows.Top() != null) yield return Windows.CloseTop();
                else if (Result.Is(Page)) yield return Ui.Click("联机成绩", () => next.Get<Component>(Page), () => !Result.Is(Page) || Windows.Top() != null, timeout: 60);
                else if (Reward.Is(Page)) yield return Ui.Click("离开联机结算", () => exit.Get<Component>(Page), () => !Reward.Is(Page) || Windows.Top() != null, timeout: 60);
                else if (Top.Is(Page) || Sections.Is(Page) || Home.Current) throw TaskEnd.Failed("和联机房间断开了，这一把没有结果");
                else yield return 0.3f;
            }
            yield return Quest.Settle();
        }

        static IEnumerator Dissolve(TaskContext ctx, uint id)
        {
            ctx.Step("解散自己的房间");
            Check(id);
            yield return Ui.Click("解散", () => { Check(id); return leave.Get<Component>(Current); }, () => Windows.Has(Windows.Dialog));
            Check(id);
            var confirm = Windows.Top();
            if (confirm?.Frame != dissolution.Get<Component>(Current) || confirm?.Body == null)
                throw TaskEnd.Blocked("未识别到解散本房间的确认框");
            yield return Windows.ConfirmChecked("解散单人房", confirm.Body, () => Check(id));
            yield return Ui.Wait("离开单人房", () => !InRoom, 60);
        }

        /// <summary>收尾前先等刚点的建房或准备落定。等不到，或者已经开打，就报告要玩家自己做什么。</summary>
        public static IEnumerator Settle(Func<bool> fighting, Func<bool> loading, Action<string> cannot)
        {
            // 收尾一共 30 秒，留 10 秒给解散
            var limit = Clock.Now + 20;
            while (!fighting() && loading() && Clock.Now < limit) yield return 0.2f;
            if (fighting()) cannot("战斗还没打完，打完会回到你自己的房间，请到时手动解散");
            else if (loading()) cannot("停下时游戏还在载入，可能刚要开打，也可能刚建好房间。请回游戏看一眼，还在自己的房间里就手动解散");
        }

        /// <summary>中途结束时把自己的房间收拾掉。战斗里没有退出的办法，只能说清楚。id 是 0 就是没有建过，或者已经解散。</summary>
        static IEnumerator Undo(TaskContext ctx, uint id)
        {
            if (id == 0) yield break;
            // 按下准备以后，从房间到战斗出现，换页遮罩一直盖着
            yield return Settle(() => GameState.Battle, () => GameState.BusyReason != null || (Current && (!InRoom || started.Get<bool>(controller.Get(Current)))),
                why => ctx.UndoNote = "。" + why);
            if (ctx.UndoNote.Length > 0) yield break;
            if (Result.Is(Page) || Reward.Is(Page)) yield return BackToRoom();
            if (!InRoom) yield break;
            yield return Windows.CloseAll();
            yield return Dissolve(ctx, id);
            yield return Windows.CloseAll();
            ctx.UndoNote = "。自己建的房间已解散";
        }
    }
}
