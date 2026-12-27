using System;

namespace AliceGearAssistant.Launcher
{
    /// <summary>各种等待的上限，测试时调小。</summary>
    public sealed class DailyRunLimits
    {
        public TimeSpan Launch = TimeSpan.FromMinutes(10), LaunchHint = TimeSpan.FromMinutes(1), Plugin = TimeSpan.FromMinutes(3),
            Silent = TimeSpan.FromMinutes(10), Stall = TimeSpan.FromMinutes(5), Exit = TimeSpan.FromSeconds(40);
        public int Restarts = 2;
    }
}
