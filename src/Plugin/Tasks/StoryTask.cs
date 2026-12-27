using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 推主线，给新号解锁功能用，默认关闭。从最早没过的关卡开始，一关一关往后打。
    /// 会顺着游戏自己的新手引导走。打输了只重来一次，再输就放弃并停下，绝不点续关。
    /// </summary>
    public sealed class StoryTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("推主线");

        static readonly GameType Part = api.Type("Pages.Frame.QuestTop.SubPages.StoryTop.Holder.ElemInfo");
        static readonly GameMember partId = Part.Member("id");
        static readonly GameMember partStatus = Part.Member("playStatus");
        static readonly GameType Chapter = api.Type("Pages.Frame.QuestTop.SubPages.StoryChapList.Holder.ElemInfo");
        static readonly GameMember chapterId = Chapter.Member("chapId");
        static readonly GameMember chapterStatus = Chapter.Member("playStatus");
        static readonly GameMember chapterClosed = Chapter.Member("IsNotStart");
        static readonly GameMember chapterIsMap = Chapter.Member("isFrontier");
        static readonly GameMember chapterIsLevelMap = Chapter.Member("isLvSelFrontier");
        static readonly GameType Stage = api.Type("Pages.Frame.QuestTop.SubPages.StorySecList.Holder.ElemInfo");
        static readonly GameMember stageId = Stage.Member("id");
        static readonly GameMember stageStatus = Stage.Member("playStatus");
        static readonly GameMember stageClosed = Stage.Member("IsNotStart");
        static readonly GameMember stageKind = Stage.Member("SecType");
        static readonly GameMember stageDifficulty = Stage.Member("difficulty");
        static readonly GameType StageTable = api.Type("Story_Quest_SectionTableAccessor");
        static readonly GameMember stageTable = StageTable.Table();
        static readonly GameMethod stageKey = StageTable.Method("getId", typeof(uint));

        static readonly GameType Briefing = api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Main");
        static readonly GameMember submit = Briefing.Member("submitButton_");
        static readonly GameMember supporters = Briefing.Member("supporter_");
        static readonly GameType Supporters = api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Supporter.Body");
        static readonly GameMember supportersShown = Supporters.Member("visible_");
        static readonly GameMember supporterList = Supporters.Member("holder_");
        static readonly GameMember supporterInfo = api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Supporter.Holder.ElemInfo").Member("info");
        static readonly GameMember supporterPlayer = api.Type("Pages.Frame.QuestTop.SubPages.StoryBriefing.Supporter.Info").Member("support");
        static readonly GameType GearOver = api.Type("Pages.Frame.QuestTop.SubPages.GearOverWin.Body");

        static readonly GameType Layout = api.Type("Scenario.AliceLayoutComponents");
        static readonly GameMember touchArea = Layout.Member("Collider");
        static readonly GameMember footer = Layout.Member("Footer");
        static readonly GameMember skipStory = api.Type("Scenario.LayoutFooter").Member("SkipButton");
        static readonly GameType Choices = api.Type("Script.CommandSelector");
        static readonly GameMember choiceButtons = Choices.Member("buttonList_");
        static readonly GameType ImageChoices = api.Type("Scenario.CustomCommandSelector");
        static readonly GameMember imageChoices = ImageChoices.Member("commandList_");
        static readonly GameMember imageButton = api.Type("Scenario.CustomCommandSelector+Command").Member("button");

        static readonly GameType Battle = api.Type("Battle");
        static readonly GameMember inAction = Battle.Member("IsInAction");
        static readonly GameMember inputOpen = Battle.Member("IsEnablePlayerInput");
        static readonly GameMember inDemo = Battle.Member("IsDemo");
        static readonly GameType BattleUi = api.Type("BattleUI.BattleUICtrl");
        static readonly GameMember skills = BattleUi.Member("skillButtonList");
        static readonly GameType Skill = api.Type("BattleUI.UISkillButton");
        static readonly GameMember skillReady = Skill.Member("IsEnableAction");
        static readonly GameMember skillButton = Skill.Member("button_");
        static readonly GameType Failed = api.Type("BattleUI.Fx.BattleFailed");
        static readonly GameMember retry = Failed.Member("retryBtn_");
        static readonly GameMember retire = Failed.Member("retireBtn_");
        static readonly GameType User = api.Type("UserStatus");
        static readonly GameMember user = User.Singleton();
        static readonly GameMember battleResult = User.Member("btlResult");
        static readonly GameMember isCleared = api.Type("BattleResult").Member("isCleared");

        /// <summary>2 是通关，3 是全部完成；关卡、章、部用的数字一样。</summary>
        static bool Cleared(GameMember status, object info) => Convert.ToInt32(status.Get(info)) is int s && (s == 2 || s == 3);

        public override string Id => "story";
        public override string Name => "推主线";
        public override string Desc => "解锁功能用，打不过只重来一次";
        public override int Order => 200;
        public override bool DefaultOn => false;
        /// <summary>主页有新功能引导时也要能开始，所以自己走到主页。</summary>
        public override bool StartsAtHome => false;
        public override float TimeoutSeconds => 4 * 3600;
        public override ApiGroup[] Needs => new[] { api, Quest.Api, ScrollList.Api, CapacityWarning.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            yield return Home.Login(ctx);
            if (!GameState.IsOpen("Quest")) throw TaskEnd.Maintenance("主线任务维护中");

            var goal = Math.Max(1, ctx.Option("stages", 10));
            var done = 0;
            var visited = new HashSet<uint>();
            var mapWaiting = false;
            uint openPart = 0, openChapter = 0, lastStage = 0;
            var waits = 0;
            while (done < goal)
            {
                yield return Quest.Settle(guides: true);
                var page = GameState.SubPage;

                if (Home.Current)
                {
                    ctx.Step("去主线任务");
                    // 引导可能晚一点才出来，点不了就回头再看
                    if (Ui.Clickable(Home.Menu("tm_story"))) { waits = 0; yield return Quest.Open(); }
                    else if (++waits > 30) throw TaskEnd.Failed("主页的任务按钮一直点不了");
                    else yield return 0.5f;
                }
                else if (Ui.Find(Layout)) yield return WatchStory(ctx);
                else if (Quest.StagePage.Is(page))
                {
                    var stage = Quest.Stages().LastOrDefault(s => !stageClosed.Get<bool>(s) && !Cleared(stageStatus, s));
                    if (stage == null) { visited.Add(openChapter); yield return Quest.Back(); continue; }
                    var id = stageId.Get<uint>(stage);
                    if (id == lastStage) throw TaskEnd.Failed("刚过完的关卡没有记成通关，停下来避免重复打");
                    lastStage = id;
                    yield return Play(ctx, stage, done + 1, goal);
                    done++;
                    // 过了一关可能开出新的章
                    visited.Clear();
                }
                else if (Quest.ChapterPage.Is(page))
                {
                    var open = Quest.Chapters().Where(c => !chapterClosed.Get<bool>(c) && !Cleared(chapterStatus, c) && !visited.Contains(chapterId.Get<uint>(c))).ToList();
                    mapWaiting |= open.Any(c => chapterIsMap.Get<bool>(c));
                    var chapter = open.LastOrDefault(c => !chapterIsMap.Get<bool>(c) && !chapterIsLevelMap.Get<bool>(c));
                    if (chapter == null) { visited.Add(openPart); yield return Quest.Back(); continue; }
                    openChapter = chapterId.Get<uint>(chapter);
                    ctx.Step("找下一关");
                    yield return Quest.OpenChapter(chapter);
                }
                else if (Quest.PartPage.Is(page))
                {
                    var part = Quest.Parts().LastOrDefault(p => !Cleared(partStatus, p) && !visited.Contains(partId.Get<uint>(p)));
                    if (part == null) break;
                    openPart = partId.Get<uint>(part);
                    yield return Quest.OpenPart(part);
                }
                else yield return Home.Go(ctx);
            }

            var map = mapWaiting ? "；主线里有調査任務要手动打" : "";
            if (done > 0) ctx.Finish(Outcome.Done, $"推了 {done} 关" + (done < goal ? "，现在开放的都过了" : "") + map);
            else if (mapWaiting) ctx.Finish(Outcome.Blocked, "剩下的是調査任務，要手动打");
            else ctx.Finish(Outcome.Nothing, "现在开放的主线都过了");
        }

        static IEnumerator Play(TaskContext ctx, object stage, int number, int goal)
        {
            var name = stageKey.Call<string>(stageTable.Get(), stageId.Get<uint>(stage));
            ctx.Step($"第 {number}/{goal} 关：{name}");
            switch (stageKind.Get(stage).ToString())
            {
                case "Scenario":
                    yield return Quest.TapStage(stage, () => Ui.Find(Layout));
                    yield return WatchStory(ctx);
                    yield break;
                case "Battle":
                    if (Convert.ToInt32(stageDifficulty.Get(stage)) != 0) throw TaskEnd.Blocked("关卡列表现在是困难难度，请先切回普通");
                    yield return Quest.TapStage(stage, () => Briefing.Is(GameState.SubPage));
                    yield return Quest.Settle();
                    yield return Depart(ctx);
                    yield return Fight(ctx, name);
                    yield break;
                default:
                    throw TaskEnd.Blocked($"{name} 是问答或小游戏，请手动过");
            }
        }

        // ───── 剧情 ─────

        static IEnumerator WatchStory(TaskContext ctx)
        {
            ctx.Step("过剧情");
            var skip = ctx.Option("skipStory", true);
            double start = Clock.Now, seen = Clock.Now;
            // 两段剧情之间会黑一下，2 秒没有才算放完
            while (Clock.Now - seen < 2)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now - start > 1800) throw TaskEnd.Failed("剧情 30 分钟还没过完，可能停在小游戏里");
                var layout = Ui.Find(Layout);
                if (layout || GameState.BusyReason != null) seen = Clock.Now;
                if (!layout || GameState.BusyReason != null) { yield return 0.2f; continue; }

                Component SkipButton() => skipStory.Get<Component>(footer.Get(Ui.Find(Layout)));
                if (Windows.Top() != null) yield return Windows.CloseTop();
                else if (Choice() is Component choice) yield return Ui.Click("选第一个选项", () => choice, () => !Ui.Clickable(choice));
                else if (skip && Ui.Clickable(SkipButton())) yield return Ui.Click("跳过剧情", SkipButton, () => !Ui.Clickable(SkipButton()));
                else
                {
                    var point = new Vector2(Screen.width * 0.5f, Screen.height * 0.35f);
                    var hit = Ui.TopAt(point);
                    var area = touchArea.Get<Component>(layout);
                    if (hit && area && hit.transform.IsChildOf(area.transform)) yield return Ui.TapPoint(point);
                    yield return 0.4f;
                }
            }
        }

        /// <summary>剧情里现在能点的第一个选项，没有就是 null。</summary>
        static Component Choice() =>
            Ui.FindAll(Choices).SelectMany(s => choiceButtons.Get<IEnumerable>(s).Cast<Component>())
                .Concat(Ui.FindAll(ImageChoices).SelectMany(s => imageChoices.Get<IEnumerable>(s).Cast<object>()).Select(c => imageButton.Get<Component>(c)))
                .FirstOrDefault(Ui.Clickable);

        // ───── 战斗 ─────

        internal static IEnumerator SelectSupporter(bool highest = false)
        {
            Component Panel() => supporters.Get<Component>(GameState.SubPage);
            if (supportersShown.Get<bool>(Panel()))
            {
                // 优先带别的玩家的角色，她会自己打
                var all = ScrollList.Items(supporterList.Get(Panel()));
                if (highest) all = all.OrderByDescending(s => supporterInfo.Get(s) == null ? 0 : WeekdayBattle.Level(supporterPlayer.Get(supporterInfo.Get(s)))).ToList();
                var pick = all.FirstOrDefault(s => supporterInfo.Get(s) != null && supporterPlayer.Get(supporterInfo.Get(s)) != null)
                    ?? all.FirstOrDefault(s => supporterInfo.Get(s) != null) ?? all.FirstOrDefault();
                if (pick == null) throw TaskEnd.Blocked("没有找到可用的支援选项，未出击");
                yield return ScrollList.Tap("选支援者", () => supporterList.Get<Component>(Panel()), s => s == pick, () => !supportersShown.Get<bool>(Panel()));
                yield return 0.5f;
            }
        }

        static IEnumerator Depart(TaskContext ctx)
        {
            yield return SelectSupporter();
            bool Left() => Ui.Find(Battle) || !Briefing.Is(GameState.SubPage);
            yield return Ui.Click("出击", () => submit.Get<Component>(GameState.SubPage), () => Windows.Top() != null || Left(), once: true);
            while (!Left())
            {
                yield return Ui.Wait("出击确认窗", () => Left() || Windows.Top()?.Ready == true, 120);
                if (Left()) break;
                if (Windows.Has(GearOver)) throw TaskEnd.Blocked("装备超过持有上限，不能出击，请先整理装备");
                var dialog = Windows.Body(Windows.Dialog);
                if (!CapacityWarning.Known(dialog)) throw TaskEnd.Blocked("出击前出现了不认识的窗口，未确认：" + Windows.Top()?.BodyType);
                ctx.Warn("出击前的提示：" + Windows.Text(dialog));
                yield return Windows.ConfirmChecked("出击", dialog, null);
                yield return Ui.Wait("进入战斗", () => Left() || Windows.Top() != null, 120);
            }
        }

        static IEnumerator Fight(TaskContext ctx, string name)
        {
            yield return Ui.Wait("战斗载入", () => Ui.Find(Battle) || Quest.OnResult, 180);
            ctx.Step("战斗：" + name);
            double start = Clock.Now, acted = Clock.Now;
            var retried = false;
            for (var turn = 0; !Quest.OnResult;)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now - start > 1500) throw TaskEnd.Failed(name + " 打了 25 分钟还没完");
                // 战斗中途弹的教学图、提示，不关掉打不下去；续关窗也只会点取消
                if (Windows.Top() != null) { yield return Windows.CloseTop(); continue; }
                if (Ui.Find(Failed) is Component window)
                {
                    // 没通关过的主线，重来时游戏会把敌人减半。旁边的续关要花付费货币，在禁止名单里
                    var what = retried ? "放弃这一关" : "重来一次";
                    ctx.Step("打输了，" + what);
                    yield return Ui.Click(what, () => (retried ? retire : retry).Get<Component>(window), () => Windows.Has(Windows.Dialog));
                    yield return Windows.Answer(what, true);
                    yield return Ui.Wait("失败窗关闭", () => !Ui.Visible(window), 60);
                    retried = true;
                    continue;
                }
                if (!(Blank() is Vector2 blank)) { yield return 0.3f; continue; }
                if (!CanAct)
                {
                    // 演出和载入时等着；等久了点一下，战斗里的对话要点才往下走
                    if (Clock.Now - acted > 4 && Ui.Find(Battle)) { yield return Ui.TapPoint(blank); acted = Clock.Now - 3; }
                    yield return 0.3f;
                    continue;
                }

                turn++;
                acted = Clock.Now;
                yield return CombatTurn(turn);
            }
            var won = isCleared.Get<bool>(battleResult.Get(user.Get()));
            yield return Quest.LeaveResult(ctx, guides: true);
            if (!won) throw TaskEnd.Failed(name + " 重来一次还是打不过，已经放弃。升级或换装备后再推");
        }

        /// <summary>轮到玩家操作。战斗刚载入时里面的东西还没建好，读不到就当不能操作。</summary>
        internal static ApiGroup CombatApi => api;

        internal static IEnumerator CombatTurn(int turn, bool single = false)
        {
            if (!(Blank() is Vector2 blank)) { yield return 0.2f; yield break; }
            for (var i = 0; i < (single ? 3 : 6) && CanAct && !Ui.TopAt(blank); i++)
            {
                yield return Ui.TapPoint(blank);
                yield return 0.1f;
            }
            var ready = ReadySkills();
            if (ready.Count > 0 && CanAct) yield return Ui.TapPoint(Ui.ScreenRect((RectTransform)ready[turn % ready.Count].transform).center, 0.08f);
            // 单人补关先使用装备技能，再叫出已选的支援角色。协力不走这个入口。
            if (single && CanAct && WeekdayBattle.SupportButton() is Component call)
            {
                yield return Ui.TapPoint(Ui.ScreenRect((RectTransform)call.transform).center, 0.1f);
                if (WeekdayBattle.SupportButton() == null) Log.Info("单人支援已响应");
            }
            // 单人连着横移几次再换边，避免立刻折返撞上上一波子弹。
            if ((single || turn % 5 == 0) && CanAct && !Ui.TopAt(blank))
            {
                bool right = single ? (turn - 1) / 3 % 2 == 0 : turn % 10 == 0;
                var delta = new Vector2(Screen.width * (right ? 0.09f : -0.09f), Screen.height * (single ? 0.04f : 0.03f));
                yield return Ui.Drag(blank, blank + delta, 0.15f, single ? 0.55f : 0.4f);
            }
        }

        internal static bool CanAct
        {
            get
            {
                try { return Ui.Find(Battle) is Component b && inAction.Get<bool>(b) && inputOpen.Get<bool>(b) && !inDemo.Get<bool>(b) && !Ui.Find(Failed); }
                catch (TargetInvocationException) { return false; }
            }
        }

        /// <summary>战场上没有界面盖着的一点。点在界面上不会开火。</summary>
        static Vector2? Blank()
        {
            foreach (var p in new[] { (0.6f, 0.55f), (0.5f, 0.6f), (0.4f, 0.55f), (0.5f, 0.45f), (0.7f, 0.6f), (0.3f, 0.6f) })
            {
                var point = new Vector2(Screen.width * p.Item1, Screen.height * p.Item2);
                if (!Ui.TopAt(point)) return point;
            }
            return null;
        }

        static List<Component> ReadySkills()
        {
            var ui = Ui.Find(BattleUi);
            return !ui ? new List<Component>() : skills.Get<IEnumerable>(ui).Cast<object>()
                .Where(s => !GameMember.Dead(s) && skillReady.Get<bool>(s)).Select(s => skillButton.Get<Component>(s)).Where(Ui.Clickable).ToList();
        }
    }
}
