using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>每次按游戏当前记录重算。先分票再按组执行，不能让先打开的组占走其他组的高难度名额。</summary>
    public static class WeekdayPlan
    {
        // 客户端 QuestStatus：Invalid / Always / NeedClear / NeedPlay。已通关的关卡不重打。
        public static bool TicketAllowed(int rule, int status) =>
            (status == 0 || status == 1) && (rule == 1 || rule == 3 && status == 1);

        public static List<Weekday> Select(IEnumerable<Weekday> stages, int tickets, bool regular,
            IList<PlayerParties> parties, List<DailyMission> missions, int current, bool change, long now)
        {
            if (tickets < 0 || tickets == 0 && !regular) return new List<Weekday>();
            var eligible = stages.Where(s => s.Available(now) && (tickets == 0 || s.CanDelegate)
                    && s.Weapon >= 1 && s.Weapon <= 4)
                .Select(s => new { Stage = s, Party = Weekday.BestParty(parties, missions, current, s.Weapon, change) })
                .Where(x => x.Party >= 0);
            // 同难度把最后的票优先给能兼顾未完成每日武器的编队。普通补关从易到难。
            return eligible.OrderBy(x => tickets == 0 ? x.Stage.Level : -x.Stage.Level)
                .ThenByDescending(x => missions.Count(m => m.Type == DailyMission.Kind.Weapon && m.Left > 0 && parties[x.Party].Meets(m)))
                .ThenBy(x => x.Stage.Group)
                .Select(x => x.Stage).Take(tickets == 0 ? int.MaxValue : tickets).ToList();
        }

        /// <summary>优先在当前页执行已分配的名额。一次连打共用一个编队，普通出击只能单关。</summary>
        public static List<Weekday> Batch(List<Weekday> selected, int currentGroup, int tickets)
        {
            if (selected.Count == 0) return new List<Weekday>();
            var first = selected.FirstOrDefault(x => x.Group == currentGroup) ?? selected[0];
            if (tickets == 0) return new List<Weekday> { first };
            return selected.Where(x => x.Group == first.Group && x.Weapon == first.Weapon).ToList();
        }

        public static bool QueueMatches(List<Weekday> picks, int tickets, IList<uint> ids, IList<int> kinds) =>
            picks.Count > 0 && picks.Count <= tickets && ids.Count == kinds.Count && kinds.All(x => x == 1)
            && picks.All(s => s.Id != 0 && s.CanDelegate && s.Unfinished && s.Group == picks[0].Group && s.Weapon == picks[0].Weapon)
            && picks.Select(s => s.Id).SequenceEqual(ids) && ids.Distinct().Count() == ids.Count;

        /// <summary>回到列表时允许新关变成已读，不允许关卡被替换、旧通关倒退或计划外新增通关。</summary>
        public static bool Consistent(IEnumerable<Weekday> previous, List<Weekday> current, List<Weekday> picks)
        {
            var before = previous.ToList();
            return before.Count == current.Count && before.All(a => current.Any(b => a.Group == b.Group
                && a.Id == b.Id && a.Level == b.Level && a.Weapon == b.Weapon && a.Expires == b.Expires
                && (a.Status == b.Status || a.Status == 0 && b.Status == 1
                    || a.Unfinished && picks.Any(p => p.Id == a.Id && p.Group == a.Group) && (b.Status == 2 || b.Status == 3))));
        }

        public static Outcome Result(IEnumerable<Weekday> stages, int fought, bool lost)
        {
            if (lost || !stages.Any() || stages.Any(x => x.Status != 3)) return Outcome.Blocked;
            return fought > 0 ? Outcome.Done : Outcome.Nothing;
        }

        public static string Summary(int group, IList<Weekday> stages)
        {
            var partial = stages.Where(x => x.Status == 2).Select(x => x.Difficulty + x.Missing).ToList();
            var missed = stages.Where(x => x.Status != 2 && x.Status != 3).Select(x => x.Difficulty).ToList();
            return $"{Weekday.Label(group)} 满星 {stages.Count(x => x.Status == 3)}/{stages.Count}"
                + (partial.Any() ? "，已通关但星标未全 " + string.Join("/", partial) : "")
                + (missed.Any() ? "，未通关 " + string.Join("/", missed) : "");
        }
    }
}
