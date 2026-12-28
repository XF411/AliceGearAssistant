using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>登录、标题、下载这几个阶段。它们用的是另一套弹窗类，和游戏内不通用。</summary>
    public sealed class Pregame
    {
        public static readonly ApiGroup Api = new ApiGroup("标题和下载");

        static readonly GameType TitleUi = Api.Type("Title.TitleUI");
        static readonly GameMember titleStarted = TitleUi.Member("isStart_");
        static readonly GameMember titleButton = TitleUi.Member("screenBtn_");

        static readonly GameType Terms = Api.Type("Title.TermsWindow");
        static readonly GameType TermsPage = Api.Type("Title.TermsWebViewWindow");
        static readonly GameType Maintenance = Api.Type("Title.MaintenanceWindow");
        static readonly GameType Update = Api.Type("Title.VersionupWindow");
        static readonly GameMember updateLater = Update.Member("ngBtn_");
        static readonly GameType Install = Api.Type("InstallDialog");
        static readonly GameMember installYes = Install.Member("yesBtn_");
        static readonly GameMember installNo = Install.Member("noBtn_");
        static readonly GameType InstallScreen = Api.Type("InstallScreen");
        static readonly GameMember installPercent = InstallScreen.Member("Percentage");

        static readonly GameMember errorShown = Api.Type("GameRestarterDialog").Member("IsValid");
        static readonly GameType Restarter = Api.Type("GameRestarter");
        static readonly GameMember restarter = Restarter.Service();
        static readonly GameMember errorHappened = Restarter.Member("isError_");
        static readonly GameMember errorType = Restarter.Member("errorType_");

        /// <summary>
        /// 弹着全局报错框时返回该怎么结束，没有就是 null。这个框不是普通界面，点不到，按下去还可能退出游戏，所以不代点：
        /// 断线、登录过期这类重启游戏就能好的交给启动器，其余要人看。
        /// </summary>
        public static TaskEnd ErrorDialog()
        {
            if (!errorShown.Get<bool>()) return null;
            var r = restarter.Get() as Component;
            var type = r && errorHappened.Get<bool>(r) ? errorType.Get(r).ToString() : "";
            switch (type)
            {
                case "ServerMaintenance": return TaskEnd.Maintenance("服务器维护中");
                case "InvalidAccount": case "AccountResign": case "AccountIncident": case "IPAddressBlocking":
                    return TaskEnd.Blocked("账号异常（" + type + "），请看游戏画面上的说明");
                case "InvalidDeviceClock": case "ServerClockDiffLarge": return TaskEnd.Blocked("电脑时间不准，请校准后重试");
                case "lackOfDiskSpace": return TaskEnd.Blocked("磁盘空间不足");
                // 多半是数据换了版本要重新登录；真要更新时，重启后标题画面会再说，那里会停下
                case "InvalidSheetVer": return TaskEnd.NeedsRestart("游戏有更新，要从 DMM 重新启动");
                case "InvalidSession": return TaskEnd.NeedsRestart("登录已失效，要从 DMM 重新启动游戏");
                case "": return TaskEnd.NeedsRestart("游戏弹出了网络报错框");
                default: return TaskEnd.NeedsRestart("游戏弹出了报错框（" + type + "）");
            }
        }

        /// <summary>只能回标题的报错框。还能重试、继续战斗的网络弹窗不算。</summary>
        public static bool Dead => errorShown.Get<bool>() && restarter.Get() is Component r && r && errorHappened.Get<bool>(r);

        public static bool DownloadVisible => Windows.Has(Install);

        double since;
        string lastState;

        /// <summary>推进一小步。反复调用，直到进入 game 场景。</summary>
        public IEnumerator Step(TaskContext ctx)
        {
            var scene = GameState.Scene;
            var window = Windows.Top();
            var percent = scene == "install" ? Percent() : 0;
            // 场景、窗口、下载进度都 5 分钟没变，就是卡住了
            var state = scene + "/" + window?.BodyType + "/" + percent;
            if (state != lastState) { lastState = state; since = Clock.Now; }
            else if (Clock.Now - since > 300) throw TaskEnd.NeedsRestart($"停在{SceneName(scene)} 5 分钟没有进展");

            if (window != null)
            {
                if (window.Ready && window.Body) yield return Handle(ctx, window);
                else yield return 0.3f;
            }
            else if (scene == "title" && TitleReady)
            {
                ctx.Step("标题画面：点击开始");
                yield return Ui.Click("点击开始", () => titleButton.Get<Component>(Ui.Find(TitleUi)), () => !TitleReady);
            }
            else
            {
                ctx.Step(scene == "install" ? $"载入资源 {percent / 10 * 10}%" : "等" + SceneName(scene));
                yield return 0.5f;
            }
        }

        static bool TitleReady
        {
            get
            {
                var ui = Ui.Find(TitleUi);
                return ui && titleStarted.Get<bool>(ui) && GameState.Scene == "title" && Windows.Top() == null && !GameState.Connecting;
            }
        }

        static int Percent()
        {
            var screen = Ui.Find(InstallScreen);
            return screen ? (int)installPercent.Get<float>(screen) : 0;
        }

        static IEnumerator Handle(TaskContext ctx, GameWindow w)
        {
            var body = w.Body;
            if (Terms.Is(body) || TermsPage.Is(body)) throw TaskEnd.Blocked("游戏要你同意服务条款，请自己看过再决定，本程序不会代点");
            if (Maintenance.Is(body)) throw TaskEnd.Maintenance("服务器维护中");
            if (Update.Is(body))
            {
                if (!Ui.Visible(updateLater.Get<Component>(body))) throw TaskEnd.Blocked("必须更新游戏，或账号正在别处登录，请看游戏画面处理");
                ctx.Warn("游戏提示有新版本，这次先不更新，请尽快从 DMM 更新");
                yield return Ui.Click("暂不更新", () => updateLater.Get<Component>(body), () => !Ui.Visible(body));
                yield break;
            }
            if (Install.Is(body))
            {
                // 问“要不要现在全部下载”时选否，用到再下；只有一个按钮的是必须下载的通知
                var full = ctx.Option("fullDownload", false);
                var no = installNo.Get<Component>(body);
                var button = !full && Ui.Visible(no) ? no : installYes.Get<Component>(body);
                ctx.Step("确认下载资源" + (full ? "（全部）" : "（只下必需的）"));
                yield return Ui.Click("确认下载", () => button, () => !Ui.Visible(body));
                yield break;
            }
            if (Windows.PregameDialog.Is(body))
            {
                var buttons = Windows.Buttons(body);
                if (buttons.Count != 1) throw TaskEnd.Blocked("标题阶段出现了需要选择的对话框，请看游戏画面处理");
                ctx.Info("关闭提示：" + Peek.Get<string>(Peek.Get<object>(body, "desc_"), "text"));
                yield return Ui.Click("关闭提示", () => buttons[0], () => !Ui.Visible(body));
                yield break;
            }
            throw TaskEnd.Blocked($"{SceneName(GameState.Scene)}出现了不认识的窗口（{w.BodyType}），请看游戏画面处理");
        }

        static string SceneName(string scene)
        {
            switch (scene)
            {
                case "login": return "登录阶段";
                case "title": return "标题画面";
                case "install": return "下载阶段";
                case "restart": return "返回标题";
                default: return "启动阶段";
            }
        }
    }
}
