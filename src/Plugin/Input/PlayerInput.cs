using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 玩家自己的鼠标键盘。直接读 UnityEngine.Input：替身只换进了游戏的类，这里读到的一定是真实输入，不会把虚拟指针当成玩家。
    /// 窗口在后台时鼠标坐标照样会变，所以没有焦点就一概不算。
    /// </summary>
    public sealed class PlayerInput
    {
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        const double IdleSeconds = 10;

        readonly uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        double last = double.MinValue;
        Vector3 mouse;

        /// <summary>这一帧按下了鼠标或任何键。</summary>
        public bool Pressed { get; private set; }
        /// <summary>这一帧点了鼠标左键或右键。</summary>
        public bool Clicked { get; private set; }
        /// <summary>这一帧按了 Ctrl+F8。</summary>
        public bool Toggled { get; private set; }
        /// <summary>正在用游戏：窗口有焦点，而且 10 秒内动过鼠标键盘。</summary>
        public bool Playing { get; private set; }

        /// <summary>每帧调用一次。</summary>
        public void Tick()
        {
            Pressed = Clicked = Toggled = Playing = false;
            if (!Application.isFocused || !InFront()) return;
            Pressed = Input.anyKeyDown;
            Clicked = Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1);
            Toggled = Input.GetKeyDown(KeyCode.F8) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));
            var at = Input.mousePosition;
            if (Pressed || Input.anyKey || at != mouse || Input.mouseScrollDelta != Vector2.zero) last = Clock.Now;
            mouse = at;
            Playing = Clock.Now - last < IdleSeconds;
        }

        bool InFront()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var process);
            return process == me;
        }
    }
}
