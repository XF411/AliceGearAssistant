using System;
using System.Runtime.InteropServices;

namespace AliceGearAssistant.FakeGame
{
    /// <summary>屏幕外、不会抢焦点、不上任务栏的窗口。</summary>
    static class FakeWindow
    {
        delegate IntPtr WndProc(IntPtr window, uint message, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WndClass { public uint Style; public WndProc Proc; public int ClassExtra, WindowExtra; public IntPtr Instance, Icon, Cursor, Background; public string Menu, Name; }

        [StructLayout(LayoutKind.Sequential)]
        struct Msg { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WndClass c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr window, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PeekMessage(out Msg m, IntPtr window, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg m);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int how);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr window);

        static readonly WndProc proc = DefWindowProc;

        public static IntPtr Create(string cls, string title, IntPtr owner, string text = null)
        {
            if (cls[0] != '#') { var c = new WndClass { Proc = proc, Name = cls }; RegisterClass(ref c); }
            var window = CreateWindowEx(0x08000000 | 0x80, cls, title, 0x80CA0000, -9000, -9000, 400, 200, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (text != null) CreateWindowEx(0, "Static", text, 0x50000000, 0, 0, 300, 40, window, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            ShowWindow(window, 4);
            return window;
        }

        public static void Pump() { while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m); }
        public static void PumpOnce() { while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1)) DispatchMessage(ref m); }
    }
}
