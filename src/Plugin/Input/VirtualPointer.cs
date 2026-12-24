using System;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 只存在于游戏进程里的虚拟指针，不碰系统鼠标。
    /// 每次改动都从下一帧开始算，这样同一帧里所有脚本看到的状态一致。
    /// </summary>
    public static class VirtualPointer
    {
        struct State { public Vector2 Pos; public bool Down; }

        /// <summary>当前帧号。测试时换成假的。</summary>
        public static Func<int> Frame = () => Time.frameCount;

        static State old, cur;
        static int since = int.MaxValue, onAt = int.MaxValue, offAt = int.MaxValue;

        static State Now => Frame() >= since ? cur : old;

        /// <summary>这一帧是否由虚拟指针接管输入。</summary>
        public static bool Active { get { var f = Frame(); return f >= onAt && f < offAt; } }

        public static Vector2 Position => Now.Pos;
        public static bool Held => Active && Now.Down;
        public static bool PressedThisFrame => Active && Frame() == since && cur.Down && !old.Down;
        public static bool ReleasedThisFrame => Active && Frame() == since && !cur.Down && old.Down;

        public static void Move(Vector2 pos)
        {
            if (onAt == int.MaxValue || Frame() >= offAt)
            {
                onAt = Frame() + 1;
                since = Frame();
                cur = old = new State { Pos = pos };
            }
            offAt = int.MaxValue;
            Set(new State { Pos = pos, Down = cur.Down });
        }

        public static void Press() => Set(new State { Pos = cur.Pos, Down = true });

        public static void Release() => Set(new State { Pos = cur.Pos });

        /// <summary>交还输入。还按着就先松开，松开那一帧过后才交还，不会把按钮卡在按下状态。</summary>
        public static void Off()
        {
            if (onAt == int.MaxValue || offAt != int.MaxValue) return;
            if (cur.Down) Release();
            offAt = Frame() + 3;
        }

        static void Set(State next)
        {
            var f = Frame();
            if (f >= since) old = cur;
            cur = next;
            since = f + 1;
        }
    }
}
