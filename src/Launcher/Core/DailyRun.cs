using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    /// <summary>
    /// 完整跑一轮：开游戏 → 等插件 → 下发任务 → 看着跑完 → 需要时重启接着跑 → 关游戏。
    /// 界面和命令行共用。要先让 GameLink.Watch 转起来，并在同一个线程上调用。
    /// </summary>
    public sealed class DailyRun
    {
        readonly GameLink link;
        readonly Settings settings;
        readonly Journal log;
        readonly DailyRunLimits limits;
        bool stop, stopSent, completed;

        public DailyRun(GameLink link, Settings settings, Journal log, DailyRunLimits limits = null)
        {
            this.link = link;
            this.settings = settings;
            this.log = log;
            this.limits = limits ?? new DailyRunLimits();
        }

        /// <summary>插件开始跑之前（或重启时）在做什么；任务在跑时是 null，看 GameLink 的状态。</summary>
        public bool UpdatingPlugin { get; private set; }
        public string Phase { get; private set; } = "准备";
        /// <summary>重启前已经有结果的任务。</summary>
        public List<TaskResult> Kept { get; } = new List<TaskResult>();
        public bool Stopping => stop;
        /// <summary>最近一次没走完的那几项的结果。不再重试时写进报告。</summary>
        readonly List<TaskResult> broken = new List<TaskResult>();

        /// <summary>停止。游戏还没开始跑任务就直接结束，否则让插件收尾。</summary>
        public void Stop() => stop = true;

        public static bool StaleBattlePlan(IEnumerable<string> todo, DateTimeOffset started, DateTimeOffset now) =>
            todo.Any(id => id == "auto_battle" || id == "private_multi") && !DailyWindow.Same(started, now);

        /// <param name="choose">根据插件给的任务列表决定跑哪些、什么顺序。</param>
        /// <param name="exitGame">收尾时再读，允许中途改变决定。</param>
        public async Task<RunReport> Go(Func<List<TaskInfo>, List<string>> choose, Func<bool> exitGame)
        {
            var report = new RunReport();
            var plan = choose(settings.Known);
            var first = true;
            PluginClient accepted = null;
            Native.KeepAwake(true);
            try
            {
                if (plan.Count == 0) throw new GiveUp(RunReport.BadArguments, "没有勾选任务");
                while (true)
                {
                    var game = await Ready();
                    if (first)
                    {
                        // 换了新插件时任务可能有增减，以它给的为准
                        await Insist(game, async () => settings.Known = await game.Client.Tasks());
                        plan = choose(settings.Known);
                        if (plan.Count == 0) throw new GiveUp(RunReport.BadArguments, "没有勾选任务");
                        first = false;
                    }
                    var todo = plan.Skip(Kept.Count).ToList();
                    if (StaleBattlePlan(todo, report.StartedAt, DateTimeOffset.Now))
                        throw new GiveUp(RunReport.NeedsHuman, "等待游戏或重启时已跨过日服刷新点，未沿用旧出击计划，请重新开始日常");
                    if (stop) throw new StopRun();
                    completed = false;
                    await Send(game, todo);
                    accepted = game.Client;
                    var why = await WatchRound(game, todo);
                    if (why == null) break;
                    if (!settings.Restart) throw new GiveUp(0, why);
                    if (report.Restarts == limits.Restarts) throw new GiveUp(0, why + $"，已经重启过 {limits.Restarts} 次，不再重试");
                    if (stop) throw new StopRun();
                    log.Warn(why + "，准备重启游戏后接着跑剩下的");
                    await Close(accepted);
                    if (stop) throw new StopRun();
                    report.Restarts++;
                }
            }
            catch (StopRun) { report.Stopped = true; }
            catch (GiveUp e) { report.Problem = e.Message; report.ExitCode = e.Code; }
            catch (UserError e) { report.Problem = e.Message; report.ExitCode = RunReport.NotStarted; }
            catch (PluginError e) { report.Problem = e.Message; report.ExitCode = e.Status == 409 ? RunReport.Busy : e.Status == 400 ? RunReport.BadArguments : RunReport.NotStarted; }
            catch (Exception e) when (PluginClient.IsSilent(e)) { report.Problem = "和游戏里的插件断了联系：" + e.Message; report.ExitCode = RunReport.NotStarted; }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
            {
                report.Problem = "读不了游戏目录里的文件，请关掉占用它的程序再试：" + e.Message;
                report.ExitCode = RunReport.NotStarted;
            }
            finally { Native.KeepAwake(false); }

            // 没有结果的任务也逐条写明，不留空白
            report.Results.AddRange(Kept.Concat(broken));
            foreach (var id in plan.Skip(report.Results.Count))
                report.Results.Add(new TaskResult { Task = id, Status = "skipped", Detail = report.Problem.Length > 0 ? report.Problem : "按要求停止，没有执行" });
            foreach (var t in settings.Known) report.Names[t.Id] = t.Name;
            report.Stopped |= stop;
            if (report.Problem.Length > 0) log.Error(report.Problem);
            if (link.Folder() is GameFolder folder) report.ReadPluginFile(folder.RuntimeDir);

            report.Judge();
            if (exitGame() && !report.Stopped && link.Now.Client != null)
            {
                if (accepted == null)
                    log.Warn("没有实际开跑，游戏保持打开");
                else if (!completed || report.Problem.Length != 0)
                    log.Warn("日常未跑完，游戏保持打开");
                else
                    try { await Close(accepted); }
                    catch (StopRun) { report.Stopped = true; }
                    catch (GiveUp e) { log.Warn(e.Message); }
            }
            log.Info("这一轮：" + report.Summary);
            return report;
        }

        async Task<Snapshot> Next()
        {
            var s = await link.Next();
            if (stop && Phase != null) throw new StopRun();
            return s;
        }

        /// <summary>让游戏开着、插件能用。</summary>
        async Task<Snapshot> Ready()
        {
            if (stop) throw new StopRun();
            Phase = "检查";
            var folder = link.Folder() ?? throw new UserError("找不到游戏目录，请在设置里选择");
            var problem = folder.Conflict();
            if (problem != null) throw new UserError(problem);
            if (folder.Plugin() == PluginState.Missing) throw new UserError("插件还没有安装，请先点“安装”");
            // 不能替玩家悄悄换回旧的，定时日常也走这里
            if (folder.Plugin() == PluginState.Newer) throw new UserError("游戏里的插件是 " + folder.InstalledVersion + "，比本程序新。请换用更新的启动器");

            var s = await Next();
            var launched = s.State == LinkState.NoGame;
            if (launched)
            {
                if (!folder.Ready)
                {
                    // 可能要等管理员确认，不能占着界面线程
                    Phase = "更新插件";
                    UpdatingPlugin = true;
                    try { await Task.Run(() => folder.Install()); }
                    finally { UpdatingPlugin = false; }
                    if (!folder.Ready) throw new UserError("插件更新后重新检查未通过，未启动游戏。请先修复安装");
                    log.Info("插件已更新到 " + folder.InstalledVersion + folder.InstallNotice);
                }
                if (stop) throw new StopRun();
                Phase = "等 DMM 启动游戏";
                log.Info("启动游戏");
                GameProcess.Launch();
                s = await LaunchDone();
            }
            else if (folder.Plugin() == PluginState.Outdated) throw new UserError("游戏仍在运行旧插件，可能把每日票花在主线。请退出游戏后再开始，以便更新插件");

            Phase = "等插件就绪";
            var since = Steady.Now;
            while (s.State != LinkState.Ready)
            {
                if (s.State == LinkState.NoGame) throw new GiveUp(RunReport.NotStarted, "游戏启动后马上退出了，请直接从 DMM 启动一次看看");
                if (launched && settings.Minimize && s.Window != IntPtr.Zero && !s.Minimized) Native.Minimize(s.Window);
                // 游戏早就开着却没有插件，再等也不会有。游戏开了多久是按系统时间算的，时间被往回调过会偏小，所以取大的
                var waited = Steady.Now - since;
                if (!launched && s.State == LinkState.NoPlugin && s.Uptime > waited) waited = s.Uptime;
                if (waited > limits.Plugin) throw new GiveUp(RunReport.NotStarted, s.Dialog != null ? "游戏弹着系统消息框：" + s.Dialog : s.State == LinkState.NoPlugin
                    ? "游戏开着，但插件没有加载。请关掉游戏再试；还不行就看 " + folder.LoaderLog
                    : "插件一直没有响应，请重启游戏再试");
                s = await Next();
            }
            // 窗口可能比插件出现得晚，也可能刚才又弹回来了
            for (var i = 0; launched && settings.Minimize && !s.Minimized && i < 10; i++)
            {
                if (s.Window != IntPtr.Zero) Native.Minimize(s.Window);
                s = await Next();
                if (s.State == LinkState.NoGame) throw new GiveUp(RunReport.NotStarted, "游戏启动后马上退出了，请直接从 DMM 启动一次看看");
            }
            if (s.Client?.Session.Version != GameFolder.BundledVersion)
                throw new UserError("运行中的插件版本与启动器不一致，未发送任务。请退出游戏后用最新启动器修复");
            return s;
        }

        async Task<Snapshot> LaunchDone()
        {
            var since = Steady.Now;
            var hinted = false;
            while (true)
            {
                var s = await Next();
                if (s.State != LinkState.NoGame) return s;
                var waited = Steady.Now - since;
                if (s.Dialog != null) Phase = "启动程序弹出了消息框：" + s.Dialog;
                else if (waited > limits.LaunchHint && !hinted)
                {
                    hinted = true;
                    Phase = "还没看到游戏。DMM 可能在更新、等你登录或确认，请看一下 DMM 窗口";
                    log.Warn(Phase);
                }
                if (waited > limits.Launch) throw new GiveUp(RunReport.NotStarted, $"等了 {limits.Launch.TotalMinutes:0} 分钟游戏还没启动，请看 DMM 窗口（可能要登录、更新或确认）");
            }
        }

        /// <summary>刚启动时游戏在加载，会有几秒不响应，多试几次。</summary>
        async Task Insist(Snapshot game, Func<Task> ask)
        {
            var since = Steady.Now;
            while (true)
            {
                try { await ask(); return; }
                catch (Exception e) when (PluginClient.IsSilent(e) && Steady.Now - since < limits.Plugin) { }
                if ((await Next()).Client != game.Client) throw new GiveUp(RunReport.NotStarted, "游戏启动后马上退出了，请直接从 DMM 启动一次看看");
            }
        }

        async Task Send(Snapshot game, List<string> todo)
        {
            var unsure = false;
            await Insist(game, async () =>
            {
                try { await game.Client.Run(todo, settings.Options); }
                // 上一次没等到回复，其实已经开始了
                catch (PluginError e) when (unsure && e.Status == 409) { }
                catch (Exception e) when (PluginClient.IsSilent(e)) { unsure = true; throw; }
            });
            broken.Clear();
            Phase = null;
            stopSent = false;
        }

        /// <summary>看着这一轮跑完。正常结束返回 null；要重启游戏接着跑就返回原因。做完的结果放进 Kept，没做完的放进 broken。</summary>
        async Task<string> WatchRound(Snapshot game, List<string> todo)
        {
            var results = new List<TaskResult>();
            string step = "", dialog = null;
            var warned = false;

            // 在任务中途断掉：做完的留下，正在跑的那项记为失败。重启后会重做它，任务都先看数据，做过的不会重复
            string Cut(string why)
            {
                Kept.AddRange(results);
                if (results.Count == todo.Count) return null;
                broken.Add(new TaskResult { Task = todo[results.Count], Status = "failed", Detail = why + (step.Length > 0 ? $"，停在「{step}」" : "") });
                return why;
            }

            // 发出请求之前就开始的那次查看可能还是旧状态，跳过一次
            await link.Next();
            while (true)
            {
                var s = await link.Next();
                if (s.Client != game.Client) return Cut("游戏中途退出了") is string why && !stop ? why : null;
                if (stop && !stopSent)
                {
                    try { await game.Client.Stop(); stopSent = true; }
                    catch (Exception e) when (PluginClient.IsSilent(e)) { }
                }
                if (s.State == LinkState.Ready)
                {
                    results = s.Status.Results;
                    step = s.Status.Step;
                    if (s.Status.Idle)
                    {
                        // 不把别轮的结果当成刚下发的任务。重启前也要核对，避免按错误的位置接着跑。
                        if (!todo.SequenceEqual(results.Select(t => t.Task)))
                            throw new GiveUp(RunReport.NeedsHuman, "游戏返回的任务与本轮不一致，请核对运行记录");
                        var at = stop ? -1 : results.FindIndex(r => r.Restart);
                        Kept.AddRange(at < 0 ? results : results.Take(at));
                        if (at < 0)
                        {
                            // 是否中断由插件判断，不按奖励或单项成败推测。
                            completed = !s.Status.Interrupted;
                            return null;
                        }
                        broken.AddRange(results.Skip(at));
                        return results[at].Detail;
                    }
                }
                if (s.Dialog != dialog)
                {
                    dialog = s.Dialog;
                    if (dialog != null) log.Warn("游戏弹着系统消息框，要点掉才能继续：" + dialog);
                }
                var minutes = $"{s.Quiet.TotalMinutes:0} 分钟";
                if (s.Quiet < limits.Stall) warned = false;
                else if (!warned)
                {
                    warned = true;
                    log.Warn("已经 " + minutes + "没有进展");
                }
                if (s.State == LinkState.Silent && s.Quiet > limits.Silent)
                {
                    var problem = s.Dialog != null ? "游戏弹着系统消息框，没人处理：" + s.Dialog : "游戏 " + minutes + "没有响应";
                    Cut(problem);
                    throw new GiveUp(s.Dialog != null ? RunReport.NeedsHuman : 0, problem);
                }
            }
        }

        /// <summary>请插件正常退出游戏，等它真的退出。不会强行结束进程。</summary>
        async Task Close(PluginClient expected)
        {
            Phase = "关闭游戏";
            var since = Steady.Now;
            var asked = false;
            while (true)
            {
                var s = await link.Next();
                if (s.State == LinkState.NoGame) { log.Info("游戏已关闭"); return; }
                if (stop && !asked) throw new StopRun();
                if (s.Client != null && s.Client != expected)
                    throw new GiveUp(RunReport.NeedsHuman, "游戏已经重新启动，没有关闭新开的游戏");
                if (!asked && s.Client != null)
                {
                    // 只请求一次。即便回复丢失，也不能等玩家离开战斗后再补发退出。
                    asked = true;
                    try { await s.Client.Quit(); }
                    catch (PluginError e) { throw new GiveUp(RunReport.NeedsHuman, e.Message); }
                    catch (Exception e) when (PluginClient.IsSilent(e)) { }
                }
                if (Steady.Now - since > limits.Exit) throw new GiveUp(RunReport.Failed, "没能关掉游戏，请手动关闭");
            }
        }
    }
}
