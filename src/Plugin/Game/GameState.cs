using System;
using System.Collections;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

namespace AliceGearAssistant
{
    /// <summary>读游戏状态。只读，不改任何东西，也不看界面文字。</summary>
    public static class GameState
    {
        public static readonly ApiGroup Api = new ApiGroup("页面和账号数据");

        static readonly GameType UserStatus = Api.Type("UserStatus");
        static readonly GameMember userStatus = UserStatus.Singleton();
        static readonly GameMember resource = UserStatus.Member("resource");

        static readonly GameMember gem = Api.Type("UserData.Resource").Member("Gem");
        static readonly GameMember tutorial = UserStatus.Member("tutorialData");
        static readonly GameType TutorialData = Api.Type("UserData.TutorialData");
        static readonly GameMember mainProgress = TutorialData.Member("CurMainProg");
        static readonly GameMethod finishedFlag = TutorialData.Method("isFinishedFlag", typeof(string));
        static readonly GameType Progress = Api.Type("UserData.TutorialData+IProgInfo");
        static readonly GameMember nextProgress = Progress.Member("Next");
        static readonly GameMember stepIndex = Progress.Member("StepIdx");

        static readonly GameType Suppression = Api.Type("Common.Suppression");
        static readonly GameMember suppression = Suppression.Service();
        static readonly GameType SuppressionMode = Api.Type("Common.Suppression+Mode");
        static readonly GameMethod isEnable = Suppression.Method("isEnable", SuppressionMode.Type);
        static readonly GameMember serverTime = Api.Type("Timer.ServerClock").Member("CurrentJP");

        static readonly GameMember pageRoots = Api.Type("Pages.PageRoot").Member("AllPageRoots");
        static readonly GameType PageBase = Api.Type("Pages.PageBase");
        static readonly GameMember childPages = PageBase.Member("ChildPages");
        static readonly GameMember pageStart = PageBase.Member("StartTime");
        static readonly GameType SubPageRoot = Api.Type("Common.PageLayout.SubPageRootBase");
        static readonly GameMember subPage = SubPageRoot.Member("currentSubPage_");

        static readonly GameMember sceneChanging = Api.Type("SceneChanger").Member("IsRunning");
        static readonly GameMember pageChanging = Api.Type("Pages.FramePageController").Member("IsTrans");
        static readonly GameType LoadingEffect = Api.Type("Common.LoadingEffect");
        static readonly GameMember loadingEffect = LoadingEffect.Service();
        static readonly GameMember effects = LoadingEffect.Member("effects_");
        static readonly GameType TransitionFade = Api.Type("Common.UniversalFader.TransitionFade");
        static readonly GameMember transitionFade = TransitionFade.Singleton();
        static readonly GameMember fader = TransitionFade.Member("Fader");
        static readonly GameType Fader = Api.Type("Common.UniversalFader.UniversalFader");
        static readonly GameMember faderRunning = Fader.Member("IsRunning");
        static readonly GameMember faderClosed = Fader.Member("CurrentTarget");

        static readonly GameMember battle = Api.Type("Battle").Member("Instance");

        /// <summary>login、title、install、game、restart。</summary>
        public static string Scene => SceneManager.GetActiveScene().name;

        /// <summary>账号数据已经从服务器取到。</summary>
        public static bool LoggedIn => MainProgress != null;

        static object Tutorial { get { var s = userStatus.Get(); return s == null ? null : tutorial.Get(s); } }
        static object MainProgress { get { var t = Tutorial; return t == null ? null : mainProgress.Get(t); } }

        /// <summary>付费货币（カラット，免费和付费合计）。没登录时是 null。</summary>
        public static long? Gem => LoggedIn ? gem.Get<long>(resource.Get(userStatus.Get())) : (long?)null;

        public static bool MainTutorialDone => LoggedIn && nextProgress.Get(MainProgress) == null;

        /// <summary>主教程步号，做完是 100000。</summary>
        public static long MainTutorialStep => LoggedIn ? stepIndex.Get<long>(MainProgress) : 0;

        /// <summary>功能标志是否完成，例如 analyze_unlock、multi_welcome。</summary>
        public static bool Flag(string name) => LoggedIn && finishedFlag.Call<bool>(Tutorial, name);

        /// <summary>官方有没有把这个功能关掉维护。名字见游戏的 Suppression.Mode，例如 Gacha、Analyze、GearShop。</summary>
        public static bool IsOpen(string mode)
        {
            var s = suppression.Get();
            return GameMember.Dead(s) || isEnable.Call<bool>(s, Enum.Parse(SuppressionMode.Type, mode));
        }

        /// <summary>服务器时间，日本时区。还没连上服务器时是 null。</summary>
        public static DateTimeOffset? ServerTime
        {
            get
            {
                try { return serverTime.Get<DateTimeOffset>(); }
                catch (TargetInvocationException) { return null; }
            }
        }

        /// <summary>登录奖励和商店的一天：日本时间 15:00 换日。每日任务不一样，是 0:00 到期。</summary>
        public static DateTime BusinessDay(DateTimeOffset t) => t.ToOffset(TimeSpan.FromHours(9)).AddHours(-15).Date;

        /// <summary>最里层的当前页面，没有就是 null。</summary>
        public static Component Page
        {
            get
            {
                Component page = null;
                var level = pageRoots.Get() as IEnumerable;
                while (level != null)
                {
                    Component last = null;
                    foreach (var p in level) if (p is Component c && c) last = c;
                    if (last == null) break;
                    page = last;
                    level = childPages.Get(page) as IEnumerable;
                }
                return page;
            }
        }

        /// <summary>页面类名，例如 Pages.Frame.HomeTop.MainPage；有子页时后面接“ / 子页类名”。</summary>
        public static string PageName
        {
            get
            {
                var page = Page;
                if (!page) return "";
                var sub = SubPage;
                return page.GetType().FullName + (sub ? " / " + sub.GetType().FullName : "");
            }
        }

        /// <summary>当前子页，例如任务页里的关卡列表；没有就是 null。</summary>
        public static Component SubPage
        {
            get
            {
                var root = Ui.Find(SubPageRoot);
                return root ? subPage.Get(root) as Component : null;
            }
        }

        /// <summary>正在进行的战斗，没有就是 null。从载入到回结算页一直是同一个；它在的时候没有任何页面。</summary>
        public static Component Battle => battle.Get() is Component b && b ? b : null;

        /// <summary>页面是什么时候进的（本机时钟）。</summary>
        public static DateTimeOffset PageStart(Component page) => pageStart.Get<DateTimeOffset>(page);

        /// <summary>现在不能点的原因；可以点就是 null。</summary>
        public static string BusyReason
        {
            get
            {
                var es = EventSystem.current;
                if (!es || !es.isActiveAndEnabled) return "游戏在加载，暂时不接受操作";
                if (sceneChanging.Get<bool>()) return "正在切换场景";
                // 必需资源下载窗会在游戏页面切换期间等待用户确认，仍由 Ui 核对弹窗与按钮命中。
                if (Scene == "install" && Pregame.DownloadVisible) return Connecting ? "正在和服务器通信" : null;
                if (pageChanging.Get<bool>()) return "正在切换页面";
                if (Connecting) return "正在和服务器通信";
                var fade = transitionFade.Get();
                var f = fade == null ? null : fader.Get(fade) as Component;
                if (f && (faderClosed.Get<bool>(f) || faderRunning.Get<bool>(f))) return "正在切换页面";
                return null;
            }
        }

        /// <summary>转圈的通信、载入提示还在。</summary>
        public static bool Connecting
        {
            get
            {
                var effect = loadingEffect.Get() as Component;
                if (!effect || !(effects.Get(effect) is IDictionary all)) return false;
                foreach (var e in all.Values)
                    if (Peek.Get<int>(e, "CallCount") > 0) return true;
                return false;
            }
        }
    }
}
