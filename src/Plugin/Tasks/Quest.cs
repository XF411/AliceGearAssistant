using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>主线任务的三层页面（部、章、关卡）和打完后的结算页。自动战斗和推主线共用。</summary>
    public static class Quest
    {
        public static readonly ApiGroup Api = new ApiGroup("主线任务页");

        public static readonly GameType PartPage = Api.Type("Pages.Frame.QuestTop.SubPages.StoryTop.Main");
        static readonly GameMember partList = PartPage.Member("holder_");
        static readonly GameMember partIndex = PartPage.Member("pageIndex_");
        static readonly GameMember newerPart = PartPage.Member("toNextButton_");
        static readonly GameMember olderPart = PartPage.Member("toPrevButton_");
        static readonly GameMember partMoving = Api.Type("Pages.Frame.QuestTop.SubPages.StoryTop.Holder.ScrollHolder").Member("IsSnapping");
        public static readonly GameType ChapterPage = Api.Type("Pages.Frame.QuestTop.SubPages.StoryChapList.Main");
        static readonly GameMember chapterList = ChapterPage.Member("holder_");
        public static readonly GameType StagePage = Api.Type("Pages.Frame.QuestTop.SubPages.StorySecList.Main");
        static readonly GameMember stageList = StagePage.Member("holder_");
        static readonly GameType Footer = Api.Type("Common.PageLayout.PageFooter");
        static readonly GameMember footerBack = Footer.Member("backBtn_");

        static readonly GameType ScorePage = Api.Type("Pages.Frame.StageResult.SubPages.Single.Main");
        static readonly GameMember scoreNext = ScorePage.Member("nextButton_");
        static readonly GameType RewardPage = Api.Type("Pages.Frame.StageResult.SubPages.Reward.Main");
        static readonly GameMember rewardExit = RewardPage.Member("exitButton_");

        static Component Page => GameState.SubPage;

        // 三个列表都是新的在前
        public static List<object> Parts() => ScrollList.Items(partList.Get(Page));
        public static List<object> Chapters() => ScrollList.Items(chapterList.Get(Page));
        public static List<object> Stages() => ScrollList.Items(stageList.Get(Page));

        /// <summary>战斗销毁以后才会有结算页，还在打就不用去找。</summary>
        public static bool OnResult => !GameState.Battle && (ScorePage.Is(Page) || RewardPage.Is(Page));

        /// <summary>从主页打开主线任务。</summary>
        public static IEnumerator Open()
        {
            yield return Ui.Click("打开任务", () => Home.Menu("tm_story"), () => PartPage.Is(Page));
            yield return Settle();
        }

        public static IEnumerator OpenPart(object part)
        {
            int At() => partIndex.Get<int>(Page);
            var target = Parts().IndexOf(part);
            while (At() != target)
            {
                var before = At();
                yield return Ui.Click("翻到别的部", () => (target > before ? olderPart : newerPart).Get<Component>(Page), () => At() != before);
                yield return Ui.Wait("翻页停稳", () => !partMoving.Get<bool>(partList.Get(Page)));
            }
            yield return ScrollList.Tap("打开这一部", () => partList.Get<Component>(Page), p => p == part, () => ChapterPage.Is(Page));
            yield return Settle();
        }

        public static IEnumerator OpenChapter(object chapter)
        {
            yield return ScrollList.Tap("打开这一章", () => chapterList.Get<Component>(Page), c => c == chapter, () => StagePage.Is(Page));
            yield return Settle();
        }

        public static IEnumerator TapStage(object stage, Func<bool> done) =>
            ScrollList.Tap("选关卡", () => stageList.Get<Component>(Page), s => s == stage, done);

        /// <summary>页脚的返回，回到上一层列表。</summary>
        public static IEnumerator Back()
        {
            var from = Page.GetType();
            yield return Ui.Click("返回上一层", () => Ui.FindAll(Footer).Select(f => footerBack.Get<Component>(f)).FirstOrDefault(Ui.Clickable), () => Page && Page.GetType() != from);
            yield return Settle();
        }

        /// <summary>等页面安静下来：弹窗都关掉，并且 1.5 秒没有新的。guides 为真时顺着新手引导走完。</summary>
        public static IEnumerator Settle(bool guides = false)
        {
            double since = Clock.Now, guided = double.MinValue;
            for (var steps = 0; Clock.Now - since < (guides ? 2.5 : 1.5);)
            {
                Runner.ThrowIfStopping();
                if (GameState.BusyReason != null) { yield return 0.2f; since = Clock.Now; }
                else if (guides && Guide.Active)
                {
                    if (++steps > 120) throw TaskEnd.Blocked("新手引导走了很久都没走完，请手动完成");
                    yield return Guide.Step();
                    since = guided = Clock.Now;
                }
                else if (Windows.Top() != null)
                {
                    // 引导的两步之间会隔一两秒，这时开着的窗口下一步还要用，先别关
                    if (Clock.Now - guided > 3) yield return Windows.CloseTop(); else yield return 0.1f;
                    since = Clock.Now;
                }
                else yield return 0.1f;
            }
        }

        /// <summary>从结算页一路退回关卡列表。奖励和上限提示都关掉，“关注支援者”选不关注。</summary>
        public static IEnumerator LeaveResult(TaskContext ctx, bool guides = false, Func<bool> returned = null)
        {
            ctx.Step("退出结算");
            var limit = Clock.Now + 180;
            var guided = double.MinValue;
            while (!(returned?.Invoke() ?? StagePage.Is(Page)) || GameState.BusyReason != null)
            {
                Runner.ThrowIfStopping();
                if (Clock.Now > limit) throw TaskEnd.Failed("3 分钟没能退出结算页");
                // 新功能的引导会直接出现在结算页上（如第一次拿到贝壳时教解析），还会自己开窗口
                if (guides && Guide.Active)
                {
                    ctx.Step("跟着新手引导走");
                    yield return Guide.Step();
                    guided = Clock.Now;
                    limit = Clock.Now + 180;
                }
                else if (Clock.Now - guided < 3) yield return 0.1f;
                else if (Windows.Top() != null) yield return Windows.CloseTop();
                else if (GameState.BusyReason != null) yield return 0.2f;
                else if (ScorePage.Is(Page)) yield return Ui.Click("下一页", () => scoreNext.Get<Component>(Page), () => !ScorePage.Is(Page) || Windows.Top() != null);
                // 开箱动画放完之前按钮被盖着，会自己等
                else if (RewardPage.Is(Page)) yield return Ui.Click("离开结算", () => rewardExit.Get<Component>(Page), () => !RewardPage.Is(Page) || Windows.Top() != null, timeout: 60);
                else yield return 0.3f;
            }
            yield return Settle(guides);
        }
    }
}
