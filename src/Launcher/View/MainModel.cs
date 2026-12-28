using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Data;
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
        readonly DailyRunLimits limits;
        readonly ResidentSync resident;
        DailyRun run;
        RunReport last;
        GameFolder folder;
        PluginState plugin;
        string conflict, settingsProblem, pluginVersion;
        LoaderState loader;
        DateTime scheduleChecked = DateTime.Now;
        TimeSpan scheduleSteady = Steady.Now;
        bool closed, asked, installing;

        public MainModel(DailyRunLimits limits = null, Settings initial = null)
        {
            this.limits = limits;
            log.Added += line =>
            {
                Logs.Add(line);
                if (Logs.Count > KeepLog) Logs.RemoveAt(0);
            };
            settings = initial ?? Settings.Load();
            if (settings.RecoveryNotice != null) log.Warn(settings.RecoveryNotice);
            last = RunReport.Last();
            Options = AllOptions();
            Characters = Enumerable.Range(1, Art.Characters).Select(i => new CharacterItem(i) { On = i == settings.Navigator }).ToArray();
            FilteredLogs = new ListCollectionView(Logs) { Filter = l => LogLevel == "all" || ((LogLine)l).Level == "error" || LogLevel == "warn" && ((LogLine)l).Level == "warn" };
            Art.Now.PropertyChanged += (_, __) => { Changed(nameof(LinkImage)); Changed(nameof(CharacterImage)); Changed(nameof(HasCharacters)); };
            resident = new ResidentSync(settings, log, Save);
            resident.Changed += () => { ShowResidents(); ShowNotice(link.Now); Refresh(); };
            Residents = AllResidents();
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

        string headline = "", subline = "", mood = "ready", linkText = "", clock = "", notice, noticeTitle, noticeButton, stepsNote, gaugeText = "", gaugeTime = "";
        double progress;
        int linkLevel;
        TimeSpan? runningSince;
        bool sawRunning, attached;
        DateTimeOffset attachedAt;
        string saidBroken;
        TaskbarItemProgressState taskbar;

        public string Title => (IsRunning ? Headline + " - " : "") + "アリス・ギア・アイギス 日常助手";
        public string Clock { get => clock; private set => Set(ref clock, value); }
        public string Headline { get => headline; private set { if (Set(ref headline, value)) Changed(nameof(Title)); } }
        public string Subline { get => subline; private set => Set(ref subline, value); }

        /// <summary>提示条的样子：ready 待机，run 在跑，done 全部完成，warn 要人处理，bad 失败。</summary>
        public string Mood => HasNotice ? "warn" : mood;
        /// <summary>角色说的话。有事要人处理时先说那件事。</summary>
        public string SayTitle => HasNotice ? noticeTitle : Headline;
        public string SayText => HasNotice ? Notice : Subline;
        public bool ShowGauge => !HasNotice && (mood == "run" || mood == "done");
        public string GaugeLabel => mood == "run" ? "AUTOMATIC OPERATION" : "ALL CLEAR";
        public string GaugeText { get => gaugeText; private set => Set(ref gaugeText, value); }
        public string GaugeTime { get => gaugeTime; private set => Set(ref gaugeTime, value); }

        /// <summary>右上角的信号灯：0 没开，1 没响应，2 还没连上，3 已连接。</summary>
        public ImageSource LinkImage => Art.Now["link" + linkLevel];
        public Brush LinkFill => linkLevel == 3 ? Brushes.MediumSeaGreen : linkLevel == 2 ? Brushes.DarkOrange : linkLevel == 1 ? Brushes.Crimson : Brushes.DimGray;
        public string LinkText { get => linkText; private set => Set(ref linkText, value); }

        public double Progress { get => progress; private set => Set(ref progress, value); }
        public TaskbarItemProgressState TaskbarState { get => taskbar; private set => Set(ref taskbar, value); }
        public string StepsNote { get => stepsNote; private set => Set(ref stepsNote, value); }

        /// <summary>插件里有一轮在跑，不管是谁开始的。</summary>
        bool PluginRunning => link.Now.Status != null && !link.Now.Status.Idle;
        public bool IsRunning => run != null || PluginRunning;
        public bool IsInstalling => installing || run?.UpdatingPlugin == true;
        public bool CanStart => !IsRunning && !IsInstalling;
        public bool CanStop => IsRunning && !(run?.Stopping ?? link.Now.Status.State == "stopping");
        public string StartButton => mood == "done" ? "再跑一次" : "开始";
        public string StopButton => CanStop ? "停止" : "正在停止…";
        bool HasWindow => link.Now.Window != IntPtr.Zero;
        public bool ShowWindowButton => HasWindow && NoticeButton != ShowGameLabel;
        const string ShowGameLabel = "显示游戏";
        public string WindowButton => link.Now.Minimized ? ShowGameLabel : "最小化游戏";

        void Update()
        {
            CheckSchedule();
            var s = link.Now;
            FillTasks();
            if (s.Client != null && s.State == LinkState.Ready && !asked && run == null) { asked = true; _ = LoadTasks(s.Client); }
            if (s.Client == null) asked = false;

            LinkText = folder == null ? "没找到游戏" : s.State == LinkState.NoGame ? "游戏没开" : s.State == LinkState.NoPlugin ? "插件还没连上" : s.State == LinkState.Silent ? "游戏没有响应" : "已连接";
            linkLevel = s.State == LinkState.Ready ? 3 : s.State == LinkState.NoPlugin ? 2 : s.State == LinkState.Silent ? 1 : 0;
            Clock = DateTime.Now.ToString("HH:mm");
            resident.Follow(s);
            ShowResidents();
            runningSince = IsRunning ? runningSince ?? Steady.Now : (TimeSpan?)null;
            WatchOthers(s);
            ShowRun(s);
            ShowNotice(s);
            Refresh();
        }

        /// <summary>由别的值算出来的属性，统一通知一遍。</summary>
        void Refresh()
        {
            foreach (var name in new[] { nameof(IsRunning), nameof(CanStart), nameof(CanStop), nameof(StartButton), nameof(StopButton), nameof(ShowWindowButton), nameof(WindowButton), nameof(ScheduleHint), nameof(CanInstall), nameof(Title),
                nameof(Mood), nameof(SayTitle), nameof(SayText), nameof(ShowGauge), nameof(GaugeLabel), nameof(LinkImage), nameof(LinkFill) }) Changed(name);
        }

        /// <summary>不是本窗口开始的一轮（比如中途关掉又打开）结束时，也留下结果。</summary>
        void WatchOthers(Snapshot s)
        {
            if (run != null) { attached = false; return; }
            if (PluginRunning)
            {
                if (!attached) attachedAt = s.Status.Results.Select(r => DateTimeOffset.TryParse(r.StartedAt, out var t) ? t : (DateTimeOffset?)null).FirstOrDefault(t => t != null) ?? s.Status.StartedAt ?? DateTimeOffset.Now;
                attached = true;
                return;
            }
            if (!attached || s.State == LinkState.Silent) return;
            attached = false;
            if (s.State != LinkState.Ready || s.Status.Results.Count == 0) return;
            var report = new RunReport { StartedAt = attachedAt, Results = s.Status.Results.ToList(), Stopped = s.Status.Results.Any(r => r.Status == "skipped") };
            foreach (var t in settings.Known) report.Names[t.Id] = Plan.ForDisplay(t).Name;
            if (folder != null) report.ReadPluginFile(folder.RuntimeDir);
            report.Judge();
            Keep(report);
        }

        void Keep(RunReport report)
        {
            last = report;
            try { last.Save(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { log.Warn("结果没有存下来：" + e.Message); }
        }

        void ShowRun(Snapshot s)
        {
            // 插件跑完到流程收尾之间有一小会儿，状态已经空闲，结果还要照样显示
            sawRunning = IsRunning && run?.Phase == null && (sawRunning || PluginRunning);
            var live = s.Status != null && (PluginRunning || sawRunning) && run?.Phase == null;
            foreach (var t in Tasks) t.Running = live && t.Info.Id == s.Status.Task;
            if (run == null && !live) { ShowLast(); return; }

            mood = "run";
            var gone = run != null && run.Phase == null && s.Status == null;
            if (!gone)
            {
                var rows = run?.Kept.Select(FromResult).ToList() ?? new List<StepItem>();
                if (live)
                {
                    rows.AddRange(s.Status.Results.Select(FromResult));
                    if (s.Status.Task.Length > 0)
                        rows.Add(new StepItem { Name = NameOf(s.Status.Task), Status = "running", Detail = s.Status.Step, Took = s.Status.StartedAt is DateTimeOffset t ? Short((DateTimeOffset.Now - t).TotalSeconds) : "" });
                    rows.AddRange(s.Status.Queue.Select(Waiting));
                }
                else rows.AddRange(Plan.Daily(settings.Known, settings.IsOn).Skip(rows.Count).Select(Waiting));
                Fill(rows);
            }
            var finished = Steps.Count(r => r.Status != "running" && r.Status != "waiting");
            Headline = gone ? "游戏退出了" : run?.Phase != null ? finished == Steps.Count && Steps.Count > 0 ? "正在收尾" : "正在准备" : live && s.Status.Task.Length > 0 ? NameOf(s.Status.Task) : finished == Steps.Count ? "正在收尾" : "正在开始";
            Subline = gone ? settings.Restart ? "正在重启游戏，接着跑剩下的。" : "正在整理结果。" : run?.Phase ?? (live ? s.Status.Step : "");
            GaugeText = finished + "/" + Steps.Count;
            GaugeTime = Short((runningSince is TimeSpan from ? Steady.Now - from : TimeSpan.Zero).TotalSeconds);
            StepsNote = "已用 " + GaugeTime;
            Progress = Steps.Count == 0 ? 0 : (double)finished / Steps.Count;
            TaskbarState = s.Dialog != null || s.State == LinkState.Silent ? TaskbarItemProgressState.Paused : live ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
        }

        StepItem Waiting(string id) => new StepItem { Name = NameOf(id), Status = "waiting", Detail = "", Took = "" };

        /// <summary>今天跑过就显示那一轮的结果，否则显示待会儿按什么顺序跑。</summary>
        void ShowLast()
        {
            var today = last != null && last.FinishedAt.LocalDateTime.Date == DateTime.Now.Date;
            var failed = today && last.ExitCode != RunReport.Ok && !last.Stopped;
            TaskbarState = failed ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
            Progress = failed ? 1 : 0;
            if (!today)
            {
                mood = "ready";
                var ready = folder != null && conflict == null && Installed;
                Headline = ready ? "准备好了，随时可以开始" : "还差一步";
                Subline = !ready ? "先按提示准备好。" : "勾好要做的任务，点右下角的“开始”。游戏会在后台自己跑，不占鼠标键盘。" + (settings.ScheduleOn ? ScheduleHint : "");
                StepsNote = last == null ? "" : $"上次 {last.FinishedAt.LocalDateTime:M月d日 HH:mm}：{last.Summary}";
                Fill(Plan.Daily(settings.Known, settings.IsOn).Select(Waiting).ToList());
                return;
            }
            mood = last.Stopped ? "ready" : last.ExitCode == RunReport.Ok ? "done" : last.ExitCode == RunReport.NeedsHuman || last.ExitCode == RunReport.Maintenance ? "warn" : "bad";
            Headline = last.Summary;
            // 有要人处理的就直接说是哪件事
            var stuck = last.Results.FirstOrDefault(r => r.Status == "blocked" || r.Status == "failed");
            // 核对每日任务的结果里写着还差哪些要自己做
            var todo = last.Results.LastOrDefault(r => r.Task == "verify")?.Detail ?? "";
            todo = todo.IndexOf("要你自己做：", StringComparison.Ordinal) is int at && at >= 0 ? "还有要你自己做的：" + todo.Substring(at + "要你自己做：".Length).TrimEnd('。') + "。" : "";
            Subline = (last.Problem.Length > 0 ? last.Problem.TrimEnd('。') + "。" : stuck != null && !last.Stopped ? last.NameOf(stuck.Task) + "：" + stuck.Detail.TrimEnd('。') + "。"
                : $"{last.FinishedAt.LocalDateTime:HH:mm} {(last.Stopped ? "停止" : "跑完")}，用了 {Span((last.FinishedAt - last.StartedAt).TotalSeconds)}。" + (mood == "done" ? todo : ""))
                + (last.Restarts > 0 && !last.Problem.Contains("重启过") ? $"中途重启过 {last.Restarts} 次。" : "")
                + (last.Gem.Get("after") is double after && after != last.Gem.Number("before") ? $"付费货币 {last.Gem.Number("before"):0} → {after:0}。" : "");
            var rows = last.Results.Select(r => { var row = FromResult(r); row.Name = last.NameOf(r.Task); return row; }).ToList();
            GaugeText = rows.Count(r => r.Status != "skipped") + "/" + rows.Count;
            GaugeTime = Short((last.FinishedAt - last.StartedAt).TotalSeconds);
            if (mood == "done") Progress = 1;
            StepsNote = $"{last.FinishedAt.LocalDateTime:HH:mm} " + (last.Stopped ? "停止" : "跑完");
            Fill(rows);
        }

        StepItem FromResult(TaskResult r) => new StepItem { Name = NameOf(r.Task), Status = r.Status, Detail = r.Detail, Took = r.Seconds > 0 ? Short(r.Seconds) : "" };
        string NameOf(string id) => settings.Known.Where(t => t.Id == id).Select(Plan.ForDisplay).FirstOrDefault()?.Name ?? id;

        /// <summary>1:05、1:02:03 这样的写法。</summary>
        static string Short(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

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
        }

        // ───── 要人处理的事 ─────

        Action noticeAct;
        public string Notice { get => notice; private set { if (Set(ref notice, value)) Changed(nameof(HasNotice)); } }
        public string NoticeButton { get => noticeButton; private set { if (Set(ref noticeButton, value)) Changed(nameof(HasNoticeButton)); } }
        public bool HasNotice => Notice != null;
        public bool HasNoticeButton => NoticeButton != null;
        public void ActOnNotice() => noticeAct?.Invoke();

        /// <summary>需要窗口配合的动作。</summary>
        public Action PickDir = () => { };

        void ShowNotice(Snapshot s)
        {
            string title = null, text = null, button = null;
            noticeAct = null;
            if (s.Dialog != null) { title = "游戏弹出了消息框"; text = "点掉之前不会继续：" + s.Dialog; if (HasWindow) Offer(ShowGameLabel, ShowGame); }
            else if (folder == null) { title = "没有找到游戏"; text = settings.GameDir.Length > 0 ? "设置里的游戏目录不对了，里面找不到 alice_main.exe。" : "没有自动找到游戏。请选择游戏目录（里面有 alice_main.exe）。"; Offer("选择…", PickDir); }
            else if (conflict != null) { title = "装不了插件"; text = conflict + "。"; }
            else if (installing) { title = "正在安装"; text = "几秒钟就好。"; }
            else if (!Installed)
            {
                var broken = plugin != PluginState.Missing;
                title = broken ? "插件缺了文件" : "先把插件装进游戏";
                text = (broken ? "有文件不见了，可能是被杀毒软件隔离了。请打开杀毒软件的隔离区或保护历史记录看一下。确认安装包是从可靠的地方下载的，再点“修复”。" : "需要的东西都在本程序里。不改游戏原有的文件，随时可以卸载。") + (s.Pid != 0 ? "请先关掉游戏。" : "");
                if (s.Pid == 0) Offer(broken ? "修复" : "安装", () => { _ = Install(); });
            }
            else if (s.State == LinkState.NoPlugin && s.Uptime.TotalMinutes > 3) { title = "插件没有加载"; text = "游戏开着，但插件没有加载。请关掉游戏，再点“开始”。"; }
            else if (s.State == LinkState.Silent && s.Quiet.TotalSeconds > 20) { title = "游戏没有响应"; text = $"已经 {Span(s.Quiet.TotalSeconds)}没有响应。可能在加载，也可能卡住了。"; }
            else if (PluginRunning && s.Quiet.TotalMinutes >= 5) { title = "好一会儿没有进展了"; text = $"已经 {Span(s.Quiet.TotalSeconds)}没有进展，停在“{s.Status.Step}”。可以看一眼游戏画面。"; if (HasWindow) Offer(ShowGameLabel, ShowGame); }
            else if (s.Status?.Broken.Count > 0 && mood == "ready") { title = "有几项任务停用了"; text = "插件自检有不正常的地方，多半是游戏更新了：" + string.Join("；", s.Status.Broken); }
            else if (resident.TooOld && (mood == "ready" || mood == "done")) { title = "先更新插件"; text = "游戏里的插件是旧版，“常驻”页的功能用不了。请关掉游戏，到“选项”页点“更新”，再开游戏。"; }
            else if ((mood == "ready" || mood == "done") && Residents.FirstOrDefault(r => r.State == "blocked") is ResidentItem stuck) { title = stuck.Name + "停下了"; text = stuck.Detail; }
            if (!IsRunning && (settingsProblem != null || settings.RecoveryNotice != null))
            {
                // 同次启动保存成功后，仍要能找到原件。已有操作提示和按钮也不能丢。
                title = title ?? "设置有问题";
                text = string.Join("\n", new[] { settingsProblem, settings.RecoveryNotice, text }.Where(t => t != null));
            }
            // 占不了提示条的也要留个记录
            var failing = s.Status?.Broken.Count > 0 ? string.Join("；", s.Status.Broken) : null;
            if (failing != null && failing != saidBroken) log.Warn("插件自检有不正常的地方，多半是游戏更新了，相关任务已停用：" + failing);
            saidBroken = failing ?? saidBroken;
            noticeTitle = title;
            Notice = text;
            NoticeButton = button;

            void Offer(string label, Action act) { button = label; noticeAct = act; }
        }

        // ───── 日志和看板角色 ─────

        string logLevel = "all";
        public ListCollectionView FilteredLogs { get; }
        /// <summary>日志页看哪些：all 全部，warn 提醒和错误，error 只看错误。</summary>
        public string LogLevel { get => logLevel; set { if (Set(ref logLevel, value)) FilteredLogs.Refresh(); } }

        public CharacterItem[] Characters { get; }
        public ImageSource CharacterImage => Art.Now["chr" + settings.Navigator];
        public bool HasCharacters => Characters.Any(c => c.Image != null);

        public void PickCharacter(int number)
        {
            settings.Navigator = (number - 1) % Art.Characters + 1;
            foreach (var c in Characters) c.On = c.Number == settings.Navigator;
            Changed(nameof(CharacterImage));
            Save();
        }

        public void NextCharacter() => PickCharacter(settings.Navigator + 1);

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
            var display = settings.Known.Select(Plan.ForDisplay).ToList();
            if (Tasks.Select(t => (t.Info.Id, t.Name, t.Desc)).SequenceEqual(display.Select(t => (t.Id, t.Name, t.Desc)))) return;
            Tasks.Clear();
            foreach (var t in display) Tasks.Add(new TaskItem(t, settings, () => { Save(); ShowRun(link.Now); Refresh(); }));
        }

        public void ResetTasks()
        {
            settings.Tasks.Clear();
            Tasks.Clear();
            FillTasks();
            Save();
        }

        // ───── 常驻 ─────

        /// <summary>和日常分开、随时能开关的功能。</summary>
        public ResidentItem[] Residents { get; }

        ResidentItem[] AllResidents() => new[]
        {
            new ResidentItem(resident, "analyze", "analyze", "\uE721", "循环解析", "有空槽、有贝壳就放上，同星优先。不用电池，不付费加速，不出售。"),
            new ResidentItem(resident, "battle", "auto_battle", "\uE945", "战斗辅助", "自己选关进入单人战斗后，自动射击、侧移、用技能、叫支援。点一下鼠标，这一场就交给你。游戏里按 Ctrl+F8 也能开关。联机和指挥官模式不可用。"),
            new ResidentItem(resident, "mute", null, "\uE74F", "最小化静音", "游戏最小化就静音，还原就恢复，不管有没有任务在跑。只静音游戏，不开本程序时也有效。"),
        };

        void ShowResidents() { foreach (var r in Residents) r.Update(link.Now.State); }

        // ───── 检查新版本 ─────

        public bool CheckUpdates { get => settings.CheckUpdates; set { settings.CheckUpdates = value; Save(); Changed(); } }

        /// <summary>比当前新的每一版，从新到旧。关掉了就不发请求。</summary>
        public Task<List<Release>> FindUpdates() => UpdateCheck.Find(log, () => settings.CheckUpdates);

        public void OpenReleases()
        {
            try { UpdateCheck.OpenPage(); }
            catch (UserError e) { Failed(e.Message); }
        }

        // ───── 开始和停止 ─────

        public async Task Start()
        {
            if (IsRunning || installing) return;
            CheckFolder();
            if (folder != null && conflict == null && !Installed && plugin != PluginState.Newer && link.Now.Pid == 0 && !await Install()) return;
            if (IsRunning) return;
            run = new DailyRun(link, settings, log, limits);
            Update();
            try
            {
                Keep(await run.Go(known => Plan.Daily(known, settings.IsOn), () => settings.ExitGame));
            }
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
            new OptionItem(settings, Save, "auto_battle", "switchParty", true, "曜日活动需要时换编队", "先满足关卡武器条件，再兼顾每日任务。打完保留该队"),
            new OptionItem(settings, Save, "auto_battle", "evenIfFull", true, "曜日活动达到持有上限也出击", "超出的金币、贝壳会丢掉；关掉就停下来告诉你"),
            new OptionItem(settings, Save, "auto_battle", "regularBattle", false, "每日票用完后普通出击补关", "使用单人支援。战败放弃本场掉落，不续关"),
            new OptionItem(settings, Save, "private_multi", "evenIfFull", true, "单人联机达到持有上限也出击", "超出的金币、能量等会丢失。关闭后在容量提示处停止"),
            new OptionItem(settings, Save, "story", "skipStory", true, "推主线：跳过剧情", "用游戏自带的跳过；关掉就一句一句点过去"),
            new OptionItem(settings, Save, "enter", "followGuides", true, "进主页：自动走完新功能引导", "引导会挡住主页；关掉就停下等你自己走"),
            new OptionItem(settings, Save, "enter", "fullDownload", false, "进主页：一次下完全部游戏资源", "关掉就只下必需的，其余用到时再下"),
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
            if (IsInstalling) return;
            pluginVersion = null;
            try
            {
                folder = settings.Folder();
                conflict = folder?.Conflict();
                loader = folder?.Loader() ?? LoaderState.None;
                plugin = folder?.Plugin() ?? PluginState.Missing;
                pluginVersion = folder?.InstalledVersion;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { conflict = "读不了游戏目录：" + e.Message; }
            _ = Art.Now.Load(folder?.Root);
            foreach (var name in new[] { nameof(DirText), nameof(DirHint), nameof(LoaderText), nameof(PluginText), nameof(PluginInstalled), nameof(InstallButton), nameof(CanInstall) }) Changed(name);
        }

        public string DirText => folder == null ? "没有找到" : folder.Root;
        public string DirHint => folder == null ? null : folder.Root + (settings.GameDir.Length == 0 ? "（自动找到）" : "");
        public string LoaderText => folder == null ? "先选游戏目录" : conflict ?? (loader == LoaderState.Good ? "已安装" : loader == LoaderState.None ? "没有安装，装插件时会一起装上" : "缺了文件，点“修复”补上");
        /// <summary>插件和 BepInEx 都能用。插件版本旧不算，开游戏前会自动更新。</summary>
        bool Installed => PluginInstalled && !Lost && loader == LoaderState.Good;
        bool Lost => plugin == PluginState.Outdated && string.IsNullOrEmpty(pluginVersion);
        public bool PluginInstalled => folder != null && plugin != PluginState.Missing;
        public string PluginText => folder == null || plugin == PluginState.Missing ? "没有安装" : Lost ? "缺了文件，点“修复”补上" : "已安装 " + pluginVersion + (plugin == PluginState.Newer ? "，请换用更新的启动器" : plugin == PluginState.Outdated ? "，下次启动游戏时自动更新" : "，是最新的");
        public string InstallButton => plugin == PluginState.Missing ? "安装" : Lost || loader != LoaderState.Good ? "修复" : plugin == PluginState.Outdated ? "更新" : "重新安装";
        public bool CanInstall => folder != null && conflict == null && link.Now.Pid == 0 && run == null && !installing;
        public string About => "版本 " + Installer.Version + "。非官方工具，与 COLOPL、Pyramid 无关。使用第三方工具可能违反游戏条款，风险自负。";

        public Task<bool> Install() => Change(f => { f.Install(); return "插件已安装，版本 " + f.InstalledVersion + f.InstallNotice; });
        public Task<bool> Remove() => Change(f => f.Remove());

        /// <summary>装或卸，返回做成没有。放到后台做，等管理员确认时窗口不会卡住。</summary>
        async Task<bool> Change(Func<GameFolder, string> act)
        {
            var f = folder;
            if (IsInstalling || IsRunning || f == null) return false;
            installing = true;
            var ok = false;
            Update();
            try { log.Info(await Task.Run(() => act(f))); ok = true; }
            catch (UserError e) { log.Error(e.Message); Failed(e.Message); }
            finally { installing = false; }
            CheckFolder();
            Update();
            return ok;
        }

        /// <summary>告诉人哪里没做成。</summary>
        public Action<string> Failed = _ => { };

        public static void OpenLogs() => Open(Directory.CreateDirectory(Journal.Dir).FullName);
        static void Open(string target) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
    }
}
