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

        /// <summary>检查新版本的窗口、常驻页、选项页。单独一组，存图时不用跑整套。</summary>
        public static void Pages(string shotDir, string artDir, Action<string> prepare, Action stop) => Start(shotDir, artDir, prepare, (root, fresh) => Pages(root, fresh, stop));

        static void Pages(string root, Action<string> fresh, Action stop)
        {
            // ───── 检查新版本 ─────
            fresh("normal");
            new Settings { GameDir = root }.Save();
            var asked = new System.Collections.Generic.List<int>();
            var opened = new System.Collections.Generic.List<string>();
            var (fetch, browse, current) = (UpdateCheck.Fetch, UpdateCheck.Browse, UpdateCheck.Current);
            UpdateCheck.Browse = opened.Add;
            UpdateCheck.Current = "0.1.0-beta.3";
            UpdateWindow Popup() => window.OwnedWindows.OfType<UpdateWindow>().SingleOrDefault();
            string Texts(UpdateWindow w) => string.Join("\n", Find<TextBlock>(w).Select(t => t.Text));

            UpdateCheck.Fetch = UpdateTests.Serve(Sample(1), asked);
            Open();
            Until("有新版本就弹窗", () => Popup() != null, 5);
            var popup = Popup();
            Program.Check("写明当前和最新", Texts(popup).Contains("当前 0.1.0-beta.3，最新 0.1.0-beta.4"), Texts(popup));
            Program.Check("不抢焦点，也不挡住主窗口", !popup.ShowActivated && !popup.IsActive && window.IsEnabled && model.CanStart);
            Shot("更新-一版", on: popup);
            Tab("optionTab");
            Program.Check("开着它主窗口照样能用", window.FindName("optionPage") is ScrollViewer page && page.IsVisible);
            Click("取消", popup);
            Program.Check("取消就关掉，什么都不做", Popup() == null && model.CheckUpdates && opened.Count == 0);
            window.Close();
            Program.Check("启动一次只查一次", asked.Count == 1, asked.Count.ToString());

            UpdateCheck.Fetch = UpdateTests.Serve(Sample(30), asked);
            Open();
            popup = Popup();
            Program.Check("下次启动还会提示", popup != null);
            var scroll = (ScrollViewer)popup.FindName("scroll");
            var seen = Texts(popup);
            Program.Check("30 版全在里面", Enumerable.Range(4, 30).All(i => seen.Contains("0.1.0-beta." + i + "\n")) && scroll.ScrollableHeight > 0);
            Program.Check("没有一行被截短或伸到外面", Find<TextBlock>(scroll).All(t => t.TextTrimming == TextTrimming.None && t.TransformToAncestor(scroll).Transform(new Point(t.ActualWidth, 0)).X <= scroll.ViewportWidth + 1));
            Shot("更新-30版-开头", on: popup);
            scroll.ScrollToEnd();
            Wait(0.2);
            var bottom = Find<TextBlock>(scroll).Last(t => t.Text.Length > 0);
            Program.Check("能滚到最后一行", bottom.TransformToAncestor(scroll).Transform(new Point(0, bottom.ActualHeight)).Y <= scroll.ActualHeight, bottom.Text);
            Shot("更新-30版-滚到底", on: popup);
            popup.Width = popup.MinWidth;
            popup.Height = popup.MinHeight;
            Wait(0.2);
            var body = (FrameworkElement)popup.Content;
            Program.Check("缩到最小，按钮和勾选框都在", Find<Button>(popup).Cast<FrameworkElement>().Concat(Find<CheckBox>(popup)).All(b => new Rect(0, 0, body.ActualWidth, body.ActualHeight).Contains(b.TransformToAncestor(body).TransformBounds(new Rect(b.RenderSize)))) && scroll.ActualHeight > 60, scroll.ActualHeight.ToString());
            Shot("更新-最小", on: popup);
            ((CheckBox)popup.FindName("never")).IsChecked = true;
            Click("取消", popup);
            Program.Check("勾了“不再提示”，点取消也算数", !model.CheckUpdates && !Settings.Load().CheckUpdates && opened.Count == 0);
            window.Close();

            asked.Clear();
            Open();
            Program.Check("关掉以后一个请求都不发", Popup() == null && asked.Count == 0);
            Tab("optionTab");
            var again = Find<CheckBox>(window).Single(c => c.IsVisible && System.Windows.Automation.AutomationProperties.GetName(c) == "启动时检查新版本");
            Program.Check("选项页看得到已经关了", again.IsChecked == false);
            again.IsChecked = true;
            Program.Check("能在选项页找回来", Settings.Load().CheckUpdates);
            Shot("选项");
            window.Close();

            Open();
            Click("确定", Popup());
            Program.Check("确定打开发布页并关窗", Popup() == null && opened.SingleOrDefault() == "https://github.com/XF411/AliceGearAssistant/releases" && model.CheckUpdates, string.Join(",", opened));
            window.Close();

            // 查到时窗口正最小化着：等人叫出来再弹
            var answer = new System.Threading.Tasks.TaskCompletionSource<string>();
            UpdateCheck.Fetch = _ => answer.Task;
            Open();
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            ShowWindow(handle, 7 /* 最小化，不激活 */);
            answer.SetResult(UpdateTests.Serve(Sample(1))(1).Result);
            Wait(0.5);
            Program.Check("最小化时先不弹", window.WindowState == WindowState.Minimized && Popup() == null);
            ShowWindow(handle, 4 /* 还原，不激活 */);
            Until("还原后弹出来", () => Popup() != null, 3);
            window.Close();

            // 靠着屏幕边、比屏幕还大时，都要收进屏幕里。用完全透明的窗口试
            var room = SystemParameters.WorkArea;
            var ghost = new Window { WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = room.Right - 100, Top = room.Bottom - 80, Width = 640, Height = 600 };
            ghost.Show();
            var ghostHandle = new System.Windows.Interop.WindowInteropHelper(ghost).Handle;
            var keep = typeof(MainWindow).Assembly.GetType("AliceGearAssistant.Launcher.Native").GetMethod("KeepOnScreen");
            bool Inside() { Wait(0.1); return ghost.Left >= room.Left - 1 && ghost.Top >= room.Top - 1 && ghost.Left + ghost.ActualWidth <= room.Right + 1 && ghost.Top + ghost.ActualHeight <= room.Bottom + 1; }
            keep.Invoke(null, new object[] { ghostHandle, ghostHandle });
            Program.Check("伸出屏幕的窗口挪回来", Inside() && ghost.ActualHeight == 600, new Rect(ghost.Left, ghost.Top, ghost.ActualWidth, ghost.ActualHeight).ToString());
            ghost.Height = room.Height + 300;
            Wait(0.1);
            keep.Invoke(null, new object[] { ghostHandle, ghostHandle });
            Program.Check("比屏幕高的窗口缩进来", Inside(), new Rect(ghost.Left, ghost.Top, ghost.ActualWidth, ghost.ActualHeight).ToString());
            ghost.Close();
            Maximized();

            // 什么怪内容都不能让程序出错
            UpdateCheck.Fetch = UpdateTests.Serve(new[] { UpdateTests.Item("v0.1.0-beta.5", "<b>粗</b> <color=red>红</color>\n{Binding X}\n\ud800 \u0000\u202e 反 " + new string('长', 30000) + "\n" + new string('w', 5000)), UpdateTests.Item("v0.1.0-beta.4") });
            Open();
            Program.Check("怪内容只当文字显示", Popup() != null && Texts(Popup()).Contains("<b>粗</b> <color=red>红</color>") && Texts(Popup()).Contains("这一版没有写修改内容"));
            ((CheckBox)Popup().FindName("never")).IsChecked = true;
            window.Close();
            Program.Check("直接关掉主窗口，勾选也算数", !Settings.Load().CheckUpdates);
            new Settings { GameDir = root }.Save();
            (UpdateCheck.Fetch, UpdateCheck.Browse, UpdateCheck.Current) = (fetch, browse, current);

            // ───── 常驻 ─────
            Open();
            Tab("residentTab");
            ResidentItem Row(string key) => model.Residents.Single(r => r.Key == key);
            string States() => string.Join(",", model.Residents.Select(r => r.State + ":" + r.Detail));
            Program.Check("默认只开静音，没开游戏时写明什么时候生效", !Row("analyze").On && !Row("battle").On && Row("mute").On && Row("mute").Detail == "游戏启动后生效" && Row("analyze").Label == "已关闭", States());
            Row("analyze").On = true;
            Program.Check("没开游戏也能先开", Settings.Load().Resident["analyze"] is true && Row("analyze").Detail == "游戏启动后生效", States());
            Shot("常驻-没开游戏");
            Process.Start(new ProcessStartInfo(Path.Combine(root, "alice_main.exe")) { UseShellExecute = false, WorkingDirectory = root }).Dispose();
            var sent = Path.Combine(root, "resident.log");
            Until("连上后把开关发过去", () => Row("analyze").State == "waiting", 15);
            Program.Check("只发一次", File.ReadAllLines(sent).Length == 1, File.ReadAllText(sent));
            File.WriteAllText(Path.Combine(root, "hotkey"), "");
            Until("在游戏里按 Ctrl+F8，这边跟着变", () => Row("battle").On && Row("battle").State == "waiting", 5);
            Program.Check("并且存下来", Settings.Load().Resident["battle"] is true);
            Shot("常驻");
            Find<CheckBox>(window).First(c => c.IsVisible && c.DataContext == Row("battle")).IsChecked = false;
            Until("在这边关，只发改的那个", () => Row("battle").State == "off" && File.ReadAllLines(sent).Last() == "{\"battle\":false}", 5);
            File.WriteAllText(Path.Combine(root, "blocked"), "没能选中贝壳");
            Until("要人处理的写明原因，也显示在提示条上", () => Row("analyze").State == "blocked" && model.SayTitle == "循环解析停下了" && model.SayText.Contains("没能选中贝壳"), 5);
            Shot("常驻-要处理");
            File.Delete(Path.Combine(root, "blocked"));
            foreach (var on in new[] { false, true }) { Find<CheckBox>(window).First(c => c.IsVisible && c.DataContext == Row("analyze")).IsChecked = on; Wait(0.3); }
            Until("关掉再打开就重新来过，提示条也收起来", () => Row("analyze").State == "waiting" && !model.HasNotice, 5);
            Click("开始");
            Until("日常在跑时写着先让开", () => Row("analyze").State == "paused" && model.IsRunning, 15);
            Until("跑完接着等", () => !model.IsRunning && Row("analyze").State == "waiting", 40);
            Program.Check("日常里没有循环解析", model.Tasks.All(t => t.Info.Id != Plan.Retired) && model.Steps.All(s => s.Name != "循环解析"));
            window.Close();
            stop();

            fresh("oldplugin");
            new Settings { GameDir = root }.Save();
            Open();
            Process.Start(new ProcessStartInfo(Path.Combine(root, "alice_main.exe")) { UseShellExecute = false, WorkingDirectory = root }).Dispose();
            Until("旧插件没有这个接口，提示先更新", () => model.SayTitle == "先更新插件" && Row("mute").State == "blocked" && Row("mute").Detail.Contains("更新"), 15);
            Until("旧插件给的循环解析也不进日常列表", () => model.Tasks.Any(t => t.Name == "新加的任务") && model.Tasks.All(t => t.Info.Id != Plan.Retired), 5);
            window.Close();
            stop();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);

        /// <summary>最大化会抢前台，所以另开一张看不见的桌面，在上面用真窗口试。</summary>
        static void Maximized()
        {
            string trouble = "没跑完", spots = "";
            var desktop = CreateDesktop("aga-launcher-test", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* 全部权限 */, IntPtr.Zero);
            var thread = new Thread(() =>
            {
                try
                {
                    if (!SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
                    var releases = UpdateCheck.Newer("0.1.0-beta.3", UpdateTests.Serve(Sample(30))).GetAwaiter().GetResult();
                    var owner = new Window { Left = 0, Top = 0, Width = 700, Height = 600, WindowStartupLocation = WindowStartupLocation.Manual };
                    owner.Show();
                    var popup = new UpdateWindow(owner, null, releases);
                    popup.Show();
                    popup.WindowState = WindowState.Maximized;
                    Wait(0.3);
                    var scale = PresentationSource.FromVisual(popup).CompositionTarget.TransformFromDevice;
                    var room = SystemParameters.WorkArea;
                    room.Inflate(0.5, 0.5);
                    var parts = Find<Button>(popup).Cast<FrameworkElement>().Concat(Find<CheckBox>(popup)).Concat(Find<System.Windows.Controls.Primitives.ScrollBar>(popup)).Where(p => p.IsVisible).ToList();
                    spots = string.Join(" ", parts.Select(p => new Rect(scale.Transform(p.PointToScreen(new Point())), scale.Transform(p.PointToScreen(new Point(p.ActualWidth, p.ActualHeight))))).Where(r => !room.Contains(r)));
                    trouble = parts.Count < 5 ? "只找到 " + parts.Count + " 个" : popup.WindowState != WindowState.Maximized ? "没有最大化" : null;
                    popup.WindowState = WindowState.Normal;
                    Wait(0.1);
                    if (((FrameworkElement)popup.Content).Margin != new Thickness()) trouble = trouble ?? "还原后边距没有收回去";
                    popup.Close();
                    owner.Close();
                }
                catch (Exception e) { trouble = e.ToString(); }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            CloseDesktop(desktop);
            Program.Check("更新窗口最大化时能打开", trouble == null, trouble);
            Program.Check("更新窗口最大化时，按钮、勾选框和滚动条都在屏幕里", spots.Length == 0, spots);
        }

        /// <summary>编出来的发布列表，内容有长有短，照着平时的写法。</summary>
        static object[] Sample(int versions)
        {
            var bodies = new[]
            {
                "## 更新内容\n\n- 单人联机改成选当天推荐等级最高的关，打完留在房间里接着打，够次数再回来核对。\n- “常驻”页可以随时开关**循环解析**、**战斗辅助**和**最小化静音**，和日常分开。\n- 修好了战斗辅助开着时画面变卡。\n\n### 升级说明\n\n1. 先关掉游戏和旧程序。\n2. 用新的 `AliceGearAssistant.exe` 换掉旧的，再点“开始”，插件会自动更新。\n   设置和运行记录会留下。\n\n## 校验值\n\n" + new string('a', 64),
                "修正了一个小问题。",
                "",
                "## 更新内容\n\n- 启动时会检查新版本，见[说明](https://example.com)。\n  - 不想看到就勾“不再提示”，以后能在“选项”页找回来。\n- 曜日活动先满足关卡武器条件，再兼顾每日任务指定的武器，打完保留最后使用的队伍；队伍不齐、票不够、星没拿满都会写在这一轮的结果里，不会悄悄跳过。\n- 受取箱超过上限的留在箱子里。",
            };
            return Enumerable.Range(4, versions).Reverse().Select(i => UpdateTests.Item("v0.1.0-beta." + i, bodies[(i - 4) % bodies.Length], true, at: new DateTime(2026, 11, 20, 4, 0, 0, DateTimeKind.Utc).AddDays(i).ToString("o")))
                .Concat(new[] { UpdateTests.Item("v0.1.0-beta.3", "旧的") }).ToArray();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int how);

        static void Click(RadioButton tab)
        {
            tab.IsChecked = true;
            Wait(0.1);
        }

        public static void Run(string shotDir, string artDir, Action<string> prepare, Action stop) => Start(shotDir, artDir, prepare, (root, fresh) => { Run(root, fresh); Pages(root, fresh, stop); });

        static void Start(string shotDir, string artDir, Action<string> prepare, Action<string, Action<string>> tests)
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
            tests(root, fresh);
        }

        static void Run(string root, Action<string> fresh)
        {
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
            Program.Check("选项默认值", model.Options.Select(o => o.On).SequenceEqual(new[] { true, true, false, true, true, true, false }) && model.StoryStages == "10");
            model.Options[0].On = false;
            model.StoryStages = "abc";
            model.StoryStages = "3";
            var saved = Settings.Load();
            Program.Check("选项存下来了", saved.Option("auto_battle", "switchParty") is false && saved.Option("story", "stages") is 3.0);
            // 不点“自动查找”：它会找到电脑上真的游戏，正开着的话就连上去了
            Shot("2-选项");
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

        static void Click(string text, Window on = null)
        {
            var button = Find<Button>(on ?? window).FirstOrDefault(b => b.IsVisible && b.IsEnabled && b.Content as string == text);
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

        static void Shot(string name, double dpi = 96, Window on = null)
        {
            on = on ?? window;
            if (shots == null) return;
            Wait(0.4);
            var body = (FrameworkElement)on.Content;
            var bitmap = new RenderTargetBitmap((int)(body.ActualWidth * dpi / 96), (int)(body.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var d = back.RenderOpen()) d.DrawRectangle(on.Background, null, new Rect(0, 0, body.ActualWidth, body.ActualHeight));
            bitmap.Render(back);
            bitmap.Render(body);
            var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
            using (var file = File.Create(Path.Combine(shots, name + ".png"))) png.Save(file);
        }
    }
}
