using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;

namespace AliceGearAssistant.Launcher
{
    /// <summary>有新版本时弹出来，把没更新过的每一版改了什么列全。属于主窗口，但不挡住它。</summary>
    public partial class UpdateWindow : Window
    {
        readonly MainModel model;

        public UpdateWindow(Window owner, MainModel model, List<Release> releases)
        {
            this.model = model;
            Owner = owner;
            // 人在用别的程序时不抢焦点
            ShowActivated = owner.IsActive;
            DataContext = new { Versions = $"当前 {UpdateCheck.Current}，最新 {releases[0].Version}", Releases = releases };
            InitializeComponent();
            MainWindow.FitMaximized(this, body);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            // 主窗口靠着屏幕边，或者屏幕很小时，按钮也要露在外面
            Loaded += (_, __) => Native.KeepOnScreen(new WindowInteropHelper(this).Handle, new WindowInteropHelper(owner).Handle);
        }

        void Cancel(object sender, RoutedEventArgs e) => Close();

        void Accept(object sender, RoutedEventArgs e)
        {
            Close();
            model.OpenReleases();
        }

        /// <summary>不管怎么关的，勾了“不再提示”都算数。</summary>
        protected override void OnClosed(EventArgs e)
        {
            if (never.IsChecked == true) model.CheckUpdates = false;
            base.OnClosed(e);
        }
    }
}
