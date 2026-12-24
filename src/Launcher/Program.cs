using System;
using System.IO;
using System.Threading;

namespace AliceGearAssistant.Launcher
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0) return CommandLine.Run(args);

            // 同一个目录只开一个窗口；再次打开时把已有的叫出来
            var id = "AliceGearAssistant." + AppDomain.CurrentDomain.BaseDirectory.ToLowerInvariant().Replace('\\', '/');
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, id, out var first))
            {
                if (!first) { show.Set(); return 0; }
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow(new MainModel());
                ThreadPool.RegisterWaitForSingleObject(show, (_, __) => app.Dispatcher.BeginInvoke(new Action(window.ComeBack)), null, -1, false);
                return app.Run(window);
            }
        }
    }
}
