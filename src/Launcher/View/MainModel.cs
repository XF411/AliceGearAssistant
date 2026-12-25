using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Shell;

namespace AliceGearAssistant.Launcher
{
    /// <summary>主窗口的全部状态。每秒跟着 GameLink 更新一次。</summary>
    public sealed class MainModel : Bindable
    {
        const int KeepLog = 1500;

        readonly Settings settings;
        readonly Journal log = new Journal();
        readonly GameLink link;
        readonly DailyRun.Limits limits;
        DailyRun run;
        RunReport last;
        GameFolder folder;
        PluginState plugin;
        string loaderProblem, settingsProblem;
        DateTime scheduleChecked = DateTime.Now;
        TimeSpan scheduleSteady = Steady.Now;
        bool closed, asked;

        public MainModel(DailyRun.Limits limits = null)
        {
            this.limits = limits;
            log.Added += line =>
            {
                Logs.Add(line);
                if (Logs.Count > KeepLog) Logs.RemoveAt(0);
            };
            try { settings = Settings.Load(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { settings = new Settings(); settingsProblem = "读不到设置：" + e.Message; }
            last = RunReport.Last();
            Options = AllOptions();
            link = new GameLink(() => folder, log);
            link.Updated += Update;
            CheckFolder();
            Update();
        }

        public ObservableCollection<TaskItem> Tasks { get; } = new ObservableCollection<TaskItem>();
        public ObservableCollection<StepItem> Steps { get; } = new ObservableCollection<StepItem>();
        public ObservableCollection<LogLine> Logs { get; } = new ObservableCollection<LogLine>();

        /// <summary>窗口打开后调用，开始每秒查看游戏。</summary>
        public Task Watch() => link.Watch(() => closed);
        public void Close() => closed = true;

        // ───── 顶部 ─────

        string headline = "", subline = "", gameText = "", notice, noticeButton, stepsTitle, stepsNote;
        Brush tone = Tones.Off, gameTone = Tones.Off;
        double progress;
        TaskbarItemProgressState taskbar;

        public string Title => (IsRunning ? Headline + " - " : "") + "アリス・ギア・アイギス 日常助手";
        public string Headline { get => headline; private set { if (Set(ref headline, value)) Changed(nameof(Title)); } }
        public string Subline { get => subline; private set => Set(ref subline, value); }
        public Brush Tone { get => tone; private set => Set(ref tone, value); }
        public string GameText { get => gameText; private set => Set(ref gameText, value); }
        public Brush GameTone { get => gameTone; private set => Set(ref gameTone, value); }
        public double Progress { get => progress; private set => Set(ref progress, value); }
        public TaskbarItemProgressState TaskbarState { get => taskbar; private set => Set(ref taskbar, value); }
        public string StepsTitle { get => stepsTitle; private set => Set(ref stepsTitle, value); }
        public string StepsNote { get => stepsNote; private set => Set(ref stepsNote, value); }
        public bool NoSteps => Steps.Count == 0;

        /// <summary>插件里有一轮在跑，不管是谁开始的。</summary>
        bool PluginRunning => link.Now.Status != null && !link.Now.Status.Idle;
        public bool IsRunning => run != null || PluginRunning;
        public bool CanStart => !IsRunning;
        public bool CanStop => IsRunning && !(run?.Stopping ?? link.Now.Status.State == "stopping");
        public string StopButton => CanStop ? "停止" : "正在停止…";
        public bool HasWindow => link.Now.Window != IntPtr.Zero;
        public string WindowButton => link.Now.Minimized ? "显示游戏" : "最小化游戏";

        void Update()
        {
            CheckSchedule();
            var s = link.Now;
            FillTasks();
            if (s.Client != null && s.State == LinkState.Ready && !asked && run == null) { asked = true; _ = LoadTasks(s.Client); }
            if (s.Client == null) asked = false;

            GameText = folder == null ? "没有游戏目录" : s.State == LinkState.NoGame ? "游戏没开" : s.State == LinkState.NoPlugin ? "游戏开着，插件还没连上"
                : s.State == LinkState.Silent ? "游戏没有响应" : "已连接，游戏 " + s.Client.Session.GameVersion;
            GameTone = s.State == LinkState.Ready ? Tones.Good : s.State == LinkState.NoGame ? Tones.Off : Tones.Warn;
            ShowRun(s);
            ShowNotice(s);
            foreach (var name in new[] { nameof(IsRunning), nameof(CanStart), nameof(CanStop), nameof(StopButton), nameof(HasWindow), nameof(WindowButton), nameof(ScheduleHint), nameof(CanInstall), nameof(Title) }) Changed(name);
        }

        void ShowRun(Snapshot s)
        {
            var live = PluginRunning && run?.Phase == null;
            if (run == null && !live) { ShowLast(); return; }

            var rows = run?.Kept.Select(FromResult).ToList() ?? new List<StepItem>();
            if (live)
            {
                rows.AddRange(s.Status.Results.Select(FromResult));
                if (s.Status.Task.Length > 0)
                    rows.Add(new StepItem { Name = NameOf(s.Status.Task), Status = "running", Detail = s.Status.Step, Took = s.Status.StartedAt is DateTimeOffset t ? Span((DateTimeOffset.Now - t).TotalSeconds) : "" });
                rows.AddRange(s.Status.Queue.Select(Waiting));
            }
            else rows.AddRange(Plan.Daily(settings.Known, settings.IsOn).Skip(rows.Count).Select(Waiting));
            var finished = rows.Count(r => r.Status != "running" && r.Status != "waiting");
            Fill(rows);
            StepsTitle = "本轮";
            StepsNote = $"{finished} / {rows.Count}";
            Tone = Tones.Busy;
            Headline = run?.Phase != null ? "正在准备" : s.Status.Task.Length > 0 ? "正在跑：" + NameOf(s.Status.Task) : "正在跑";
            Subline = run?.Phase ?? s.Status.Step;
            Progress = rows.Count == 0 ? 0 : (double)finished / rows.Count;
            TaskbarState = s.Dialog != null || s.State == LinkState.Silent ? TaskbarItemProgressState.Paused : live ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;

            StepItem Waiting(string id) => new StepItem { Name = NameOf(id), Status = "waiting", Detail = "", Took = "" };
        }

        void ShowLast()
        {
            TaskbarState = last != null && last.ExitCode != RunReport.Ok && !last.Stopped ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
            Progress = TaskbarState == TaskbarItemProgressState.Error ? 1 : 0;
            StepsTitle = "上一轮";
            if (last == null)
            {
                StepsTitle = "本轮";
                StepsNote = "";
                Tone = Tones.Off;
                var ready = folder != null && loaderProblem == null;
                Headline = ready ? "可以开始了" : "还差一步";
                Subline = ready ? "点“开始”会自动启动游戏，在后台跑完勾选的任务。" : "先按下面的提示准备好。";
                Fill(new List<StepItem>());
                return;
            }
            Tone = last.ExitCode == RunReport.Ok ? Tones.Good : last.Stopped ? Tones.Quiet : last.ExitCode == RunReport.NeedsHuman || last.ExitCode == RunReport.Maintenance ? Tones.Warn : Tones.Bad;
            Headline = last.Summary;
            Subline = last.Problem.Length > 0 ? last.Problem : $"{last.FinishedAt.LocalDateTime:M月d日 HH:mm} 跑完，用了 {Span((last.FinishedAt - last.StartedAt).TotalSeconds)}" + (last.Restarts > 0 ? $"，中途重启过 {last.Restarts} 次" : "");
            StepsNote = $"{last.StartedAt.LocalDateTime:M月d日 HH:mm}" + (last.Gem.Get("after") is double after ? $"　付费货币余额 {last.Gem.Number("before"):0} → {after:0}" : "");
            Fill(last.Results.Select(r => { var row = FromResult(r); row.Name = last.NameOf(r.Task); return row; }).ToList());
        }

        StepItem FromResult(TaskResult r) => new StepItem { Name = NameOf(r.Task), Status = r.Status, Detail = r.Detail, Took = r.Seconds > 0 ? Span(r.Seconds) : "" };
        string NameOf(string id) => settings.Known.FirstOrDefault(t => t.Id == id)?.Name ?? id;

        static string Span(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours} 小时 {t.Minutes} 分" : t.TotalMinutes >= 1 ? $"{t.Minutes} 分 {t.Seconds:00} 秒" : $"{t.Seconds} 秒";
        }

        /// <summary>逐行更新，不整个重建，免得滚动位置乱跳。</summary>
        void Fill(List<StepItem> rows)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (i == Steps.Count) { Steps.Add(rows[i]); continue; }
                Steps[i].Name = rows[i].Name;
                Steps[i].Status = rows[i].Status;
                Steps[i].Detail = rows[i].Detail;
                Steps[i].Took = rows[i].Took;
            }
            while (Steps.Count > rows.Count) Steps.RemoveAt(Steps.Count - 1);
            Changed(nameof(NoSteps));
        }

        // ───── 要人处理的事 ─────

        Action noticeAct;
        public string Notice { get => notice; private set { if (Set(ref notice, value)) Changed(nameof(HasNotice)); } }
        public string NoticeButton { get => noticeButton; private set { if (Set(ref noticeButton, value)) Changed(nameof(HasNoticeButton)); } }
        public bool HasNotice => Notice != null;
        public bool HasNoticeButton => NoticeButton != null;
        public bool NoticeNeedsDir => folder != null && loaderProblem != null && HasNotice;
        public void ActOnNotice() => noticeAct?.Invoke();

        /// <summary>需要窗口配合的动作。</summary>
        public Action PickDir = () => { };

        void ShowNotice(Snapshot s)
        {
            string text = null, button = null;
            noticeAct = null;
            if (s.Dialog != null) { text = "游戏弹出了系统消息框，点掉之前不会继续：" + s.Dialog; if (HasWindow) Offer("显示游戏", ShowGame); }
            else if (folder == null) { text = settings.GameDir.Length > 0 ? "设置里的游戏目录不对了，里面找不到 alice_main.exe。" : "没有自动找到游戏。请选择游戏目录（里面有 alice_main.exe）。"; Offer("选择…", PickDir); }
            else if (loaderProblem != null) { text = loaderProblem + "。"; Offer("打开官方发布页", OpenLoaderPage); }
            else if (plugin == PluginState.Missing)
            {
                text = "还没有把插件装进游戏。" + (s.Pid != 0 ? "请先关掉游戏。" : "只会新增一个本项目自己的文件夹，不改游戏原有文件。");
                Offer("安装插件", Install);
            }
            else if (settingsProblem != null) text = settingsProblem;
            else if (s.State == LinkState.NoPlugin && s.Uptime.TotalMinutes > 3) text = "游戏开着，但插件没有加载。请关掉游戏，再点“开始”。";
            else if (s.State == LinkState.Silent && s.Quiet.TotalSeconds > 20) text = $"游戏已经 {Span(s.Quiet.TotalSeconds)}没有响应。可能在加载，也可能卡住了。";
            else if (PluginRunning && s.Quiet.TotalMinutes >= 5) { text = $"已经 {Span(s.Quiet.TotalSeconds)}没有进展，停在“{s.Status.Step}”。可以看一眼游戏画面。"; if (HasWindow) Offer("显示游戏", ShowGame); }
            else if (s.Status?.Broken.Count > 0) text = "插件自检有不正常的地方，相关任务已停用：" + string.Join("；", s.Status.Broken);
            Notice = text;
            NoticeButton = button;
            Changed(nameof(NoticeNeedsDir));

            void Offer(string label, Action act) { button = label; noticeAct = act; }
        }

        // ───── 任务清单 ─────

        async Task LoadTasks(PluginClient client)
        {
            try { settings.Known = await client.Tasks(); }
            catch (Exception e) when (PluginClient.IsSilent(e) || e is PluginError) { asked = false; return; }
            FillTasks();
            Save();
        }

        void FillTasks()
        {
            if (Tasks.Select(t => (t.Info.Id, t.Name, t.Desc)).SequenceEqual(settings.Known.Select(t => (t.Id, t.Name, t.Desc)))) return;
            Tasks.Clear();
            foreach (var t in settings.Known) Tasks.Add(new TaskItem(t, settings, Save));
        }

        public void ResetTasks()
        {
            settings.Tasks.Clear();
            Tasks.Clear();
            FillTasks();
            Save();
        }

        // ───── 开始和停止 ─────

        public async Task Start()
        {
            if (IsRunning) return;
            CheckFolder();
            if (folder != null && loaderProblem == null && plugin == PluginState.Missing && link.Now.Pid == 0) Install();
            run = new DailyRun(link, settings, log, limits);
            Update();
            try
            {
                last = await run.Go(known => Plan.Daily(known, settings.IsOn), settings.ExitGame);
                last.Save();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { log.Warn("结果没有存下来：" + e.Message); }
            finally
            {
                run = null;
                CheckFolder();
                Save();
                Update();
            }
        }

        public async Task Stop()
        {
            if (run != null) run.Stop();
            else if (link.Now.Client != null)
                try { await link.Now.Client.Stop(); }
                catch (Exception e) when (PluginClient.IsSilent(e) || e is PluginError) { log.Warn("没能停止：" + e.Message); }
            Update();
        }

        public void ToggleGame()
        {
            if (link.Now.Minimized) ShowGame(); else Native.Minimize(link.Now.Window);
        }

        void ShowGame() => Native.Restore(link.Now.Window);

        // ───── 定时 ─────

        public bool ScheduleOn { get => settings.ScheduleOn; set { settings.ScheduleOn = value; Save(); Changed(); Changed(nameof(ScheduleHint)); } }
        public string ScheduleTime
        {
            get => settings.ScheduleTime;
            set
            {
                if (Schedule.TryParse(value, out var t)) { settings.ScheduleTime = t.ToString(@"hh\:mm"); Save(); }
                Changed();
                Changed(nameof(ScheduleHint));
            }
        }

        public string ScheduleHint
        {
            get
            {
                Schedule.TryParse(settings.ScheduleTime, out var at);
                var now = DateTime.Now;
                string Local(int japanHour) => new DateTimeOffset(now.Year, now.Month, now.Day, japanHour, 0, 0, TimeSpan.FromHours(9)).LocalDateTime.ToString("HH:mm");
                return settings.ScheduleOn ? $"下次：{(Schedule.Next(now, at).Date == now.Date ? "今天" : "明天")} {at:hh\\:mm}。本程序要开着，可以最小化。" : $"登录奖励和商店每天 {Local(15)} 刷新，每日任务 {Local(0)} 到期。";
            }
        }

        /// <summary>用 async void，出错才会报到界面上，不会悄悄丢掉。</summary>
        async void StartOnSchedule()
        {
            log.Info("定时到了，开始");
            await Start();
        }

        void CheckSchedule()
        {
            var now = DateTime.Now;
            var from = scheduleChecked;
            scheduleChecked = now;
            var passed = Steady.Now - scheduleSteady;
            scheduleSteady += passed;
            if (!settings.ScheduleOn || !Schedule.TryParse(settings.ScheduleTime, out var at)) return;
            if (Schedule.ClockMoved(from, now, passed))
            {
                log.Warn($"电脑时间被改成了 {now:MM-dd HH:mm}，定时按新的时间算，中间跳过的不补跑");
                return;
            }
            var due = Schedule.Due(from, now, at);
            if (due == null) return;
            if (due == false) log.Warn("错过了今天的定时（当时电脑在睡眠或程序卡住），没有补跑");
            else if (IsRunning) log.Warn("定时到了，但已经有一轮在跑，这次跳过");
            else StartOnSchedule();
        }

        // ───── 设置 ─────

        public bool ExitGame { get => settings.ExitGame; set { settings.ExitGame = value; Save(); Changed(); } }
        public bool Minimize { get => settings.Minimize; set { settings.Minimize = value; Save(); Changed(); } }
        public bool Restart { get => settings.Restart; set { settings.Restart = value; Save(); Changed(); } }

        /// <summary>插件的任务选项，默认值要和 docs/design.md 一致。</summary>
        public OptionItem[] Options { get; private set; }

        OptionItem[] AllOptions() => new[]
        {
            new OptionItem(settings, Save, "auto_battle", "switchParty", true, "戦術計画書：需要时换编队", "每日任务要求用指定武器时，换一队符合的再出击。"),
            new OptionItem(settings, Save, "auto_battle", "evenIfFull", true, "戦術計画書：金币、贝壳到了上限也继续打", "超出的会丢掉。不勾就停下来告诉你。"),
            new OptionItem(settings, Save, "story", "skipStory", true, "推主线：跳过剧情", "用游戏自带的跳过按钮。不勾就一句一句点过去。"),
            new OptionItem(settings, Save, "enter", "followGuides", true, "进主页：自动走完新解锁功能的引导", "引导会挡住主页。不勾就停下等你自己走。"),
            new OptionItem(settings, Save, "enter", "fullDownload", false, "进主页：游戏问要不要现在下载全部资源时，选是", "不勾就只下必需的，其余用到时再下。"),
        };

        public string StoryStages
        {
            get => (settings.Option("story", "stages") as double? ?? 10).ToString("0");
            set
            {
                if (int.TryParse(value, out var n) && n > 0 && n < 1000) { settings.SetOption("story", "stages", (double)n); Save(); }
                Changed();
            }
        }

        void Save()
        {
            try { settings.Save(); settingsProblem = null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { settingsProblem = "设置没有存下来：" + e.Message + " 请把程序放到能写入的文件夹里。"; }
        }

        /// <summary>空字符串表示自动查找。</summary>
        public void SetDir(string dir)
        {
            settings.GameDir = dir;
            Save();
            CheckFolder();
            Update();
        }

        /// <summary>重新检查游戏目录、BepInEx 和插件。窗口回到前面时也会调用。</summary>
        public void CheckFolder()
        {
            try
            {
                folder = settings.Folder();
                loaderProblem = folder?.LoaderProblem();
                plugin = folder?.Plugin() ?? PluginState.Missing;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { loaderProblem = "读不了游戏目录：" + e.Message; }
            foreach (var name in new[] { nameof(DirText), nameof(LoaderText), nameof(PluginText), nameof(PluginInstalled), nameof(InstallButton), nameof(CanInstall) }) Changed(name);
        }

        public string DirText => folder == null ? "没有找到" : folder.Root + (settings.GameDir.Length == 0 ? "（自动找到）" : "");
        public string LoaderText => folder == null ? "先选游戏目录" : loaderProblem ?? "已安装";
        public bool PluginInstalled => folder != null && plugin != PluginState.Missing;
        public string PluginText => folder == null || plugin == PluginState.Missing ? "没有安装" : "已安装 " + folder.InstalledVersion + (plugin == PluginState.Outdated ? "，和本程序带的不一样，下次启动游戏时自动更新" : "，是最新的");
        public string InstallButton => plugin == PluginState.Missing ? "安装" : plugin == PluginState.Outdated ? "更新" : "重新安装";
        public bool CanInstall => folder != null && loaderProblem == null && link.Now.Pid == 0 && run == null;
        public string About => "版本 " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + "。非官方工具，与 COLOPL、Pyramid 无关。使用第三方工具可能违反游戏条款，风险自负。";

        public void Install() => Try(() => { folder.InstallPlugin(); log.Info("插件已安装，版本 " + folder.InstalledVersion); });
        public void Remove() => Try(() => { folder.RemovePlugin(); log.Info("插件已移除"); });

        void Try(Action act)
        {
            try { act(); }
            catch (UserError e) { log.Error(e.Message); Failed(e.Message); }
            CheckFolder();
            Update();
        }

        /// <summary>告诉人哪里没做成。</summary>
        public Action<string> Failed = _ => { };

        public static void OpenLoaderPage() => Open(GameFolder.LoaderUrl);
        public void OpenGameDir() { if (folder != null) Open(folder.Root); }
        public static void OpenLogs() => Open(Directory.CreateDirectory(Journal.Dir).FullName);
        static void Open(string target) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    }
}
