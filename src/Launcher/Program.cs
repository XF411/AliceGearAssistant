using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace AliceGearAssistant.Launcher
{
    static class Program
    {
        /// <summary>游戏在受保护的文件夹里时，以管理员身份重开自己去装或卸，等它做完。做成返回 null，否则返回原因。</summary>
        static string Elevate(string action, string dir, Action<string> report)
        {
            // 通过本次唯一的临时文件回传保留路径或失败原因。子进程不得覆盖已有文件。
            string note = null;
            try
            {
                var id = Guid.NewGuid().ToString("N");
                note = NotePath(id);
                dir = Path.GetFullPath(dir).TrimEnd('\\', '/') + "/";
                using (var p = Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, $"--{action} --game \"{dir}\" --note \"{id}\"") { Verb = "runas", UseShellExecute = true }))
                {
                    p.WaitForExit();
                    if (p.ExitCode == 0)
                    {
                        if (File.Exists(note)) report(File.ReadAllText(note));
                        return null;
                    }
                }
                var why = File.Exists(note) ? File.ReadAllText(note).Trim() : "";
                return why.Length > 0 ? why : "没有完成，请核对文件权限和安装目录";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "游戏装在受保护的文件夹里，要在弹出的窗口点“是”才能继续"; }
            catch (Exception e) when (e is Win32Exception || e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            { return "无法完成管理员操作，请核对路径及文件权限。" + e.Message; }
            finally
            {
                try { if (note != null) File.Delete(note); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }

        internal static string NotePath(string token) => Guid.TryParseExact(token, "N", out var id)
            ? Path.Combine(Path.GetTempPath(), "AliceGearAssistant-" + id.ToString("N") + ".tmp") : null;

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0) return CommandLine.Run(args);

            // 用同一份设置的只开一个窗口，再次打开时把已有的叫出来：两个一起开，定时会撞车
            var id = "AliceGearAssistant." + Path.GetFullPath(Settings.LocalDir).ToLowerInvariant().Replace('\\', '/');
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, id, out var first))
            {
                if (!first) { show.Set(); return 0; }
                Settings initial;
                try { initial = Settings.Load(); }
                catch (UserError e)
                {
                    System.Windows.MessageBox.Show(e.Message, "读不到设置", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    return RunReport.NotStarted;
                }
                GameFolder.Elevate = Elevate;
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow(new MainModel(initial: initial));
                ThreadPool.RegisterWaitForSingleObject(show, (_, __) => app.Dispatcher.BeginInvoke(new Action(window.ComeBack)), null, -1, false);
                return app.Run(window);
            }
        }
    }
}
