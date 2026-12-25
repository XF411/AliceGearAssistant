using System;
using System.Diagnostics;

namespace AliceGearAssistant.Launcher
{
    /// <summary>不受系统时间影响的计时。等待和超时都用它，电脑时间被改了也不会误判。</summary>
    public static class Steady
    {
        static readonly Stopwatch watch = Stopwatch.StartNew();
        public static TimeSpan Now => watch.Elapsed;
    }
}
