using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>
    /// 按顺序跑任务，管停止、超时、保护和结果记录。每帧调用一次 Tick。
    /// 不直接碰游戏，和游戏有关的都从外面传进来，方便离线测试。
    /// </summary>
    public sealed class Runner
    {
        /// <summary>任务为什么不能跑；能跑就返回 null。</summary>
        public Func<DailyTask, string> Unavailable = _ => null;
        /// <summary>StartsAtHome 的任务开始前先跑这个。</summary>
        public Func<TaskContext, IEnumerator> GoHome;
        /// <summary>任务结束时的清理，比如松开虚拟指针。</summary>
        public Action Cleanup = () => { };
        /// <summary>游戏弹了报错框之类没法继续的情况，返回怎么结束；没事返回 null。每帧都看，任务卡在等待里也能马上停。</summary>
        public Func<TaskEnd> Trouble = () => null;
        /// <summary>付费货币余额，没登录时是 null。每帧都看，一减少就停掉整轮。</summary>
        public Func<long?> ReadGem = () => null;
        public Action<Round> Finished = _ => { };

        const double StopGraceSeconds = 20, UndoSeconds = 30, GoHomeSeconds = 1800;

        readonly Dictionary<string, DailyTask> tasks;
        readonly Queue<DailyTask> queue = new Queue<DailyTask>();
        Dictionary<string, object> options;
        GemGuard guard;
        Flow flow;
        bool goingHome;
        double now, startedAt, deadline, stopDeadline;
        /// <summary>非 null 表示这一轮不再往下跑，内容是原因。</summary>
        string giveUp;
        /// <summary>非 null 表示任务已经定了这样结束，正在收尾。</summary>
        TaskEnd ending;

        static bool stopping, undoing;

        public Runner(IEnumerable<DailyTask> all)
        {
            tasks = all.ToDictionary(t => t.Id);
            stopping = undoing = false;
        }

        public bool Busy { get; private set; }
        public string State => !Busy ? "idle" : stopping ? "stopping" : "running";
        public TaskContext Current { get; private set; }
        /// <summary>正在跑的或最近一轮；没跑过是 null。</summary>
        public Round Round { get; private set; }
        public IEnumerable<string> Queue => queue.Select(t => t.Id);
        public IEnumerable<DailyTask> Tasks => tasks.Values.OrderBy(t => t.Order).ThenBy(t => t.Id, StringComparer.Ordinal);

        /// <summary>开始一轮。任务可以重复出现。参数不对时抛 ArgumentException。</summary>
        public void Start(IList<string> ids, Dictionary<string, object> taskOptions)
        {
            if (Busy) throw new InvalidOperationException("上一轮还没结束");
            if (ids.Count == 0) throw new ArgumentException("没有指定任务");
            var unknown = ids.Where(id => !tasks.ContainsKey(id)).ToList();
            if (unknown.Count > 0) throw new ArgumentException("没有这个任务：" + string.Join("、", unknown));
            foreach (var id in ids) queue.Enqueue(tasks[id]);
            options = taskOptions;
            Round = new Round();
            guard = new GemGuard();
            giveUp = null;
            stopping = false;
            Busy = true;
            Log.Info("开始：" + string.Join(" → ", ids.Select(id => tasks[id].Name)));
        }

        /// <summary>请求停止。当前动作做完后停，20 秒还停不下来就强制放弃。有收尾要做的，再多给 30 秒。</summary>
        public void Stop()
        {
            if (!Busy || stopping) return;
            stopping = true;
            stopDeadline = now + StopGraceSeconds;
            Log.Info("收到停止请求");
        }

        /// <summary>界面操作在每个动作开始前调用。收尾时照做不误；常驻功能只在没有日常时动手，那时不会有停止请求。</summary>
        public static void ThrowIfStopping()
        {
            if (stopping && !undoing) throw new TaskEnd(Outcome.Skipped, "按要求停止");
        }

        public void Tick(double time)
        {
            now = time;
            if (!Busy) return;
            var violation = CheckGem();
            if (violation != null)
            {
                Log.Error(violation);
                giveUp = violation;
                if (flow != null) End(Outcome.Failed, violation);
            }
            if (flow == null) { Next(); return; }

            if (ending == null && stopping && now > stopDeadline) { Leave(new TaskEnd(Outcome.Skipped, $"按要求停止，停在「{Current.CurrentStep}」")); return; }
            if ((ending != null || !stopping) && now > deadline) { Leave(TaskEnd.Failed($"时间太长还没做完，停在「{Current.CurrentStep}」")); return; }
            try
            {
                var trouble = Trouble();
                if (trouble != null)
                {
                    giveUp = giveUp ?? "游戏弹着报错框，没有执行";
                    // 报错框挡着，什么收尾都做不了
                    Current.Undo = null;
                    throw trouble;
                }
                flow.Tick(now);
            }
            catch (TaskEnd e)
            {
                Leave(e);
                return;
            }
            catch (Exception e)
            {
                Log.Error(e.ToString());
                Leave(TaskEnd.Failed($"程序出错，停在「{Current.CurrentStep}」：{e.Message}"));
                return;
            }
            if (!flow.Done) return;
            if (ending != null) End(ending.Outcome, ending.Message + Current.UndoNote, ending.Restart);
            else End(Current.Outcome, Current.Detail);
        }

        /// <summary>任务要提前结束。有收尾动作的先收尾，收不成就在说明里写上，不改原来的结果。</summary>
        void Leave(TaskEnd why)
        {
            if (ending != null) { End(ending.Outcome, $"{ending.Message}。收尾没做完：{why.Message}", ending.Restart || why.Restart); return; }
            var undo = Current.Undo;
            if (undo == null) { End(why.Outcome, why.Message, why.Restart); return; }
            flow.Dispose();
            ending = why;
            undoing = true;
            deadline = now + UndoSeconds;
            flow = new Flow(undo());
        }

        string CheckGem()
        {
            long? gem;
            try { gem = ReadGem(); }
            catch (Exception e) { return "读不到付费货币余额，没法保证安全，已停止：" + e.Message; }
            Round.GemBefore = Round.GemBefore ?? gem;
            Round.GemAfter = gem ?? Round.GemAfter;
            return guard.Check(gem) is string less ? less + "。已停止全部任务" : null;
        }

        void Next()
        {
            if (giveUp == null && stopping) giveUp = "按要求停止，没有执行";
            if (queue.Count == 0) { FinishRound(); return; }
            var task = queue.Dequeue();
            Current = new TaskContext(task, Round, options != null && options.TryGetValue(task.Id, out var o) ? o as Dictionary<string, object> : null);
            startedAt = now;
            goingHome = false;
            if (giveUp != null) { End(Outcome.Skipped, giveUp); return; }
            var why = Unavailable(task);
            if (why != null) { End(Outcome.Blocked, why); return; }
            Log.Info($"[{task.Name}] 开始");
            deadline = now + task.TimeoutSeconds;
            flow = new Flow(Body(task, Current));
        }

        IEnumerator Body(DailyTask task, TaskContext ctx)
        {
            if (task.StartsAtHome && GoHome != null)
            {
                goingHome = true;
                deadline = now + GoHomeSeconds;
                yield return GoHome(ctx);
                goingHome = false;
                deadline = now + task.TimeoutSeconds;
            }
            yield return task.Run(ctx);
        }

        void End(Outcome outcome, string detail, bool restart = false)
        {
            flow?.Dispose();
            flow = null;
            ending = null;
            undoing = false;
            Cleanup();
            var ok = outcome == Outcome.Done || outcome == Outcome.Nothing;
            Round.Results.Add(new TaskResult
            {
                Task = Current.Task.Id, Outcome = outcome, Detail = detail, StartedAt = Current.StartedAt, Seconds = now - startedAt, Restart = restart,
            });
            var text = $"[{Current.Task.Name}] {Label(outcome)}：{detail}";
            if (outcome == Outcome.Blocked || outcome == Outcome.Failed) Log.Warn(text); else Log.Info(text);
            if (giveUp == null && restart) giveUp = "要先重启游戏，没有执行";
            if (giveUp == null && !ok && (goingHome || Current.Task.StopsRoundOnFailure)) giveUp = "没能进到主页，没有执行";
            Current = null;
        }

        void FinishRound()
        {
            Round.Interrupted = giveUp != null;
            Round.FinishedAt = DateTimeOffset.Now;
            Busy = false;
            stopping = false;
            Log.Info("本轮结束");
            Finished(Round);
        }

        static string Label(Outcome o)
        {
            switch (o)
            {
                case Outcome.Done: return "完成";
                case Outcome.Nothing: return "没有可做的";
                case Outcome.Locked: return "未解锁";
                case Outcome.Maintenance: return "维护中";
                case Outcome.Skipped: return "没有执行";
                case Outcome.Blocked: return "要人处理";
                default: return "失败";
            }
        }
    }
}
