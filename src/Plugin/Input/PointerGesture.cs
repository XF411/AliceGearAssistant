using System;
using System.Collections;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>实际按键和释放时序。场景与房间校验由调用方传入，离线也走同一个手势。</summary>
    public static class PointerGesture
    {
        public static IEnumerator Drag(Vector2 from, Vector2 to, float seconds, float holdEnd, Func<bool> same, Func<bool> still, Action prepare)
        {
            prepare();
            try
            {
                VirtualPointer.Move(from);
                for (var i = 0; i < 3; i++) yield return null;
                Runner.ThrowIfStopping();
                if (!same() || still?.Invoke() == false) yield break;
                VirtualPointer.Press();
                yield return null;
                Runner.ThrowIfStopping();
                yield return null;
                var start = Clock.Now;
                while (Clock.Now - start < seconds)
                {
                    Runner.ThrowIfStopping();
                    if (still?.Invoke() == false) yield break;
                    VirtualPointer.Move(Vector2.Lerp(from, to, (float)((Clock.Now - start) / seconds)));
                    yield return null;
                }
                Runner.ThrowIfStopping();
                if (still?.Invoke() == false) yield break;
                VirtualPointer.Move(to);
                var until = Clock.Now + holdEnd;
                while (Clock.Now < until)
                {
                    yield return null;
                    Runner.ThrowIfStopping();
                    if (still?.Invoke() == false) yield break;
                }
            }
            finally { VirtualPointer.Off(); }
            yield return null;
            yield return null;
            yield return null;
        }

        public static IEnumerator PressAt(Vector2 point, float hold, Func<bool> stillOk, Action pressed, Action prepare)
        {
            prepare();
            try
            {
                VirtualPointer.Move(point);
                for (var i = 0; i < 3; i++) yield return null;
                Runner.ThrowIfStopping();
                if (!stillOk()) yield break;
                prepare();
                VirtualPointer.Press();
                pressed();
                yield return null;
                Runner.ThrowIfStopping();
                yield return null;
                var until = Clock.Now + hold;
                while (Clock.Now < until)
                {
                    Runner.ThrowIfStopping();
                    yield return null;
                }
            }
            finally { VirtualPointer.Off(); }
            for (var i = 0; i < 3; i++) yield return null;
        }
    }
}
