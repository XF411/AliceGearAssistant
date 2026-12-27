using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AliceGearAssistant.Launcher
{
    /// <summary>用到的 Windows 接口。没有任何模拟鼠标键盘或抢前台的函数。</summary>
    static class Native
    {
        delegate bool EnumProc(IntPtr window, IntPtr arg);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr arg);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr arg);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr size, StringBuilder text, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, int which);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int how);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);

        public static List<IntPtr> Windows(int pid)
        {
            var found = new List<IntPtr>();
            EnumWindows((w, _) => { GetWindowThreadProcessId(w, out var owner); if (owner == pid) found.Add(w); return true; }, IntPtr.Zero);
            return found;
        }

        public static string Class(IntPtr window)
        {
            var text = new StringBuilder(256);
            GetClassName(window, text, text.Capacity);
            return text.ToString();
        }

        /// <summary>窗口文字。对方卡死时最多等 0.2 秒。</summary>
        public static string Text(IntPtr window)
        {
            var text = new StringBuilder(1024);
            SendMessageTimeout(window, 0x000D /* WM_GETTEXT */, (IntPtr)text.Capacity, text, 0x0002 /* 卡死就放弃 */, 200, out _);
            return text.ToString().Trim();
        }

        /// <summary>系统消息框的标题和正文。</summary>
        public static string DialogText(IntPtr dialog)
        {
            var parts = new List<string> { Text(dialog) };
            EnumChildWindows(dialog, (w, _) => { if (Class(w) == "Static") parts.Add(Text(w)); return true; }, IntPtr.Zero);
            parts.RemoveAll(p => p.Length == 0);
            return parts.Count == 0 ? "（没有文字）" : string.Join("：", parts).Replace("\r", "").Replace("\n", " ");
        }

        /// <summary>看得见的对话框；主窗口最小化时，它带的对话框也会跟着藏起来，同样算。</summary>
        public static bool IsShownDialog(IntPtr w) => Class(w) == "#32770" && (IsWindowVisible(w) || IsIconic(GetWindow(w, 4 /* 所属窗口 */)));

        /// <summary>
        /// 最小化，不激活任何东西。游戏刚好在最前面时用普通最小化，焦点会还给之前的窗口，
        /// 否则焦点会留在看不见的游戏上。
        /// </summary>
        public static void Minimize(IntPtr window) => ShowWindowAsync(window, GetForegroundWindow() == window ? 6 : 7);

        public static void Restore(IntPtr window) => ShowWindowAsync(window, 9);

        [StructLayout(LayoutKind.Sequential)]
        struct Box { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo { public int Size; public Box All, Work; public uint Flags; }

        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Box box);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        /// <summary>把窗口收进 beside 所在的那块屏幕，太大就缩小。不激活。</summary>
        public static void KeepOnScreen(IntPtr window, IntPtr beside)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(beside, 0), ref info) || !GetWindowRect(window, out var now)) return;
            int width = Math.Min(now.Right - now.Left, info.Work.Right - info.Work.Left), height = Math.Min(now.Bottom - now.Top, info.Work.Bottom - info.Work.Top);
            int x = Math.Max(info.Work.Left, Math.Min(now.Left, info.Work.Right - width)), y = Math.Max(info.Work.Top, Math.Min(now.Top, info.Work.Bottom - height));
            SetWindowPos(window, IntPtr.Zero, x, y, width, height, 0x0004 /* 不改前后顺序 */ | 0x0010 /* 不激活 */);
        }

        /// <summary>任务运行期间不让电脑自动睡眠（屏幕照常可以关）。</summary>
        public static void KeepAwake(bool on) => SetThreadExecutionState(0x80000000 | (on ? 1u : 0u));

        /// <summary>进程的程序路径，读不到是空字符串。</summary>
        public static string ProcessPath(int pid)
        {
            var process = OpenProcess(0x1000 /* 只查询 */, false, pid);
            if (process == IntPtr.Zero) return "";
            try
            {
                var path = new StringBuilder(1024);
                var size = path.Capacity;
                return QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : "";
            }
            finally { CloseHandle(process); }
        }
    }
}
