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
}
