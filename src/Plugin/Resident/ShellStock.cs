using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>手上有多少贝壳、空着几个解析槽、最早多久后有槽充好。</summary>
    public sealed class ShellStock
    {
        /// <summary>读不到就是 null。</summary>
        public long? Shells;
        /// <summary>空着的槽。读不到就是 null，要开窗才知道。</summary>
        public int? Empty;
        /// <summary>最早再过多少秒有槽充好；已经有空槽就是 0。</summary>
        public double Wait;

        /// <summary>readyAt：每个槽充好的时间（Unix 秒），0 是空着。和游戏自己的算法一样，到点以后才算空。</summary>
        public static ShellStock From(IList<long> readyAt, long? shells, long? now)
        {
            var stock = new ShellStock { Shells = shells };
            if (readyAt == null || readyAt.Count == 0 || now == null) return stock;
            stock.Empty = readyAt.Count(t => t == 0 || t < now);
            if (stock.Empty == 0) stock.Wait = readyAt.Min() - now.Value + 1;
            return stock;
        }

        /// <summary>给人看的剩余时间。</summary>
        public static string Left(double seconds)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling(seconds / 60));
            return minutes < 60 ? $"{minutes} 分钟" : minutes % 60 == 0 ? $"{minutes / 60} 小时" : $"{minutes / 60} 小时 {minutes % 60} 分钟";
        }
    }
}
