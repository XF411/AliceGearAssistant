using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace AliceGearAssistant
{
    /// <summary>一个打开着的窗口。</summary>
    public sealed class GameWindow
    {
        /// <summary>外框：小窗、全屏窗或标题阶段的窗。登录奖励没有外框，和 Body 是同一个。</summary>
        public Component Frame;
        /// <summary>内容。它的类型决定这是什么窗；还没载入时是 null。</summary>
        public Component Body;
        /// <summary>开窗动画做完了。</summary>
        public bool Ready;

        public string BodyType => Body ? Body.GetType().FullName : "";
        public bool IsDanger => Body && SafetyRules.IsDangerWindow(BodyType, Body.name);

        /// <summary>关闭或取消按钮；没有就是 null。通用对话框请用 Windows.Close 和 Windows.Answer。</summary>
        public Component CloseButton
        {
            get
            {
                foreach (var name in new[] { "closeBtn_", "cancelBtn_", "cancelBuyBtn_", "noBtn_", "backBtn_", "close_", "closeButton_", "okBtn_" })
                    if (Peek.Get<Component>(Body, name) is Button b && Ui.Visible(b)) return b;
                return Peek.Get<Component>(Frame, "closeBtn_") is Button f && Ui.Visible(f) ? f : null;
            }
        }
    }

    /// <summary>窗口的查找、关闭和回答。判断是什么窗只看类型，不看文字。</summary>
    public static class Windows
    {
        public static readonly ApiGroup Api = new ApiGroup("窗口");

        static readonly GameType Small = Api.Type("Sub.UI.SimpleWindow.SimpleWindow");
        static readonly GameMember smallBody = Small.Member("Body");
        static readonly GameMember smallReady = Small.Member("IsCompletelyVisible");
        static readonly GameType Full = Api.Type("Common.FullscreenWindow.RootFrame");
        static readonly GameMember fullBody = Full.Member("Body");
        static readonly GameMember fullClosing = Full.Member("isClosing_");
        static readonly GameType Pregame = Api.Type("Title.ResourcesSimpleWindow");
        static readonly GameMember pregameBody = Pregame.Member("Body");
        static readonly GameMember pregameReady = Pregame.Member("IsCompletelyVisible");
        /// <summary>登录奖励直接挂在窗口层下，不属于上面三种。</summary>
        static readonly GameType[] Bare =
        {
            Api.Type("Common.LoginBonusWin.Body"), Api.Type("Common.LoginBonusWin.Simple.Body"), Api.Type("Common.LoginBonusWin.CountDown.Body"),
        };

        /// <summary>游戏内的通用对话框，“是/否”“确定”都是它。</summary>
        public static readonly GameType Dialog = Api.Type("Sub.UI.SimpleWindow.SimpleDialog");
        /// <summary>标题和下载阶段的通用对话框。</summary>
        public static readonly GameType PregameDialog = Api.Type("Title.ResourcesSimpleDialog");
        /// <summary>翻到最后一页才能关的图片提示。</summary>
        static readonly GameType[] Tips = { Api.Type("Common.TutorialTipsWin.Body"), Api.Type("Common.DateTipsWin.Body"), Api.Type("Common.SquareTipsWin.Body"), Api.Type("Common.AnotherGearShop.NewGearWin.Body") };

        /// <summary>招募点满 100 自动换券的动画，盖在招募点窗口上面，点任意处才结束。</summary>
        static readonly GameType PointFx = Api.Type("Common.GachaPtWin.CaptureFx");
        static readonly GameMember pointFxArea = PointFx.Member("mainPIC_");

        /// <summary>所有打开着的窗口，从下到上。</summary>
        public static List<GameWindow> All()
        {
            var list = new List<GameWindow>();
            foreach (var w in Ui.FindAll(Small)) list.Add(new GameWindow { Frame = w, Body = smallBody.Get<Component>(w), Ready = smallReady.Get<bool>(w) });
            foreach (var w in Ui.FindAll(Full)) { var b = fullBody.Get<Component>(w); list.Add(new GameWindow { Frame = w, Body = b, Ready = b && !fullClosing.Get<bool>(w) }); }
            foreach (var w in Ui.FindAll(Pregame)) list.Add(new GameWindow { Frame = w, Body = pregameBody.Get<Component>(w), Ready = pregameReady.Get<bool>(w) });
            foreach (var t in Bare) foreach (var w in Ui.FindAll(t)) list.Add(new GameWindow { Frame = w, Body = w, Ready = true });
            list.Sort((a, b) => CompareLayer(a.Frame.transform, b.Frame.transform));
            return list;
        }

        /// <summary>最上面的窗口；没有窗口就是 null。</summary>
        public static GameWindow Top() => All().LastOrDefault();

        /// <summary>开好了的指定窗口的内容；没开或还在动画中就是 null。</summary>
        public static Component Body(GameType type) => All().LastOrDefault(w => w.Ready && type.Is(w.Body))?.Body;

        /// <summary>指定窗口开好了。</summary>
        public static bool Has(GameType type) => Body(type);

        /// <summary>
        /// 回答刚才那一步引出的“是/否”。只在自己刚点了某个按钮、确实预期会出现确认时用；
        /// 来历不明的对话框交给 CloseAll，它一律选否。
        /// </summary>
        public static IEnumerator Answer(string what, bool yes, float timeout = 20f)
        {
            yield return Ui.Wait(what + "的确认窗", () => Has(Dialog), timeout);
            var body = Body(Dialog);
            yield return Ui.Click(what + (yes ? "：确定" : "：取消"), () => DialogButton(body, yes), () => Gone(body), once: yes);
        }

        /// <summary>关掉最上面的窗口，等它消失。认不出怎么关就报要人处理。</summary>
        public static IEnumerator CloseTop(GameType keep = null)
        {
            var fx = Ui.Find(PointFx);
            if (Ui.Visible(fx))
            {
                yield return Ui.Tap("招募点换券动画", () => fx ? pointFxArea.Get<Component>(fx) : null, () => fx, () => !fx);
                yield break;
            }
            var w = Top();
            if (w == null) yield break;
            // 奖励或换券动画可能自行关闭。等待时如果露出了底下那层，让调用方重新判断，不能顺手关掉。
            var frame = w.Frame;
            var limit = Clock.Now + 20;
            while (!w.Ready || !w.Body)
            {
                Runner.ThrowIfStopping();
                if (!w.Frame) yield break;
                if (Clock.Now > limit) throw TaskEnd.Failed("窗口一直没有打开完");
                yield return 0.1f;
                w = Top();
                if (w == null || w.Frame != frame) yield break;
            }

            var body = w.Body;
            if (keep != null && keep.Is(body)) yield break;
            Log.Info("关窗：" + w.BodyType);
            if (Bare[2].Is(body)) { yield return Ui.Wait("登录倒计时放完", () => Gone(body) || Top()?.Body != body, 30); yield break; }
            if (Tips.Any(t => t.Is(body))) yield return TurnToLastPage(body);
            if (Dialog.Is(body) || PregameDialog.Is(body))
            {
                yield return Ui.Click("关闭提示", () => DialogButton(body, false), () => Gone(body));
                yield break;
            }
            // 关闭按钮可能晚一点才出现
            limit = Clock.Now + 10;
            while (!w.CloseButton)
            {
                Runner.ThrowIfStopping();
                if (Gone(body)) yield break;
                if (Clock.Now > limit) throw TaskEnd.Blocked("不认识的窗口，不知道怎么关：" + w.BodyType);
                yield return 0.1f;
            }
            // 换券动画可能晚一拍才盖上来，出现了就交回去先点掉它
            yield return Ui.Click("关闭窗口", () => w.CloseButton, () => Gone(body) || Top()?.Body != body || Ui.Visible(Ui.Find(PointFx)));
        }

        /// <summary>一直关到没有窗口。关掉一个又弹一个（奖励、上限提示）也会接着关。</summary>
        public static IEnumerator CloseAll()
        {
            for (var i = 0; i < 40; i++)
            {
                if (Top() == null)
                {
                    yield return 0.3f;
                    if (Top() == null) yield break;
                }
                yield return CloseTop();
            }
            throw TaskEnd.Failed("窗口关了 40 次还有，停在：" + Top()?.BodyType);
        }

        /// <summary>关掉盖在 keep 上面的窗口（奖励、招募点数、上限提示），直到它稳定在最上面。</summary>
        public static IEnumerator CloseUntil(GameType keep)
        {
            for (var i = 0; i < 40; i++)
            {
                // 后面的窗口可能晚一点才弹出来，所以看满 1 秒
                var limit = Clock.Now + 1;
                while (Clock.Now < limit && (keep.Is(Top()?.Body) || GameState.BusyReason != null))
                {
                    if (GameState.BusyReason != null) limit = Clock.Now + 1;
                    yield return 0.1f;
                }
                if (keep.Is(Top()?.Body)) yield break;
                if (!All().Any(w => keep.Is(w.Body))) throw TaskEnd.Failed("窗口不见了：" + keep.FullName);
                yield return CloseTop(keep);
            }
            throw TaskEnd.Failed("窗口关了 40 次还有，停在：" + Top()?.BodyType);
        }

        static bool Gone(Component c) => !c || !c.gameObject.activeInHierarchy;

        /// <summary>
        /// 对话框按钮由模板克隆，物体名能分出正负。只有一个按钮的是通知，正负都给它。
        /// 要“否”却认不出哪个是否时返回 null，宁可停下也不点错。
        /// </summary>
        static Component DialogButton(Component body, bool yes)
        {
            if (!body) return null;
            var all = Buttons(body);
            if (all.Count == 1) return all[0];
            Component Named(string name) => all.FirstOrDefault(b => b.name.StartsWith(name, StringComparison.Ordinal));
            return yes ? Named("buttonBaseBlue") : Named("buttonBaseClear") ?? Named("buttonBaseWhite");
        }

        public static List<Button> Buttons(Component body) => body.GetComponentsInChildren<Button>().ToList();

        /// <summary>对话框的正文。只用来写进说明给人看，不能拿来判断。</summary>
        public static string Text(Component dialog) => (Peek.Get<string>(Peek.Get<object>(dialog, "desc_"), "text") ?? "").Replace("\n", " ");

        /// <summary>引导图翻到最后一页才有关闭按钮。</summary>
        static IEnumerator TurnToLastPage(Component body)
        {
            for (var i = 0; i < 40; i++)
            {
                var next = Peek.Get<Component>(body, "toNextButton_");
                if (!body || Ui.Visible(Peek.Get<Component>(body, "closeBtn_"))) yield break;
                if (!Ui.Visible(next)) { yield return 0.2f; continue; }
                var holder = Peek.Get<Component>(body, "holder_");
                var from = Peek.Get<float>(holder, "ViewPos");
                yield return Ui.Click("翻页", () => next, () => !body || !Ui.Visible(next) || Math.Abs(Peek.Get<float>(holder, "ViewPos") - from) > 0.01f);
                yield return 0.5f;
            }
        }

        // ───── 谁在上面 ─────

        static int CompareLayer(Transform a, Transform b)
        {
            var layer = Layer(a).CompareTo(Layer(b));
            if (layer != 0) return layer;
            var x = SiblingPath(a);
            var y = SiblingPath(b);
            for (var i = 0; i < x.Count && i < y.Count; i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return x.Count.CompareTo(y.Count);
        }

        static long Layer(Transform t)
        {
            foreach (var c in t.GetComponentsInParent<Canvas>())
                if (c.isRootCanvas || c.overrideSorting) return SortingLayer.GetLayerValueFromID(c.sortingLayerID) * 100000L + c.sortingOrder;
            return 0;
        }

        static List<int> SiblingPath(Transform t)
        {
            var path = new List<int>();
            for (; t != null; t = t.parent) path.Insert(0, t.GetSiblingIndex());
            return path;
        }
    }

    /// <summary>新手引导的箭头和角色提示。</summary>
    public static class Guide
    {
        public static readonly ApiGroup Api = new ApiGroup("新手引导");

        static readonly GameType Arrow = Api.Type("Common.TutorialMask.Arrow");
        static readonly GameMember arrowTarget = Arrow.Member("btn_");
        static readonly GameType Talk = Api.Type("Common.TutorialMask.Hitokoe");
        static readonly GameMember talkArea = Talk.Member("mainPIC_");
        static readonly GameMember talkText = Talk.Member("msgLbl_");

        /// <summary>有箭头或角色提示在等操作。只有文字、不用点的箭头不算。</summary>
        public static bool Active => Ui.Find(Talk) || ArrowTarget() != null;

        static Component ArrowTarget()
        {
            var arrow = Ui.Find(Arrow);
            var target = arrow ? arrowTarget.Get<Component>(arrow) : null;
            return Ui.Visible(target) ? target : null;
        }

        /// <summary>
        /// 走一步引导：点箭头指的位置，或点掉一句提示。没有引导就什么也不做。
        /// 会推进教程，只给明确要推进度的任务用，日常任务遇到引导应该停下。
        /// </summary>
        public static IEnumerator Step()
        {
            var talk = Ui.Find(Talk);
            if (talk)
            {
                var area = talkArea.Get<Component>(talk);
                string Text() => Peek.Get<string>(talkText.Get(talk), "text");
                var before = Text();
                yield return Ui.Tap("看提示", () => area, () => area, () => !talk || Text() != before);
                yield break;
            }
            var target = ArrowTarget();
            if (!target) yield break;
            // 箭头分两种：一种自己挡在上面，一种只指位置、点击会落到下面的按钮上。所以按位置点，不要求点中箭头
            var root = target.transform.root;
            yield return Ui.Tap("跟着箭头点", () => target, () => root, () => !target || !Ui.Visible(target));
        }
    }
}
