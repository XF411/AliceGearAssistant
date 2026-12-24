using System.IO;
using System.Windows;

namespace AliceGearAssistant.Launcher
{
    public partial class App : Application
    {
        public App()
        {
            // 意外的错误要让人看见，也要留在日志里，不要一声不响地消失
            DispatcherUnhandledException += (_, e) =>
            {
                new Journal().Error("程序出错：" + e.Exception);
                MessageBox.Show("程序出错了，详细内容在 " + Path.Combine(Journal.Dir) + "：\n\n" + e.Exception.Message, "AliceGearAssistant", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = MainWindow != null && MainWindow.IsLoaded;
                if (!e.Handled) Shutdown(1);
            };
        }
    }
}
