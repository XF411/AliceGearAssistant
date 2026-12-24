using System;
using System.Collections;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>
    /// 自己推进的协程，每帧 Tick 一次。
    /// yield return null 等一帧；yield return 0.5f 等 0.5 秒；yield return 另一个 IEnumerator 先跑完它。
    /// 比 Unity 协程多三点：里层的异常能传到外面；中途放弃时会执行每一层的 finally；
    /// 循环里漏了等待也不会把游戏卡死，一帧最多走 MaxSteps 步，剩下的下一帧接着走。
    /// </summary>
    public sealed class Flow : IDisposable
    {
        const int MaxSteps = 500;

        readonly Stack<IEnumerator> stack = new Stack<IEnumerator>();
        double wakeAt;

        public Flow(IEnumerator body) => stack.Push(body);

        public bool Done => stack.Count == 0;

        public void Tick(double now)
        {
            if (now < wakeAt) return;
            for (var steps = 0; stack.Count > 0 && steps < MaxSteps; steps++)
            {
                var top = stack.Peek();
                if (!top.MoveNext())
                {
                    stack.Pop();
                    (top as IDisposable)?.Dispose();
                    continue;
                }
                switch (top.Current)
                {
                    case null: return;
                    case IEnumerator inner: stack.Push(inner); break;
                    case float s: wakeAt = now + s; return;
                    case double s: wakeAt = now + s; return;
                    case int s: wakeAt = now + s; return;
                    default: throw new InvalidOperationException("协程里不支持 yield " + top.Current.GetType());
                }
            }
        }

        public void Dispose()
        {
            while (stack.Count > 0)
            {
                try { (stack.Pop() as IDisposable)?.Dispose(); }
                catch (Exception e) { Log.Error("收尾时出错：" + e); }
            }
        }
    }
}
