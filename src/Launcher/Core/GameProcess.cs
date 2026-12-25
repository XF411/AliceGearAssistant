using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AliceGearAssistant.Launcher
{
    /// <summary>游戏进程和窗口：从 DMM 启动、最小化、看有没有弹系统消息框。</summary>
    public static class GameProcess
    {
        /// <summary>启动用的地址，由 DMM GAME PLAYER 处理。测试时用环境变量换成假游戏。</summary>
        static string LaunchTarget => Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET") ?? "dmmgameplayer://play/GCL/" + GameFolder.ProductId + "/cl/win";

        /// <summary>这个目录里的游戏的进程号，没开是 0。</summary>
        public static int Find(string root) => Find(root, "alice_main");

        static int Find(string root, string name)
        {
            var found = 0;
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                    // 正在退出的进程查不到路径
                    if (Native.ProcessPath(p.Id) is string path && path.Length > 0 && string.Equals(Path.GetDirectoryName(path), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) found = p.Id;
            return found;
        }

        /// <summary>游戏开了多久，查不到按刚开算。</summary>
        public static TimeSpan Uptime(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return DateTime.Now - p.StartTime; }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is Win32Exception) { return TimeSpan.Zero; }
        }

        public static void Launch()
        {
            try { Process.Start(new ProcessStartInfo(LaunchTarget) { UseShellExecute = true })?.Dispose(); }
            catch (Exception e) when (e is Win32Exception || e is FileNotFoundException) { throw new UserError("没能启动 DMM GAME PLAYER：" + e.Message.TrimEnd('。', '.') + "。请确认已经安装"); }
        }

        public static IntPtr Window(int pid) => pid == 0 ? IntPtr.Zero : Native.Windows(pid).FirstOrDefault(w => Native.IsWindowVisible(w) && Native.Class(w) == "UnityWndClass");

        /// <summary>
        /// 正弹着的系统消息框的文字，没有是 null。它会卡住游戏主线程，插件自己发现不了。
        /// 游戏自带的启动程序 alice.exe 检查电脑配置时也会弹。
        /// </summary>
        public static string Dialog(string root, int pid)
        {
            foreach (var id in new[] { pid, Find(root, "alice") })
            {
                var dialog = id == 0 ? IntPtr.Zero : Native.Windows(id).FirstOrDefault(Native.IsShownDialog);
                if (dialog != IntPtr.Zero) return Native.DialogText(dialog);
            }
            return null;
        }
    }
}
