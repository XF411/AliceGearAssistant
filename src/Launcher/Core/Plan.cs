using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Launcher
{
    /// <summary>一轮跑哪些任务、按什么顺序。</summary>
    public static class Plan
    {
        // 解析要在自动战斗前后各一次；战斗打完才会有新的任务奖励，所以领奖收在最后
        static readonly string[] head = { "enter", "inbox", "mission_claim", "beginner_claim", "free_gacha", "gear_shop_free", "analyze", "auto_battle", "analyze" };
        static readonly string[] tail = { "mission_claim", "inbox", "verify" };

        /// <summary>还没连过插件时先显示这些，连上后以插件给的为准。</summary>
        public static readonly List<TaskInfo> Fallback = new List<TaskInfo>
        {
            new TaskInfo { Id = "enter", Name = "进主页" },
            new TaskInfo { Id = "inbox", Name = "受取箱" },
            new TaskInfo { Id = "mission_claim", Name = "领任务奖励" },
            new TaskInfo { Id = "beginner_claim", Name = "领新手任务" },
            new TaskInfo { Id = "free_gacha", Name = "免费招募" },
            new TaskInfo { Id = "gear_shop_free", Name = "ギアオク 免费品" },
            new TaskInfo { Id = "analyze", Name = "解析贝壳" },
            new TaskInfo { Id = "auto_battle", Name = "用掉每日戦術計画書" },
            new TaskInfo { Id = "verify", Name = "核对每日任务" },
            new TaskInfo { Id = "story", Name = "推主线", DefaultOn = false },
        };

        /// <summary>按固定顺序排好勾选的任务。插件新增的、这里不认识的，放在收尾之前。</summary>
        public static List<string> Daily(IEnumerable<TaskInfo> tasks, Func<TaskInfo, bool> wanted)
        {
            var on = tasks.Where(wanted).Select(t => t.Id).ToList();
            var others = on.Except(head).Except(tail);
            var plan = new List<string>();
            foreach (var id in head.Concat(others).Concat(tail))
                if (on.Contains(id) && plan.LastOrDefault() != id) plan.Add(id);
            return plan;
        }
    }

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
