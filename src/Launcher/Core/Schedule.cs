using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Launcher
{
    /// <summary>每日定时。只在程序开着时有效。</summary>
    public static class Schedule
    {
        static readonly TimeSpan Late = TimeSpan.FromMinutes(30);

        public static bool TryParse(string text, out TimeSpan time) =>
            TimeSpan.TryParseExact((text ?? "").Trim().Replace('：', ':'), new[] { @"h\:mm", @"hh\:mm" }, null, out time);

        public static DateTime Next(DateTime now, TimeSpan at) => now < now.Date + at ? now.Date + at : now.Date.AddDays(1) + at;

        /// <summary>
        /// last 是上次检查的时刻。到点返回 true；电脑睡着了、晚了超过 30 分钟返回 false；还没到点返回 null。
        /// </summary>
        public static bool? Due(DateTime last, DateTime now, TimeSpan at)
        {
            var next = Next(last, at);
            if (now < next) return null;
            // 睡了不止一天时，看最近的那一次
            while (next.AddDays(1) <= now) next = next.AddDays(1);
            return now - next <= Late;
        }

        /// <summary>两次检查之间系统时间有没有被改过。steady 是这段时间实际过了多久，睡眠也算在内。</summary>
        public static bool ClockMoved(DateTime last, DateTime now, TimeSpan steady) => (now - last - steady).Duration() > TimeSpan.FromMinutes(2);
    }
}
