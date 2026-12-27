using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>出击前用服务器时钟复查，跨刷新点的战斗只收尾，不按旧计划续排。</summary>
    public sealed class BattleWindow
    {
        readonly DateTimeOffset start;

        public BattleWindow(Round round)
        {
            if (!DailyWindow.Same(round.StartedAt, DateTimeOffset.Now))
                throw TaskEnd.Blocked("本轮跨过日服刷新点，未出击，请重新开始日常");
            start = ServerNow();
            if (!DailyWindow.Same(round.StartedAt, start))
                throw TaskEnd.Blocked("本轮开始时间与日服时间不在同一刷新时段，请核对系统时间后重试");
        }

        static DateTimeOffset ServerNow() => GameState.ServerTime ?? throw TaskEnd.Blocked("读不到服务器时间，暂停出击");

        public long Check()
        {
            var now = ServerNow();
            if (!DailyWindow.Same(start, now)) throw TaskEnd.Blocked("已跨过日服刷新点，旧出击计划已停止，请重新开始日常");
            return now.ToUnixTimeSeconds();
        }

        /// <summary>开始以后过了日本时间零点，每日任务已经换新。读不到服务器时间就当没有。</summary>
        public bool NewDay => GameState.ServerTime is DateTimeOffset now && !DailyWindow.SameDay(start, now);

        public void CheckStages(IEnumerable<Weekday> stages)
        {
            var now = Check();
            if (stages.Any(stage => !stage.Available(now))) throw TaskEnd.Blocked("曜日开放时间或进度已变化，停止出击");
        }
    }
}
