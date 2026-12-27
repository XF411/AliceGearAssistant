using System;

namespace AliceGearAssistant
{
    /// <summary>日本时间零点换每日任务，15 点换登录日。旧计划不能跨这两处边界继续出击。</summary>
    public static class DailyWindow
    {
        public static bool Same(DateTimeOffset start, DateTimeOffset now)
        {
            var jst = TimeSpan.FromHours(9);
            var a = start.ToOffset(jst);
            var b = now.ToOffset(jst);
            return a.Date == b.Date && (a.Hour < 15) == (b.Hour < 15);
        }
    }
}
