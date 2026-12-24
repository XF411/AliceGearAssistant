using System;

namespace AliceGearAssistant
{
    /// <summary>超时和等待用的时钟。游戏卡住或电脑睡眠时最多只走 0.5 秒，避免一醒来就全部超时。</summary>
    public static class Clock
    {
        public static double Now { get; private set; }

        public static void Advance(double seconds) => Now += Math.Max(0, Math.Min(seconds, 0.5));

        /// <summary>给人看和写文件用的时间。</summary>
        public static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
    }
}
