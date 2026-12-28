using System;
using System.Collections;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>一轮运行的记录，结束后写成 runtime/results 里的一个文件。</summary>
    public sealed class Round
    {
        public readonly DateTimeOffset StartedAt = DateTimeOffset.Now;
        public DateTimeOffset? FinishedAt;
        /// <summary>整轮被迫中断，包括在最后一项遇到全局报错。普通任务有未领的奖励不算中断。</summary>
        public bool Interrupted { get; internal set; }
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
            ["interrupted"] = Interrupted,
            ["results"] = Results.ConvertAll(r => (object)r.ToJson()),
            ["gem"] = new Dictionary<string, object> { ["before"] = GemBefore, ["after"] = GemAfter },
            ["dailyMissions"] = DailyMissions,
        };
    }
}
