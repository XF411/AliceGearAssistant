using System;

namespace AliceGearAssistant
{
    /// <summary>日本时间零点换每日任务，15 点换登录日。旧计划不能跨这两处边界继续出击。</summary>
    public static class DailyWindow
    {
        static DateTimeOffset Jst(DateTimeOffset t) => t.ToOffset(TimeSpan.FromHours(9));

        public static bool Same(DateTimeOffset start, DateTimeOffset now) => SameDay(start, now) && (Jst(start).Hour < 15) == (Jst(now).Hour < 15);

        /// <summary>没有过日本时间零点，任务页上的每日任务还是同一批。</summary>
        public static bool SameDay(DateTimeOffset start, DateTimeOffset now) => Jst(start).Date == Jst(now).Date;
    }
}
