using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AliceGearAssistant
{
    /// <summary>
    /// 游戏里的滚动列表。只有露在外面的条目才有物体，而且条目直接读指针、不是按钮，
    /// 所以要先滚到看得见再点。条目按它的数据来认（表里的 ID、状态），不看文字。
    /// </summary>
    public static class ScrollList
    {
        public static readonly ApiGroup Api = new ApiGroup("滚动列表");

        static readonly GameType Holder = Api.Type("Sub.UI.FastScrollHolder.HolderBase");
        static readonly GameMember touchArea = Holder.Member("PtrInChkr");
        static readonly GameMember direction = Holder.Member("ScrollDirection");
        static readonly GameType Element = Api.Type("Sub.UI.FastScrollHolder.ElemBaseInnerTrick");
        /// <summary>这两个在泛型类上，只能按对象的实际类型取，这里声明是为了自检。</summary>
        public static readonly GameMember[] Generic =
        {
            Api.Type("Sub.UI.FastScrollHolder.HolderBaseT`1").Member("Elements"), Api.Type("Sub.UI.FastScrollHolder.ElementBase`1").Member("Info"),
        };

        /// <summary>全部条目的数据，按显示顺序，含没露出来的。</summary>
        public static List<object> Items(object holder) =>
            (Peek.Get<IEnumerable>(holder, "Elements") ?? throw TaskEnd.Failed("列表不见了")).Cast<object>().ToList();

        /// <summary>符合条件的条目的物体；没露出来就是 null。</summary>
        public static Component Find(Component holder, Func<object, bool> match) => !holder
            ? null
            : holder.GetComponentsInChildren(Element.Type).FirstOrDefault(e => Peek.Get<object>(e, "Info") is object info && match(info));

        /// <summary>滚到符合条件的条目，点一下，直到 done 为真。</summary>
        public static IEnumerator Tap(string what, Func<Component> holder, Func<object, bool> match, Func<bool> done)
        {
            yield return Show(what, holder, match);
            yield return Ui.Tap(what, () => Find(holder(), match), () => touchArea.Get<Component>(holder()), done);
        }

        /// <summary>滚到符合条件的条目整个露出来，或者至少露出中间。</summary>
        public static IEnumerator Show(string what, Func<Component> holder, Func<object, bool> match)
        {
            Vector2? last = null;
            for (var i = 0; i < 80; i++)
            {
                yield return Ui.WaitIdle();
                var list = holder();
                var items = Items(list);
                var index = items.FindIndex(x => match(x));
                if (index < 0) throw TaskEnd.Failed(what + "：列表里没有要找的条目");

                var view = Ui.ScreenRect((RectTransform)list.transform);
                var axis = direction.Get(list).ToString() == "Vertical" ? Vector2.up : Vector2.right;
                var size = Vector2.Dot(view.size, axis);
                var target = Find(list, match);
                float move;
                if (target)
                {
                    var rect = Ui.ScreenRect((RectTransform)target.transform);
                    move = Vector2.Dot(view.center - rect.center, axis);
                    var whole = Math.Abs(move) + Vector2.Dot(rect.size, axis) / 2 <= size / 2 + 2;
                    // 滚到头了就动不了，露出多少算多少
                    if (whole || Math.Abs(move) < size * 0.4f || (last.HasValue && (last.Value - rect.center).sqrMagnitude < 9f)) yield break;
                    last = rect.center;
                }
                else
                {
                    // 序号越大越靠下（横向的越靠左），内容要往反方向移
                    var shown = Find(list, _ => true);
                    move = size * (shown && index < items.IndexOf(Peek.Get<object>(shown, "Info")) ? -0.6f : 0.6f);
                    last = null;
                }
                var step = axis * Mathf.Sign(move) * Mathf.Clamp(Math.Abs(move), 40f, size * 0.6f);
                var from = DragStart(what, view, axis, step, touchArea.Get<Component>(list));
                // 拖完停一下再松手，不然会带着惯性继续滚
                yield return Ui.Drag(from, from + step, 0.3f, 0.2f);
                yield return 0.4f;
            }
            throw TaskEnd.Failed(what + "：滚了很久都没滚到");
        }

        /// <summary>从哪里开始拖：要点在列表上，尽量避开条目里的小按钮。</summary>
        static Vector2 DragStart(string what, Rect view, Vector2 axis, Vector2 step, Component area)
        {
            var across = new Vector2(axis.y, axis.x);
            var usable = new[] { 0f, -0.2f, 0.2f, -0.35f, 0.35f }
                .Select(x => view.center - step / 2 + across * Vector2.Dot(view.size, across) * x)
                .Select(p => (point: p, hit: Ui.TopAt(p)))
                .Where(p => p.hit && p.hit.transform.IsChildOf(area.transform)).ToList();
            if (usable.Count == 0) throw TaskEnd.Failed(what + "：列表被挡住，滚不动");
            var clear = usable.FirstOrDefault(p => !ExecuteEvents.GetEventHandler<IPointerClickHandler>(p.hit));
            return clear.hit ? clear.point : usable[0].point;
        }
    }
}
