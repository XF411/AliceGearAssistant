using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AliceGearAssistant.Launcher
{
    public partial class MainWindow : Window
    {
        readonly MainModel model;

        public MainWindow(MainModel model)
        {
            this.model = model;
            model.PickDir = () => PickDir(this, null);
            model.Failed = message => MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            DataContext = model;
            InitializeComponent();
            FitMaximized(this, body);
            // 小屏幕或高缩放时放不下默认大小：按工作区收小，标题栏要露在外面
            var room = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, room.Width);
            MinHeight = Math.Min(MinHeight, room.Height);
            Width = Math.Min(Width, room.Width);
            Height = Math.Min(Height, room.Height);
            // 输入框没按回车、也没点别处时，切走或关掉窗口也要生效
            Deactivated += (_, __) => CommitFocused();
            PreviewMouseDown += (_, e) => { if (Keyboard.FocusedElement is TextBox box && !box.IsMouseOver) CommitFocused(); };
            Loaded += async (_, __) => await model.Watch();
            ContentRendered += FirstDisplay;
            async void FirstDisplay(object sender, EventArgs args)
            {
                ContentRendered -= FirstDisplay;
                ShowUpdates(await model.FindUpdates());
            }
            Activated += (_, __) => model.CheckFolder();
            model.Logs.CollectionChanged += (_, e) => { FollowLog(logList, e); FollowLog(fullLog, e); };
            // 每换一项，让正在跑的那项露出来
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(model.Headline)) return;
                var row = stepList.ItemContainerGenerator.ContainerFromItem(model.Steps.FirstOrDefault(s => s.Status == "running") ?? new StepItem()) as FrameworkElement;
                row?.BringIntoView(new Rect(0, 0, 1, row.ActualHeight * 3));
            };
        }

        /// <summary>自己画标题栏的窗口，最大化会超出屏幕一圈边框的宽度，内容要往里收。</summary>
        internal static void FitMaximized(Window window, FrameworkElement body) =>
            window.StateChanged += (_, __) => body.Margin = new Thickness(window.WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness.Left + 4 : 0);

        /// <summary>再次打开程序时，把已经开着的窗口叫出来。</summary>
        public void ComeBack()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>有新版本就弹窗。它不挡住主窗口，定时的日常照样能开始。</summary>
        void ShowUpdates(List<Release> found)
        {
            // 查的时候可能已经把程序关了
            if (found.Count == 0 || !IsVisible || !model.CheckUpdates) return;
            if (WindowState != WindowState.Minimized) { new UpdateWindow(this, model, found).Show(); return; }
            // 最小化着就等人把窗口叫出来再弹
            void Later(object sender, EventArgs e)
            {
                if (WindowState == WindowState.Minimized) return;
                StateChanged -= Later;
                if (model.CheckUpdates) new UpdateWindow(this, model, found).Show();
            }
            StateChanged += Later;
        }

        /// <summary>日志停在底部时跟着滚；人往上翻看时不打扰。</summary>
        void FollowLog(ListBox list, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add) return;
            var scroll = Scroller(list);
            if (scroll != null && scroll.VerticalOffset < scroll.ScrollableHeight - 40) return;
            ToEnd(list);
        }

        void ToEnd(ListBox list) => Dispatcher.BeginInvoke(new Action(() => { if (list.Items.Count > 0) list.ScrollIntoView(list.Items[list.Items.Count - 1]); }), System.Windows.Threading.DispatcherPriority.Background);

        void CommitFocused() => (FocusManager.GetFocusedElement(this) as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        static ScrollViewer Scroller(DependencyObject at)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(at, i);
                if ((child as ScrollViewer ?? Scroller(child)) is ScrollViewer found) return found;
            }
            return null;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (model.IsInstalling)
            {
                e.Cancel = true;
                base.OnClosing(e);
                return;
            }
            CommitFocused();
            if (model.IsRunning && MessageBox.Show(this, "任务还在跑。关掉本程序后，游戏里的任务会继续，但不会再自动重启或关闭游戏。\n\n确定关掉吗？", "AliceGearAssistant", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                e.Cancel = true;
            else model.Close();
            base.OnClosing(e);
        }

        void ShowPage(object sender, RoutedEventArgs e)
        {
            // 初始化时第一个页签先于标题创建
            Dispatcher.BeginInvoke(new Action(() =>
            {
                pageTitle.Text = dailyTab.IsChecked == true ? "日常" : residentTab.IsChecked == true ? "常驻" : optionTab.IsChecked == true ? "选项" : "日志";
                pageEn.Text = dailyTab.IsChecked == true ? "DAILY SUPPORT" : residentTab.IsChecked == true ? "ALWAYS ON" : optionTab.IsChecked == true ? "SYSTEM OPTION" : "OPERATION LOG";
                if (logTab.IsChecked == true) ToEnd(fullLog);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        void PickLevel(object sender, RoutedEventArgs e)
        {
            model.LogLevel = (string)((RadioButton)sender).Tag;
            if (fullLog != null) ToEnd(fullLog);
        }

        void NextCharacter(object sender, RoutedEventArgs e) => model.NextCharacter();
        void PickCharacter(object sender, RoutedEventArgs e) => model.PickCharacter(((CharacterItem)((FrameworkElement)sender).DataContext).Number);
        void LessStages(object sender, RoutedEventArgs e) => Stages(-1);
        void MoreStages(object sender, RoutedEventArgs e) => Stages(1);
        void Stages(int by)
        {
            CommitFocused();
            model.StoryStages = (int.Parse(model.StoryStages) + by).ToString();
        }

        void Minimize(object sender, RoutedEventArgs e)
        {
            CommitFocused();
            WindowState = WindowState.Minimized;
        }

        void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void CloseWindow(object sender, RoutedEventArgs e) => Close();

        async void Start(object sender, RoutedEventArgs e) => await model.Start();
        async void Stop(object sender, RoutedEventArgs e) => await model.Stop();
        void ToggleGame(object sender, RoutedEventArgs e) => model.ToggleGame();
        void NoticeAction(object sender, RoutedEventArgs e) => model.ActOnNotice();
        void ResetTasks(object sender, RoutedEventArgs e) => model.ResetTasks();
        void OpenLogs(object sender, RoutedEventArgs e) => MainModel.OpenLogs();
        async void InstallPlugin(object sender, RoutedEventArgs e) => await model.Install();
        void DetectDir(object sender, RoutedEventArgs e) => model.SetDir("");

        /// <summary>输入框里按回车就生效，不用等焦点离开。</summary>
        void Commit(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ((TextBox)sender).GetBindingExpression(TextBox.TextProperty).UpdateSource();
        }

        async void RemovePlugin(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "会卸载助手，你的设置会留下，运行记录移到游戏文件夹里的 AliceGear-保留。\n助手装的 BepInEx 没有别的插件在用时，会一起移除；你自己装的不动。\n安装前手动放进去的助手插件不会放回去。\n\n确定卸载吗？", "AliceGearAssistant", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                await model.Remove();
        }

        void PickDir(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择游戏目录里的 alice_main.exe", Filter = "游戏主程序|alice_main.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) model.SetDir(Path.GetDirectoryName(dialog.FileName));
        }

        void CopyLog(object sender, KeyEventArgs e)
        {
            var list = (ListBox)sender;
            if (e.Key == Key.Escape) list.SelectedItems.Clear();
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
            var lines = list.SelectedItems.Cast<LogLine>().OrderBy(l => model.Logs.IndexOf(l)).Select(l => l.ToString());
            try { Clipboard.SetDataObject(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
    }
}
