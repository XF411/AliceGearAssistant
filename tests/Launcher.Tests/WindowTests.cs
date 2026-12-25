using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>真的窗口，放在屏幕外、不激活，点真的按钮。给了 --shots 就顺便存图。</summary>
    static class WindowTests
    {
        static string shots;
        static MainWindow window;
        static MainModel model;

        public static void Run(string shotDir, Action<string> fresh, Action stop)
        {
            shots = shotDir;
            if (shots != null) Directory.CreateDirectory(shots);
            // 绑定写错名字时界面只会空着，在这里当成错误
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrors());
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            var root = Path.GetDirectoryName(Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET"));

            // 第一次打开：没装插件
            fresh("slow");
            new GameFolder(root).RemovePlugin();
            new Settings { GameDir = root }.Save();
            Open();
            Program.Check("提示安装插件", model.Notice?.Contains("插件") == true && model.NoticeButton == "安装插件", model.Notice);
            Shot("1-第一次打开");
            Click("安装插件");
            Program.Check("点一下就装好", new GameFolder(root).Plugin() == PluginState.Ready && !model.HasNotice, model.Notice);
            Tab("settingsTab");
            Program.Check("设置页的状态", model.PluginText.Contains("最新") && model.LoaderText == "已安装");
            Program.Check("选项默认值", model.Options.Select(o => o.On).SequenceEqual(new[] { true, true, true, true, false }) && model.StoryStages == "10");
            model.Options[0].On = false;
            model.StoryStages = "abc";
            model.StoryStages = "3";
            var saved = Settings.Load();
            Program.Check("选项存下来了", saved.Option("auto_battle", "switchParty") is false && saved.Option("story", "stages") is 3.0);
            Shot("2-设置");
            Tab("dailyTab");

            // 跑起来
            Click("开始");
            Program.Check("开始后显示停止", model.IsRunning && !model.CanStart);
            Until("第二项在跑", () => model.Headline == "正在跑：受取箱" && model.Subline == "第 2 步", 30);
            Program.Check("任务列表换成插件给的", model.Tasks.Any(t => t.Name == "新加的任务"));
            Program.Check("本轮列表", model.Steps.Count == 11 && model.Steps[0].Status == "done" && model.Steps[1].Status == "running" && model.Steps[2].Status == "waiting", string.Join(",", model.Steps.Select(s => s.Status)));
            Program.Check("日志看得见字", Find<TextBlock>(window).Any(t => t.IsVisible && t.Text == "[受取箱] 第 2 步"));
            Shot("3-运行中");
            Shot("3-运行中-200%", 192);
            Click("停止");
            Until("停下来", () => !model.IsRunning, 30);
            Program.Check("停止后的结果", model.Headline == "已停止" && model.Steps[0].Status == "done" && model.Steps.Last().Status == "skipped", model.Headline);
            window.Close();

            // 有失败的一轮；窗口缩到最小
            fresh("blocked");
            new Settings { GameDir = root, ExitGame = true, ScheduleOn = true }.Save();
            Open();
            Click("开始");
            Until("跑完", () => !model.IsRunning, 40);
            Program.Check("总结写在最上面", model.Headline == "完成 8 项，2 项要你处理，1 项还没解锁", model.Headline);
            Program.Check("原因直接看得到", model.Steps.Any(s => s.Label == "要你处理" && s.Detail.Contains("服务条款")));
            Program.Check("定时提示", model.ScheduleHint.StartsWith("下次"), model.ScheduleHint);
            Shot("4-跑完有要处理的");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Shot("5-最小窗口");
            window.Close();
            Open();
            Program.Check("重开后还看得到上一轮", model.Headline.StartsWith("完成 8 项") && model.StepsTitle == "上一轮", model.Headline);
            window.Close();

            // 系统消息框
            fresh("dialog");
            new Settings { GameDir = root }.Save();
            Open();
            Click("开始");
            Until("提示消息框", () => model.Notice?.Contains("接続に失敗しました") == true, 40);
            Shot("6-系统消息框");
            File.WriteAllText(Path.Combine(root, "dismiss"), "");
            Until("点掉后跑完", () => !model.IsRunning, 40);
            Program.Check("最后全部完成", model.Headline == "完成 10 项，1 项还没解锁", model.Headline);
            window.Close();

            // 找不到游戏
            new Settings { GameDir = root + "x" }.Save();
            Directory.Delete(Path.Combine(Settings.LocalDir, "runs"), true);
            Open();
            Program.Check("目录不对的提示", model.Notice?.Contains("alice_main.exe") == true && model.NoticeButton == "选择…" && model.Headline == "还差一步", model.Notice);
            Shot("7-目录不对");
            window.Close();
        }

        sealed class BindingErrors : TraceListener
        {
            public override void Write(string message) { }
            public override void WriteLine(string message) => Program.Check("绑定", false, message);
        }

        static void Open()
        {
            model = new MainModel(Program.Quick);
            window = new MainWindow(model) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = -9000, ShowActivated = false, ShowInTaskbar = false };
            model.Failed = m => Program.Check("弹了错误：" + m, false);
            window.Show();
            Wait(1.5);
        }

        static void Wait(double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds) { Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); Thread.Sleep(10); }
        }

        static void Until(string what, Func<bool> ok, double seconds)
        {
            var clock = Stopwatch.StartNew();
            while (!ok() && clock.Elapsed.TotalSeconds < seconds) Wait(0.05);
            Program.Check(what, ok(), model.Headline + " / " + model.Subline + " / " + model.Notice);
        }

        static void Tab(string name)
        {
            ((RadioButton)window.FindName(name)).IsChecked = true;
            Wait(0.2);
        }

        static void Click(string text)
        {
            var button = Find<Button>(window).FirstOrDefault(b => b.IsVisible && b.IsEnabled && b.Content as string == text);
            Program.Check("有按钮：" + text, button != null);
            if (button != null) ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            Wait(0.2);
        }

        static System.Collections.Generic.IEnumerable<T> Find<T>(DependencyObject at) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = VisualTreeHelper.GetChild(at, i);
                if (child is T found) yield return found;
                foreach (var deeper in Find<T>(child)) yield return deeper;
            }
        }

        static void Shot(string name, double dpi = 96)
        {
            if (shots == null) return;
            Wait(0.4);
            var body = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)(body.ActualWidth * dpi / 96), (int)(body.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var d = back.RenderOpen()) d.DrawRectangle(window.Background, null, new Rect(0, 0, body.ActualWidth, body.ActualHeight));
            bitmap.Render(back);
            bitmap.Render(body);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using (var file = File.Create(Path.Combine(shots, name + ".png"))) png.Save(file);
        }
    }
}
