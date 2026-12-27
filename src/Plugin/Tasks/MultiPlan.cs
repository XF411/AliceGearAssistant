using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>
    /// 单人联机打哪一档、还打几把、什么时候停。只记数，不碰游戏。
    /// 先从最高档打，输了就降一档，不再往上试。打输的算不算次数由服务器定，所以这里先按算的数，打完一批再对任务页。
    /// </summary>
    public sealed class MultiPlan
    {
        /// <summary>每日只要 5 次，四档各输一把也够用。到了还没够，就是哪里不对，不能一直打下去。</summary>
        public const int MaxFights = 10;

        List<int> levels = new List<int>();
        int below = int.MaxValue, before, batch, batchWon;

        public MultiPlan(int left) => Need = before = left;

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
            levels = open.Where(l => l < below).ToList();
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
            if (won) batchWon++;
            else
            {
                Lost++;
                below = Level;
                if (levels.Min() == Level) Stop = $"最低一档（推荐等级 {Level}）也打输了，请加强角色和装备后再试";
            }
            if (Stop == null && Need > 0 && Fought >= MaxFights) Stop = TooMany;
            return won && More;
        }

        /// <summary>打完一批，用任务页上还差的次数核对。newDay 是打的途中过了日本时间零点。返回 true 就是够了；否则接着打剩下的，不能再打时 Stop 里有原因。</summary>
        public bool Verify(int left, bool newDay = false)
        {
            if (left == 0) return true;
            var gained = before - left;
            if (newDay) Stop = "打的途中过了日本时间零点，任务页上已经是新的一天，前一天的次数没法核对。请重新开始日常";
            else if (gained < 0 || gained > batch) Stop = $"打了 {batch} 把，任务页却从还差 {before} 次变成还差 {left} 次，可能跨过了刷新时间，请重新开始日常";
            // 整批都输、又没涨，说明输的不算次数，那就按降档接着打；有赢的还不涨才是真有问题
            else if (gained == 0 && batchWon > 0) Stop = $"打了 {batch} 把，赢了 {batchWon} 把，任务页的次数一点没增加";
            else if (Stop == null && Fought >= MaxFights) Stop = TooMany;
            before = Need = left;
            batch = batchWon = 0;
            return false;
        }

        static string TooMany => $"已经打了 {MaxFights} 把，次数还是不够";
    }
}
