using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>放在最后：重新读一遍每日任务，逐条列出做完没有、没做完的原因。</summary>
    public sealed class VerifyTask : DailyTask
    {
        public override string Id => "verify";
        public override string Name => "核对每日任务";
        public override string Desc => "列出还差哪些要你自己做";
        public override int Order => 90;
        public override ApiGroup[] Needs => new[] { MissionWindow.Api, DailyMission.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            ctx.Step("读每日任务");
            yield return MissionWindow.Open();
            var missions = DailyMission.From(MissionWindow.ReadDaily(ctx.Round));
            yield return Windows.CloseAll();
            if (missions.Count == 0) throw TaskEnd.Blocked("任务页没有读到每日任务，无法确认奖励");

            foreach (var m in missions) ctx.Info(m.Text + "：" + State(m, ctx.Round));
            var (outcome, detail) = Summary(missions, ctx.Round);
            ctx.Finish(outcome, detail + "。" + ScoutBalance.Compare(ctx.Round.ScoutAtHome, ScoutBalance.Read()));
        }

        /// <summary>
        /// 本程序负责的（指定武器、解析、领奖）没做完就要人看；
        /// 哪些还需手动完成单独列出，只要有未领奖项就不报全部完成。
        /// </summary>
        public static (Outcome, string) Summary(List<DailyMission> missions, Round round)
        {
            string List(IEnumerable<DailyMission> some) => string.Join("；", some.Select(m => m.Text + "，" + State(m, round)));
            bool Mine(DailyMission m) => m.Status == 1 || (m.Type == DailyMission.Kind.Multi && By(m, round) != null) || (m.Ours && By(m, round)?.Outcome != Outcome.Locked);
            var open = missions.Where(m => m.Status != 2).ToList();
            var ours = open.Where(Mine).ToList();
            var yours = open.Where(m => !Mine(m)).ToList();
            var text = $"每日任务 {missions.Count} 条，领了 {missions.Count(m => m.Status == 2)} 条";
            if (ours.Count > 0) text += "。没做完：" + List(ours);
            if (yours.Count > 0) text += "。要你自己做：" + List(yours);
            return (open.Count > 0 ? Outcome.Blocked : Outcome.Done, text);
        }

        static string State(DailyMission m, Round round)
        {
            if (m.Status == 2) return "已领";
            if (m.Status == 1) return "达成了但没领到，多半是到了持有上限";
            var why = By(m, round)?.Detail ?? "";
            return $"还差 {m.Left}" + (why == "" ? "" : $"（{why}）");
        }

        /// <summary>这一轮里负责它的任务的最后一次结果；没跑过、或没有任务负责它，就是 null。</summary>
        static TaskResult By(DailyMission m, Round round)
        {
            var task = m.Type == DailyMission.Kind.Weapon ? "auto_battle" : m.Type == DailyMission.Kind.Analyze ? "analyze" : m.Type == DailyMission.Kind.Multi ? "private_multi" : null;
            return round.Results.LastOrDefault(r => r.Task == task || (task == "analyze" && r.Task == "analyze_loop"));
        }
    }
}
