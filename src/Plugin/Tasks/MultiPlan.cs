using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>
    /// 单人联机打哪一档、还打几把、什么时候停。只记数，不碰游戏。
    /// 先从最高档打，输了就降一档，不再往上试；最低档输了接着打最低档。
    /// 实测输的也算次数（1.109.1，四把全输，任务页涨了 4 次）。万一哪天不算了，打完一批对任务页时会发现，再按剩下的打。
    /// </summary>
    public sealed class MultiPlan
    {
        /// <summary>每日只要 5 次。打了这么多把还没够，就是哪里不对，不能一直打下去。</summary>
        public const int MaxFights = 10;

        List<int> levels = new List<int>();
        int below = int.MaxValue, before, batch, batchWon;

        public MultiPlan(int left) => Need = before = left;

        /// <summary>关任务窗也要耗时。即使刚读到 5/5，也不能把昨天的结果带到今天。</summary>
        public static bool AlreadyDone(int left, bool newDay)
        {
            if (newDay) throw TaskEnd.Blocked("读取联机次数时过了日本时间零点，请重新开始日常");
            return left == 0;
        }

        /// <summary>对任务页之前还要打几把。</summary>
        public int Need { get; private set; }
        public int Fought { get; private set; }
        public int Lost { get; private set; }
        /// <summary>这一把的推荐等级。</summary>
        public int Level { get; private set; }
        /// <summary>不能再打的原因，还能打就是 null。</summary>
        public string Stop { get; private set; }
        /// <summary>要不要再建房间。</summary>
        public bool More => Need > 0 && Stop == null;

        /// <summary>从今天能打的里面选推荐等级最高的一档，输过的和比它高的不选。没得选就返回 false。</summary>
        public bool Pick(IEnumerable<int> open)
        {
            levels = open.Where(l => l > 0 && l < below).ToList();
            if (levels.Count == 0) return false;
            Level = levels.Max();
            return true;
        }

        /// <summary>记一把。返回 true 就在同一间房接着打，false 要解散。</summary>
        public bool Record(bool won)
        {
            Fought++;
            batch++;
            Need--;
            if (won) batchWon++; else Lost++;
            var lower = !won && levels.Min() < Level;
            if (lower) below = Level;
            if (Need > 0 && Fought >= MaxFights) Stop = TooMany;
            return More && !lower;
        }

        /// <summary>打完一批，用任务页上还差的次数核对。newDay 是打的途中过了日本时间零点。返回 true 就是够了；否则接着打剩下的，不能再打时 Stop 里有原因。</summary>
        public bool Verify(int left, bool newDay = false)
        {
            if (newDay)
            {
                // 即使新任务显示 5/5，也不能据此报告前一天完成。
                Stop = "打的途中过了日本时间零点，任务页上已经是新的一天，前一天的次数没法核对。请重新开始日常";
                return false;
            }
            if (left == 0) return true;
            var gained = before - left;
            if (gained < 0 || gained > batch) Stop = $"打了 {batch} 把，任务页却从还差 {before} 次变成还差 {left} 次，可能跨过了刷新时间，请重新开始日常";
            else if (gained == 0 && batchWon > 0) Stop = $"打了 {batch} 把，赢了 {batchWon} 把，任务页的次数一点没增加";
            // 没试过低一档时还可以降档。已经在最低档输过，整批都没计数就不再重复出击。
            else if (gained == 0 && batch > 0 && levels.Count > 0 && Level == levels.Min())
                Stop = "输了没有计入次数，这个编队在最低难度也打不过";
            else if (Stop == null && Fought >= MaxFights) Stop = TooMany;
            before = Need = left;
            batch = batchWon = 0;
            return false;
        }

        static string TooMany => $"已经打了 {MaxFights} 把，次数还是不够";
    }
}
