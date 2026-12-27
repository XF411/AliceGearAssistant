using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AliceGearAssistant
{
    /// <summary>
    /// 找按钮、点击、拖动、等待。所有动作都走游戏自己的射线检测和按下松开流程，等同于真人点。
    /// 协程方法要写成 yield return Ui.Xxx(...)。
    /// </summary>
    public static class Ui
    {
        const float Poll = 0.1f;

        // ───── 找东西 ─────

        // 全场景查找要翻遍所有物体，战斗里一次就可能掉帧。游戏自己记着的对象（GameState.Battle、Combat）直接问它，不要用这个找。
        static readonly OncePerFrame<Type, Component[]> scene = new OncePerFrame<Type, Component[]>(
            () => Time.frameCount, type => UnityEngine.Object.FindObjectsOfType(type).OfType<Component>().ToArray());

        /// <summary>到现在一共做了多少次全场景查找，用来核对卡不卡。</summary>
        public static int Scans => scene.Loads;

        /// <summary>场景里第一个启用的该类组件，没有就是 null。</summary>
        public static Component Find(GameType type) => FindAll(type).FirstOrDefault();

        public static Component[] FindAll(GameType type) => type.Type == null ? new Component[0] : scene.Get(type.Type);

        /// <summary>parent 下面第一个启用的同名物体；名字不用带 (Clone)。</summary>
        public static Transform Child(Component parent, string name) => !parent
            ? null
            : parent.GetComponentsInChildren<Transform>().FirstOrDefault(t => t.name.Replace("(Clone)", "") == name);

        /// <summary>完整物体路径，写日志用。</summary>
        public static string PathOf(Transform t)
        {
            var path = t.name;
            while ((t = t.parent) != null) path = t.name + "/" + path;
            return path.Replace("(Clone)", "");
        }

        // ───── 看状态 ─────

        public static bool Visible(Component c) => c && c.gameObject.activeInHierarchy;

        /// <summary>按钮没变灰。灰的按钮点了没用，点之前先看这个。</summary>
        public static bool Enabled(Component button) => Visible(button) && button.GetComponent<Selectable>() is Selectable s && s && s.IsInteractable();

        /// <summary>现在就能点到：没变灰、没被挡住、游戏不在忙。</summary>
        public static bool Clickable(Component button) => GameState.BusyReason == null && Aim(button, null, out _) == null;

        // ───── 点击 ─────

        /// <summary>
        /// 点按钮，直到 done 为真。被挡住或在加载就等；点了没反应会再点，最多 3 次。
        /// find：每次重新找按钮，页面重建后不会拿到旧的。
        /// done：看窗口、页面或数据变化，不要写固定时间。
        /// once：会消耗东西的动作填 true，只点一次，没看到变化就报失败。
        /// hold：按住多少秒，长按按钮用。
        /// </summary>
        /// beforePress：在指针停稳后、实际按下前，最后核对票种、确认框或房间状态。
        public static IEnumerator Click(string what, Func<Component> find, Func<bool> done, bool once = false, float hold = 0.06f, float timeout = 20f, Action beforePress = null) =>
            Act(what, find, null, done, once, hold, timeout, beforePress);

        /// <summary>
        /// 点一块区域。用于不是按钮、游戏直接读指针的东西，比如标签页、“点任意处”。
        /// owner：点中的必须是它或它的子物体，否则算被挡住。
        /// </summary>
        public static IEnumerator Tap(string what, Func<Component> area, Func<Component> owner, Func<bool> done, float hold = 0.06f, float timeout = 20f) =>
            Act(what, area, owner, done, false, hold, timeout);

        static IEnumerator Act(string what, Func<Component> find, Func<Component> owner, Func<bool> done, bool once, float hold, float timeout, Action beforePress = null)
        {
            if (once && done()) throw TaskEnd.Failed($"{what}：还没点就已经满足完成条件，条件写错了");
            var aborted = 0;
            for (var tries = 1; ; tries++)
            {
                Runner.ThrowIfStopping();
                // 等到能点，并且位置停稳
                var limit = Clock.Now + timeout;
                Vector2? last = null;
                Component target;
                Vector2 point;
                while (true)
                {
                    if (done()) yield break;
                    target = find();
                    var why = Why(target, owner, out point);
                    if (why == null && last.HasValue && (last.Value - point).sqrMagnitude < 4f) break;
                    last = why == null ? point : (Vector2?)null;
                    if (Clock.Now > limit) throw Stuck(what, why ?? "位置一直在动");
                    yield return Poll;
                    Runner.ThrowIfStopping();
                }
                var hit = TopAt(point);
                Guard(target);
                if (hit) Guard(hit.transform);

                // 按下前那几帧里东西挪开了、上面盖了别的，就不按，回头重新等
                bool Same() => Why(target, owner, out var now) == null && (now - point).sqrMagnitude < 4f && (owner == null || SameThing(TopAt(point), hit, target));
                var pressed = false;
                yield return PressAt(point, hold, () =>
                {
                    if (!Same()) return false;
                    beforePress?.Invoke();
                    return true;
                }, () => pressed = true);
                if (!pressed)
                {
                    if (++aborted > 20) throw Stuck(what, "要点的东西一直在变");
                    tries--;
                    yield return Poll;
                    continue;
                }

                // 等变化。通信期间不算超时，最多等 60 秒。不能重发的动作多等一会儿
                double patience = once ? 8 : 3, quiet = Clock.Now + patience, hard = Clock.Now + 60;
                while (!done() && Clock.Now < quiet && Clock.Now < hard)
                {
                    yield return Poll;
                    if (GameState.BusyReason != null) quiet = Clock.Now + patience;
                }
                if (done()) yield break;
                if (once) throw TaskEnd.Failed($"{what}：点了，但没看到变化；为避免重复消耗，没有再点");
                if (tries >= 3) throw TaskEnd.Failed($"{what}：点了 {tries} 次都没看到变化");
            }
        }

        /// <summary>现在为什么点不了；能点就返回 null，并给出坐标。</summary>
        static string Why(Component target, Func<Component> owner, out Vector2 point)
        {
            point = default;
            var area = owner?.Invoke();
            return GameState.BusyReason ?? (owner != null && !area ? "没找到所在的区域" : Aim(target, area, out point));
        }

        /// <summary>按住从 from 拖到 to，seconds 秒走完，再停 holdEnd 秒松开。用于战斗移动和滑动列表。still：按下前最后再看一眼，不成立就不按。</summary>
        public static IEnumerator Drag(Vector2 from, Vector2 to, float seconds, float holdEnd = 0f, Func<bool> still = null)
        {
            Runner.ThrowIfStopping();
            var hit = TopAt(from);
            if (hit) Guard(hit.transform);
            InputPatch.InstallOverride();
            try
            {
                VirtualPointer.Move(from);
                for (var i = 0; i < 3; i++) yield return null;
                if (!SameThing(TopAt(from), hit) || still?.Invoke() == false) yield break;
                VirtualPointer.Press();
                yield return null;
                yield return null;
                var start = Clock.Now;
                while (Clock.Now - start < seconds)
                {
                    VirtualPointer.Move(Vector2.Lerp(from, to, (float)((Clock.Now - start) / seconds)));
                    yield return null;
                }
                VirtualPointer.Move(to);
                yield return holdEnd;
            }
            finally { VirtualPointer.Off(); }
            yield return null;
            yield return null;
            yield return null;
        }

        /// <summary>
        /// 直接点屏幕上的一点，不检查点中了什么，也不确认效果。
        /// 只给战斗射击这类“点空白处”用；点按钮请用 Click。still 同 Drag。
        /// </summary>
        public static IEnumerator TapPoint(Vector2 point, float hold = 0.05f, Func<bool> still = null)
        {
            Runner.ThrowIfStopping();
            var hit = TopAt(point);
            if (hit) Guard(hit.transform);
            // 按下前那几帧里可能弹出窗口（比如战斗失败窗），那里换了东西就不按
            yield return PressAt(point, hold, () => SameThing(TopAt(point), hit) && still?.Invoke() != false, () => { });
        }

        /// <summary>按下前先让指针停 3 帧，再确认一次没被挡住。</summary>
        static IEnumerator PressAt(Vector2 point, float hold, Func<bool> stillOk, Action pressed)
        {
            InputPatch.InstallOverride();
            try
            {
                VirtualPointer.Move(point);
                for (var i = 0; i < 3; i++) yield return null;
                if (!stillOk()) yield break;
                InputPatch.InstallOverride();
                VirtualPointer.Press();
                pressed();
                yield return null;
                yield return null;
                yield return hold;
            }
            finally { VirtualPointer.Off(); }
            for (var i = 0; i < 3; i++) yield return null;
        }

        // ───── 等待 ─────

        /// <summary>等到条件成立；超时就结束任务并写明在等什么。</summary>
        public static IEnumerator Wait(string what, Func<bool> done, float timeout = 20f)
        {
            var limit = Clock.Now + timeout;
            while (!done())
            {
                Runner.ThrowIfStopping();
                if (Clock.Now > limit) throw Stuck("等" + what, GameState.BusyReason ?? "等了 " + timeout + " 秒没等到");
                yield return Poll;
            }
        }

        /// <summary>等加载、切页、通信都结束，并且连续 0.3 秒没有再开始。</summary>
        public static IEnumerator WaitIdle(float timeout = 60f)
        {
            var idleSince = Clock.Now;
            return Wait("游戏空闲", () =>
            {
                if (GameState.BusyReason != null) idleSince = Clock.Now;
                return Clock.Now - idleSince >= 0.3;
            }, timeout);
        }

        /// <summary>被新手引导挡住算要人处理，其余算失败。</summary>
        static TaskEnd Stuck(string what, string why) => Guide.Active
            ? TaskEnd.Blocked($"{what}：有新手引导在等操作，请先手动走完")
            : TaskEnd.Failed($"{what}：{why}");

        // ───── 命中检测 ─────

        /// <summary>
        /// 找一个能点到 target 的屏幕坐标。成功返回 null，否则返回原因。
        /// owner 为空时要求点中的就是这个按钮；不为空时要求点中 owner 里面的东西。
        /// </summary>
        static string Aim(Component target, Component owner, out Vector2 point)
        {
            point = default;
            if (!Visible(target)) return "没找到或没显示";
            if (!(target.transform is RectTransform rect)) return "不是界面元素";
            if (!owner)
            {
                var s = target.GetComponent<Selectable>();
                if (s && !s.IsInteractable()) return "按钮是灰的";
            }
            GameObject blocker = null;
            foreach (var p in SamplePoints(rect))
            {
                if (p.x < 0 || p.y < 0 || p.x >= Screen.width || p.y >= Screen.height) continue;
                var hit = TopAt(p);
                if (!hit) continue;
                var button = ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit);
                var ok = owner
                    ? hit.transform.IsChildOf(owner.transform) && !IsInner(button, target)
                    : (button ?? ExecuteEvents.GetEventHandler<IPointerDownHandler>(hit)) == target.gameObject;
                if (ok) { point = p; return null; }
                if (!blocker) blocker = hit;
            }
            return blocker ? "被挡住：" + PathOf(blocker.transform) : "不在屏幕里";
        }

        /// <summary>
        /// 前后两次点中的算不算同一个东西。指针一停上去，按钮会多显示一层高亮图，所以不能只比物体；
        /// 但刚弹出来的窗口必须认得出不是原来那个。target 里面的东西互相都算同一个。
        /// </summary>
        static bool SameThing(GameObject a, GameObject b, Component target = null)
        {
            if (a == b) return true;
            if (!a || !b) return false;
            bool Under(Transform x, Transform y) => x.IsChildOf(y);
            GameObject Button(GameObject o) => ExecuteEvents.GetEventHandler<IPointerClickHandler>(o);
            return Under(a.transform, b.transform) || Under(b.transform, a.transform) || (Button(a) && Button(a) == Button(b))
                || (target && Under(a.transform, target.transform) && Under(b.transform, target.transform));
        }

        /// <summary>
        /// 点一块区域时，要避开里面自带的小按钮（比如关卡条目上的“查看报酬”）。
        /// 有的条目整条就包着一个按钮，只为了按下的动画（比如支援者），它和条目差不多大，不算。
        /// </summary>
        static bool IsInner(GameObject button, Component target)
        {
            if (!button || button == target.gameObject || !button.transform.IsChildOf(target.transform)) return false;
            var biggest = button.GetComponentsInChildren<Graphic>().Select(g => Area(g.rectTransform)).DefaultIfEmpty(0).Max();
            return biggest < Area((RectTransform)target.transform) / 2;

            float Area(RectTransform t) { var r = ScreenRect(t); return r.width * r.height; }
        }

        /// <summary>先中心，再四周，按钮露出一半也能点到。</summary>
        static IEnumerable<Vector2> SamplePoints(RectTransform rect)
        {
            var r = ScreenRect(rect);
            foreach (var y in new[] { 0.5f, 0.25f, 0.75f })
                foreach (var x in new[] { 0.5f, 0.25f, 0.75f })
                    yield return new Vector2(Mathf.Lerp(r.xMin, r.xMax, x), Mathf.Lerp(r.yMin, r.yMax, y));
        }

        /// <summary>界面元素在屏幕上占的范围，每次现算。</summary>
        public static Rect ScreenRect(RectTransform rect)
        {
            var corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            var canvas = rect.GetComponentInParent<Canvas>();
            canvas = canvas ? canvas.rootCanvas : null;
            var camera = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 a = RectTransformUtility.WorldToScreenPoint(camera, corners[0]), b = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        /// <summary>这个屏幕坐标最上层的界面物体。</summary>
        public static GameObject TopAt(Vector2 point)
        {
            var es = EventSystem.current;
            if (!es) return null;
            var hits = new List<RaycastResult>();
            es.RaycastAll(new PointerEventData(es) { position = point }, hits);
            return hits.Count > 0 ? hits[0].gameObject : null;
        }

        // ───── 保护 ─────

        /// <summary>保护要认的窗口和按钮。游戏更新后有一个对不上，所有任务都停用，不能少一层保护还接着点。</summary>
        public static readonly ApiGroup Protection = new ApiGroup("付费保护");
        static readonly (GameType owner, GameMember[] buttons)[] dangerButtons = SafetyRules.ButtonFields.GroupBy(f => f[0])
            .Select(g => { var owner = Protection.Type(g.Key); return (owner, g.Select(f => owner.Member(f[1])).ToArray()); }).ToArray();

        static Ui()
        {
            foreach (var w in SafetyRules.Windows) Protection.Type(w);
        }

        /// <summary>每次按下前都要过这一关。</summary>
        static void Guard(Component target)
        {
            for (var t = target.transform; t != null; t = t.parent)
                if (SafetyRules.IsDangerButton(t.name)) throw Refuse(target);
            // 进战斗前所有页面连同标题都销毁了，战斗里只剩失败窗，它的按钮都在自己下面。所以战斗里顺着父级找就全了，不用扫场景
            var fighting = GameState.Battle;
            foreach (var (type, buttons) in dangerButtons)
                foreach (var owner in fighting ? target.GetComponentsInParent(type.Type, true) : FindAll(type))
                    if (buttons.Any(x => x.Get<Component>(owner) is Component b && b && target.transform.IsChildOf(b.transform))) throw Refuse(target);
            // 付费窗口在最上面，或者要点的东西在付费窗口里：只许点它的关闭或取消
            var windows = Windows.All();
            foreach (var w in windows.Where(w => w.IsDanger && (w == windows[windows.Count - 1] || target.transform.IsChildOf(w.Frame.transform))))
            {
                var close = w.CloseButton;
                if (!close || !target.transform.IsChildOf(close.transform)) throw TaskEnd.Blocked("出现了会花付费货币的窗口（" + w.BodyType + "），没有点");
            }
        }

        static TaskEnd Refuse(Component target) => TaskEnd.Blocked("这个按钮在禁止名单里，没有点：" + PathOf(target.transform));
    }
}
