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
    /// <summary>
    /// 真的窗口，放在屏幕外、不激活，点真的按钮。给了 --shots 就顺便存图；再给 --art 游戏目录，图里就带官方素材，只能自己看，不能放进仓库。
    /// </summary>
    static class WindowTests
    {
        static string shots, art;
        static MainWindow window;
        static MainModel model;

        /// <summary>容易出错的情形，单独一组，和截图那组并行跑。</summary>
        public static void Edge(Action<string> fresh, Action stop)
        {
            shots = null;
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            var root = Path.GetDirectoryName(Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET"));

            fresh("crash");
            new Settings { GameDir = root }.Save();
            Open();
            Click("开始");
            Until("闪退后从窗口里也能重启接着跑", () => !model.IsRunning && model.Mood == "done", 60);
            Program.Check("写明重启过，也写明还差什么", model.Subline.Contains("中途重启过 1 次") && model.Subline.Contains("还有要你自己做的：多人任务 5 次"), model.Subline);
            window.Close();
            stop();

            // 自检不通过：平时提醒，一跑起来就让位给进度
            fresh("selfcheck");
            new Settings { GameDir = root }.Save();
            Open();
            Click("开始");
            Until("自检有问题也看得到进度", () => model.Mood == "run" && model.ShowGauge && model.Steps.Any(s => s.Status == "running"), 30);
            Until("跑完", () => !model.IsRunning, 40);
            Program.Check("总结没有被自检提醒盖住", model.SayTitle == model.Headline && model.Logs.Any(l => l.Level == "warn" && l.Text.Contains("自检")), model.SayTitle);
            window.Close();
            stop();

            // 中途关掉再打开，这一轮结束后仍有结果
            fresh("slow");
            new Settings { GameDir = root }.Save();
            Open();
            Click("开始");
            Until("跑到第二项", () => model.Headline == "受取箱", 40);
            model.Close();
            Open();
            Until("重开后接得上", () => model.IsRunning && model.Steps.Any(s => s.Status == "done"), 10);
            Click("停止");
            Until("接上的那一轮也有结果", () => !model.IsRunning && model.Headline == "已停止" && model.Steps[0].Status == "done", 30);
            Program.Check("写的是停止，不是跑完", model.Subline.Contains("停止，用了"), model.Subline);
            window.Close();
            stop();

            // 自动安装没成功就不开跑
            fresh("normal");
            new Settings { GameDir = root }.Save();
            File.Delete(Path.Combine(root, "BepInEx", "core", "0Harmony.dll"));
            Open();
            Program.Check("缺文件时提示修复", model.NoticeButton == "修复", model.Notice);
            string failed = null;
            model.Failed = m => failed = m;
            using (File.Open(Path.Combine(root, "BepInEx", "plugins", "AliceGearAssistant", "AliceGearAssistant.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Click("开始");
                Until("装不上就停在原处", () => failed != null && !model.IsRunning && model.CanStart, 10);
                Program.Check("没有留下空的结果", !Directory.Exists(Path.Combine(Settings.LocalDir, "runs")) && model.Steps.All(s => s.Status == "waiting"));
            }
            Click("修复");
            Until("放开后能修好", () => new GameFolder(root).Ready && !model.HasNotice, 10);

            // 输入框不按回车，切走也生效
            model.ScheduleOn = true;
            var time = Find<TextBox>(window).First(t => t.IsVisible);
            System.Windows.Input.FocusManager.SetFocusedElement(window, time);
            time.Text = "8:30";
            Click(window.FindName("optionTab") as RadioButton);
            window.WindowState = WindowState.Minimized;
            typeof(MainWindow).GetMethod("CommitFocused", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(window, null);
            Program.Check("定时时间切走就生效", Settings.Load().ScheduleTime == "08:30", Settings.Load().ScheduleTime);
            window.WindowState = WindowState.Normal;

            // 日志：选中一行、切换筛选以后还会跟着滚
            Tab("logTab");
            for (var i = 0; i < 200; i++) model.Logs.Add(new LogLine { Time = DateTime.Now, Level = "info", Text = "第 " + i + " 行" });
            Wait(0.5);
            var list = (ListBox)window.FindName("fullLog");
            var scroll = Find<ScrollViewer>(list).First();
            list.SelectedIndex = list.Items.Count - 1;
            foreach (var b in Find<RadioButton>(window).Where(b => b.GroupName == "filter").Reverse().ToList()) { b.IsChecked = true; Wait(0.2); }
            model.Logs.Add(new LogLine { Time = DateTime.Now, Level = "info", Text = "最后一行" });
            Wait(0.5);
            Program.Check("日志跟着滚", scroll.ScrollableHeight > 0 && scroll.VerticalOffset > scroll.ScrollableHeight - 5, scroll.VerticalOffset + "/" + scroll.ScrollableHeight);
            Program.Check("滚动条滑块够大", Find<System.Windows.Controls.Primitives.Thumb>(list).First(t => t.IsVisible).ActualHeight >= 28);
            window.Close();
        }

        static void Click(RadioButton tab)
        {
            tab.IsChecked = true;
            Wait(0.1);
        }

        public static void Run(string shotDir, string artDir, Action<string> prepare, Action stop)
        {
            shots = shotDir;
            art = artDir;
            if (shots != null) Directory.CreateDirectory(shots);
            // 绑定写错名字时界面只会空着，在这里当成错误
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrors());
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            var root = Path.GetDirectoryName(Environment.GetEnvironmentVariable("AGA_LAUNCH_TARGET"));
            void fresh(string scenario)
            {
                prepare(scenario);
                if (art != null) File.Copy(Path.Combine(art, "alice_main_Data", "data.unity3d"), Path.Combine(root, "alice_main_Data", "data.unity3d"), true);
            }

            // 第一次打开：没装插件
            fresh("slow");
            new GameFolder(root).Remove();
            new Settings { GameDir = root }.Save();
            Open();
            Program.Check("提示安装插件", model.SayTitle == "先把插件装进游戏" && model.NoticeButton == "安装" && model.Mood == "warn", model.SayTitle + model.Notice);
            Shot("1-第一次打开");
            Click("安装");
            Until("装完", () => !model.HasNotice, 10);
            Program.Check("点一下就装好", new GameFolder(root).Ready, model.Notice);
            Program.Check("先显示待会儿的顺序", model.Steps.Count == 11 && model.Steps.All(s => s.Status == "waiting") && model.Mood == "ready", model.Steps.Count + " " + model.Mood);
            var story = model.Tasks.First(t => t.Info.Id == "story");
            story.On = true;
            Program.Check("勾选后顺序跟着变", model.Steps.Count == 12);
            story.On = false;
            Shot("1-待机");
            Tab("optionTab");
            Program.Check("设置页的状态", model.PluginText.Contains("最新") && model.LoaderText == "已安装");
            Program.Check("选项默认值", model.Options.Select(o => o.On).SequenceEqual(new[] { true, true, false, true, true, true, true, false }) && model.StoryStages == "10");
            model.Options[0].On = false;
            model.StoryStages = "abc";
            model.StoryStages = "3";
            var saved = Settings.Load();
            Program.Check("选项存下来了", saved.Option("auto_battle", "switchParty") is false && saved.Option("story", "stages") is 3.0);
            Click("自动查找");
            Shot("2-选项");
            model.SetDir(root);
            var before = model.Characters.First(c => c.On).Number;
            model.NextCharacter();
            Program.Check("换角色会记住", Settings.Load().Navigator == before % 11 + 1 && model.Characters.Count(c => c.On) == 1);
            Tab("dailyTab");

            // 跑起来
            Click("开始");
            Program.Check("开始后显示停止", model.IsRunning && !model.CanStart);
            Until("第二项在跑", () => model.Headline == "受取箱" && model.Subline == "第 2 步", 30);
            Program.Check("任务列表换成插件给的", model.Tasks.Any(t => t.Name == "新加的任务"));
            Program.Check("本轮列表", model.Steps.Count == 10 && model.Steps[0].Status == "done" && model.Steps[1].Status == "running" && model.Steps[2].Status == "waiting", string.Join(",", model.Steps.Select(s => s.Status)));
            Program.Check("正在跑的卡片亮着", model.Mood == "run" && model.ShowGauge && model.Tasks.Single(t => t.Running).Info.Id == "inbox", model.Mood);
            Program.Check("日志看得见字", Find<TextBlock>(window).Any(t => t.IsVisible && t.Text == "[受取箱] 第 2 步"));
            Shot("3-运行中");
            Shot("3-运行中-200%", 192);
            Tab("logTab");
            Program.Check("日志能筛选", model.FilteredLogs.Count == model.Logs.Count);
            model.LogLevel = "error";
            Program.Check("只看错误", model.FilteredLogs.Cast<LogLine>().All(l => l.Level == "error"));
            model.LogLevel = "all";
            Shot("3-日志");
            Tab("dailyTab");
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
            Program.Check("总结写在最上面", model.Headline == "完成 7 项，2 项要你处理，1 项还没解锁", model.Headline);
            Program.Check("原因直接看得到", model.Steps.Any(s => s.Label == "要你处理" && s.Detail.Contains("服务条款")));
            Program.Check("定时提示", model.ScheduleHint.StartsWith("下次"), model.ScheduleHint);
            Shot("4-跑完有要处理的");
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Shot("5-最小窗口");
            window.Close();
            Open();
            Program.Check("重开后还看得到今天那一轮", model.Headline.StartsWith("完成 7 项") && model.StepsNote.EndsWith("跑完") && model.Mood == "warn", model.Headline + model.StepsNote);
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
            Program.Check("最后全部完成", model.Headline == "完成 9 项，1 项还没解锁" && model.Mood == "done" && model.StartButton == "再跑一次", model.Headline + model.Mood);
            Shot("6-全部跑完");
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
