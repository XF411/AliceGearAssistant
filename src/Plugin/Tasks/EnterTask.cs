using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>从任何地方（标题、下载、别的页面、一堆弹窗）走到干净的主页。</summary>
    public sealed class EnterTask : DailyTask
    {
        public override string Id => "enter";
        public override string Name => "进主页";
        public override string Desc => "从启动走到主页，关掉弹窗。有条款、维护、强制更新会停下等你";
        public override int Order => 10;
        public override bool StartsAtHome => false;
        public override bool StopsRoundOnFailure => true;
        /// <summary>首次下载资源可能很久。</summary>
        public override float TimeoutSeconds => 1800;
        public override ApiGroup[] Needs => new[] { Pregame.Api, Home.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            var already = Home.Ready && !Home.Stale;
            yield return Home.Go(ctx);
            ctx.Round.ScoutAtHome = ScoutBalance.Read();
            ctx.Finish(Outcome.Done, already ? "本来就在主页" : "已进入主页");
        }
    }

    /// <summary>主页的状态，和回主页的方法。</summary>
    public static class Home
    {
        public static readonly ApiGroup Api = new ApiGroup("主页");

        public static readonly GameType Page = Api.Type("Pages.Frame.HomeTop.MainPage");
        static readonly GameMember popupsRunning = Page.Member("IsWindowStrm");
        static readonly GameMember homeInfo = Page.Member("HomeInfo");
        static readonly GameMember blocker = Page.Member("collider_");
        static readonly GameMember menuRoot = Page.Member("MenuRoot");
        static readonly GameType MenuRoot = Api.Type("Pages.Frame.HomeTop.Menu.Root");
        static readonly GameMember topHeader = MenuRoot.Member("TopHeader");
        static readonly GameMember dressMode = MenuRoot.Member("DressMenuVis");
        static readonly GameMember dressMenu = MenuRoot.Member("dressMenu_");
        static readonly GameType TopHeader = Api.Type("Pages.Frame.HomeTop.Menu.TopHeader.Root");
        static readonly GameMember headerButton = Api.Type("Pages.Frame.HomeTop.Menu.TopHeader.DefBtn").Member("Body");
        static readonly GameType MenuButton = Api.Type("Pages.Frame.HomeTop.Menu.Button");
        static readonly GameMember menuButton = MenuButton.Member("button_");
        static readonly GameType Footer = Api.Type("Common.PageLayout.PageFooter");
        static readonly GameMember footerHome = Footer.Member("homeBtn_");
        static readonly GameType Battle = Api.Type("Battle");

        /// <summary>解锁标志、引导走完的标志、中文名。前者有后者没有时，主页会强制引导。</summary>
        static readonly string[][] guides =
        {
            new[] { "labo_top_unlock", "labo_top_welcome", "整备室" },
            new[] { "gacha_ssn_unlock", "gacha_ssn_welcome1", "招募" },
            new[] { "gear_tuning_shop_unlock", "gear_tuning_shop_guide", "ギアオク" },
            new[] { "tune_unlock", "tune_guide", "チューン" },
            new[] { "go_out_unlock", "go_out_guide", "おでかけ" },
            new[] { "analyze_unlock", "analyze_welcome", "解析" },
        };

        /// <summary>当前就在主页时返回主页，否则 null。</summary>
        public static Component Current => Page.Is(GameState.Page) ? GameState.Page : null;

        /// <summary>在主页，弹窗都走完了，菜单可以点。</summary>
        public static bool Ready
        {
            get
            {
                var home = Current;
                return home && GameState.BusyReason == null && !popupsRunning.Get<bool>(home) && homeInfo.Get(home) != null
                    && !blocker.Get<GameObject>(home).activeSelf && Windows.Top() == null && Ui.Clickable(Menu("tm_menu"));
            }
        }

        /// <summary>主页是上一个业务日进的。要重新进一次，才会发当天的登录奖励。</summary>
        public static bool Stale => Current && GameState.BusinessDay(GameState.PageStart(Current)) != GameState.BusinessDay(DateTimeOffset.Now);

        /// <summary>主页底部按钮：tm_story、tm_multi、tm_party、tm_analyze、tm_gacha、tm_menu。</summary>
        public static Component Menu(string name)
        {
            var item = Ui.FindAll(MenuButton).FirstOrDefault(b => b.name == "btn_" + name);
            return item ? menuButton.Get<Component>(item) : null;
        }

        /// <summary>主页顶部按钮，按字段名：missionBtn_、beginnerMissionBtn_、anotherGearShopBtn_、bingoBtn_。</summary>
        public static Component Header(string field)
        {
            var home = Current;
            var item = home ? Peek.Get<Component>(topHeader.Get(menuRoot.Get(home)), field) : null;
            return item ? headerButton.Get<Component>(item) : null;
        }

        /// <summary>从标题走到读完账号数据，并确认主教程做完了。已经登录就马上返回。</summary>
        public static IEnumerator Login(TaskContext ctx)
        {
            var gameSince = Clock.Now;
            var pregame = new Pregame();
            while (!GameState.LoggedIn)
            {
                Runner.ThrowIfStopping();
                if (GameState.Scene != "game") { yield return pregame.Step(ctx); gameSince = Clock.Now; continue; }
                ctx.Step("读取账号数据");
                if (Clock.Now - gameSince > 180) throw TaskEnd.NeedsRestart("进入游戏 3 分钟了还没读到账号数据");
                yield return 0.5f;
            }
            if (!GameState.MainTutorialDone)
                throw TaskEnd.Blocked($"主教程还没做完（第 {GameState.MainTutorialStep} 步），日常功能都没开放。请先手动做完");
        }

        /// <summary>走到干净的主页；走不到就抛 TaskEnd 说明原因。</summary>
        public static IEnumerator Go(TaskContext ctx)
        {
            var pageSince = Clock.Now;
            var lastPage = "";
            var follow = ctx.Option("followGuides", true);
            var guided = double.MinValue;
            var steps = 0;
            while (true)
            {
                Runner.ThrowIfStopping();
                var fresh = !GameState.LoggedIn;
                yield return Login(ctx);
                if (fresh) pageSince = Clock.Now;
                if (Ui.Find(Battle)) throw TaskEnd.Blocked("正在战斗中，等打完再运行");

                var page = GameState.PageName;
                if (page != lastPage) { lastPage = page; pageSince = Clock.Now; }

                // 新解锁功能的引导会挡住整个主页，跟着它走完；它自己开的窗口和页面先别关
                if (follow && GameState.BusyReason == null && Guide.Active)
                {
                    if (++steps > 150) throw TaskEnd.Blocked("新功能引导走了很久都没走完，请手动完成");
                    ctx.Step("跟着新功能引导走");
                    yield return Guide.Step();
                    guided = pageSince = Clock.Now;
                    continue;
                }
                if (Clock.Now - guided < 3) { yield return 0.1f; continue; }

                if (Windows.Top() != null)
                {
                    ctx.Step("关闭弹窗");
                    yield return Windows.CloseTop();
                    pageSince = Clock.Now;
                    continue;
                }
                if (Ready)
                {
                    if (!Stale) yield break;
                    // 游戏一直开着跨过了 15:00：去编成页转一圈，回来时服务器才会发当天的登录奖励
                    ctx.Step("已过每日刷新，重新进一次主页");
                    yield return Ui.Click("离开主页", () => Menu(GameState.IsOpen("Party") ? "tm_party" : "tm_story"), () => !Current);
                    continue;
                }
                if (GameState.BusyReason != null) ctx.Step("等游戏载入");
                else if (Current) yield return AtHome(ctx, Clock.Now - pageSince);
                else yield return Elsewhere(ctx, Clock.Now - pageSince);
                yield return 0.3f;
                if (Clock.Now - pageSince > 180) throw TaskEnd.NeedsRestart($"停在 {page} 3 分钟没有进展：{GameState.BusyReason ?? "菜单一直点不了"}");
            }
        }

        /// <summary>在主页但还不能操作：换装模式、新功能引导，或弹窗队列还在走。</summary>
        static IEnumerator AtHome(TaskContext ctx, double waited)
        {
            var home = Current;
            var menu = menuRoot.Get<Component>(home);
            if (dressMode.Get<bool>(menu))
            {
                ctx.Step("退出更衣室");
                yield return Ui.Click("退出更衣室", () => Ui.Child(dressMenu.Get<Component>(menu), "backButton"), () => !dressMode.Get<bool>(menu));
                yield break;
            }
            ctx.Step("等主页弹窗走完");
            if (waited < 10) yield break;
            var pending = guides.Where(g => GameState.Flag(g[0]) && !GameState.Flag(g[1])).Select(g => g[2]).ToArray();
            if (Guide.Active || (homeInfo.Get(home) == null && pending.Length > 0))
                throw TaskEnd.Blocked("主页有新功能引导在等操作，请手动走完" + (pending.Length > 0 ? "：" + string.Join("、", pending) : ""));
        }

        static IEnumerator Elsewhere(TaskContext ctx, double waited)
        {
            var button = Ui.FindAll(Footer).Select(f => footerHome.Get<Component>(f)).FirstOrDefault(Ui.Clickable);
            if (button)
            {
                ctx.Step("回主页");
                yield return Ui.Click("回主页", () => button, () => !button || Current);
                yield break;
            }
            if (waited > 30) throw TaskEnd.Blocked("停在 " + GameState.PageName + "，找不到能点的回主页按钮，请手动回主页");
        }
    }
}
