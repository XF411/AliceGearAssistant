using System;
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
            Loaded += async (_, __) => await model.Watch();
            Activated += (_, __) => model.CheckFolder();
            model.Logs.CollectionChanged += FollowLog;
            // 每换一项，让正在跑的那项露出来
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(model.StepsNote)) return;
                var row = stepList.ItemContainerGenerator.ContainerFromItem(model.Steps.FirstOrDefault(s => s.Status == "running") ?? new StepItem()) as FrameworkElement;
                row?.BringIntoView(new Rect(0, 0, 1, row.ActualHeight * 3));
            };
        }

        /// <summary>再次打开程序时，把已经开着的窗口叫出来。</summary>
        public void ComeBack()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>日志停在底部时跟着滚；人往上翻看时不打扰。</summary>
        void FollowLog(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || logList.SelectedItems.Count > 0) return;
            var scroll = Scroller(logList);
            if (scroll != null && scroll.VerticalOffset < scroll.ScrollableHeight - 40) return;
            Dispatcher.BeginInvoke(new Action(() => { if (logList.Items.Count > 0) logList.ScrollIntoView(logList.Items[logList.Items.Count - 1]); }), System.Windows.Threading.DispatcherPriority.Background);
        }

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
            if (model.IsRunning && MessageBox.Show(this, "任务还在跑。关掉本程序后，游戏里的任务会继续，但不会再自动重启或关闭游戏。\n\n确定关掉吗？", "AliceGearAssistant", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                e.Cancel = true;
            else model.Close();
            base.OnClosing(e);
        }

        async void Start(object sender, RoutedEventArgs e) => await model.Start();
        async void Stop(object sender, RoutedEventArgs e) => await model.Stop();
        void ToggleGame(object sender, RoutedEventArgs e) => model.ToggleGame();
        void NoticeAction(object sender, RoutedEventArgs e) => model.ActOnNotice();
        void ResetTasks(object sender, RoutedEventArgs e) => model.ResetTasks();
        void OpenLogs(object sender, RoutedEventArgs e) => MainModel.OpenLogs();
        void OpenGameDir(object sender, RoutedEventArgs e) => model.OpenGameDir();
        void OpenLoaderPage(object sender, RoutedEventArgs e) => MainModel.OpenLoaderPage();
        void InstallPlugin(object sender, RoutedEventArgs e) => model.Install();
        void DetectDir(object sender, RoutedEventArgs e) => model.SetDir("");

        /// <summary>输入框里按回车就生效，不用等焦点离开。</summary>
        void Commit(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ((TextBox)sender).GetBindingExpression(TextBox.TextProperty).UpdateSource();
        }

        void RemovePlugin(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(this, "会删掉游戏目录里 BepInEx\\plugins\\AliceGearAssistant 这个文件夹，包括里面的运行记录。BepInEx 和别的插件不动。\n\n确定移除吗？", "AliceGearAssistant", MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                model.Remove();
        }

        void PickDir(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择游戏目录里的 alice_main.exe", Filter = "游戏主程序|alice_main.exe", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) model.SetDir(Path.GetDirectoryName(dialog.FileName));
        }

        void CopyLog(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) logList.SelectedItems.Clear();
            if (e.Key != Key.C || Keyboard.Modifiers != ModifierKeys.Control) return;
            var lines = logList.SelectedItems.Cast<LogLine>().OrderBy(l => model.Logs.IndexOf(l)).Select(l => l.ToString());
            try { Clipboard.SetDataObject(string.Join(Environment.NewLine, lines)); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
    }
}
