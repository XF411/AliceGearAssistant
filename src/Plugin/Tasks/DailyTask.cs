using System;
using System.Collections;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>任务结果。写进 JSON 时用小写。</summary>
    public enum Outcome
    {
        /// <summary>做了，并且确认生效。</summary>
        Done,
        /// <summary>没有可做的。</summary>
        Nothing,
        /// <summary>功能还没解锁。</summary>
        Locked,
        /// <summary>官方维护中。</summary>
        Maintenance,
        /// <summary>配置关闭，或本轮提前结束没轮到。</summary>
        Skipped,
        /// <summary>要人处理，说明里写明原因。</summary>
        Blocked,
        /// <summary>出错或没能确认生效。</summary>
        Failed,
    }

    /// <summary>从任意深度结束当前任务：throw TaskEnd.Blocked("原因")。</summary>
    public sealed class TaskEnd : Exception
    {
        public readonly Outcome Outcome;
        /// <summary>重启游戏后能接着跑。启动器看到会关掉游戏重开，从这一项继续。</summary>
        public readonly bool Restart;

        public TaskEnd(Outcome outcome, string detail, bool restart = false) : base(detail) { Outcome = outcome; Restart = restart; }

        public static TaskEnd Blocked(string why) => new TaskEnd(Outcome.Blocked, why);
        public static TaskEnd Failed(string why) => new TaskEnd(Outcome.Failed, why);
        public static TaskEnd Locked(string why) => new TaskEnd(Outcome.Locked, why);
        public static TaskEnd Nothing(string why) => new TaskEnd(Outcome.Nothing, why);
        public static TaskEnd Maintenance(string why) => new TaskEnd(Outcome.Maintenance, why);
        /// <summary>游戏断线、卡在载入这类重启就能好的情况。没有启动器时就是要人处理。</summary>
        public static TaskEnd NeedsRestart(string why) => new TaskEnd(Outcome.Blocked, why, true);
    }

    /// <summary>
    /// 一个任务。写一个不带参数构造函数的子类就会自动登记，不用改别处。写法见 docs/writing-tasks.md。
    /// </summary>
    public abstract class DailyTask
    {
        public abstract string Id { get; }
        public abstract string Name { get; }
        public abstract string Desc { get; }

        /// <summary>在任务列表里的先后。实际执行顺序由 POST /run 决定。</summary>
        public virtual int Order => 100;

        public virtual bool DefaultOn => true;

        /// <summary>开始前先回主页并清掉弹窗，这样每个任务都能单独运行。</summary>
        public virtual bool StartsAtHome => true;

        /// <summary>没做成时，这一轮后面的任务也不用跑了。</summary>
        public virtual bool StopsRoundOnFailure => false;

        public virtual float TimeoutSeconds => 300;

        /// <summary>用到的游戏接口。自检发现缺了，这个任务就停用。</summary>
        public virtual ApiGroup[] Needs => new ApiGroup[0];

        /// <summary>执行。结束前要调用 ctx.Finish 报告结果；提前结束就 throw TaskEnd。</summary>
        public abstract IEnumerator Run(TaskContext ctx);
    }

    public sealed class TaskResult
    {
        public string Task, Detail;
        public Outcome Outcome;
        public DateTimeOffset StartedAt;
        public double Seconds;
        public bool Restart;

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["task"] = Task,
            ["status"] = Outcome.ToString().ToLowerInvariant(),
            ["detail"] = Detail,
            ["startedAt"] = Clock.Iso(StartedAt),
            ["seconds"] = Math.Round(Seconds, 1),
            ["restart"] = Restart,
        };
    }

    /// <summary>一轮运行的记录，结束后写成 runtime/results 里的一个文件。</summary>
    public sealed class Round
    {
        public readonly DateTimeOffset StartedAt = DateTimeOffset.Now;
        public DateTimeOffset? FinishedAt;
        public readonly List<TaskResult> Results = new List<TaskResult>();

        /// <summary>付费货币余额。开始时还没登录，就取登录后第一次读到的值。</summary>
        public long? GemBefore, GemAfter;
        public ScoutBalance ScoutAtHome;

        /// <summary>每日任务的最终状态，每项是 {type, id, progress, goal, endAt, status}。读到新的就整份换掉。</summary>
        public List<object> DailyMissions;

        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["startedAt"] = Clock.Iso(StartedAt),
            ["finishedAt"] = FinishedAt.HasValue ? Clock.Iso(FinishedAt.Value) : null,
            ["results"] = Results.ConvertAll(r => (object)r.ToJson()),
            ["gem"] = new Dictionary<string, object> { ["before"] = GemBefore, ["after"] = GemAfter },
            ["dailyMissions"] = DailyMissions,
        };
    }
}
