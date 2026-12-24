using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AliceGearAssistant.Launcher
{
    /// <summary>一轮的最终结果。每个要跑的任务都有一条，没跑成的也写明原因。</summary>
    public sealed class RunReport
    {
        // 退出码，说明在 docs/design.md 和 --help 里
        public const int Ok = 0, Failed = 1, NeedsHuman = 2, Maintenance = 3, NotStarted = 4, Busy = 5, BadArguments = 64;

        public DateTimeOffset StartedAt = DateTimeOffset.Now, FinishedAt;
        public List<TaskResult> Results = new List<TaskResult>();
        /// <summary>整轮没能正常走完的原因；正常走完是空。</summary>
        public string Problem = "";
        public int ExitCode, Restarts;
        public bool Stopped;
        /// <summary>任务 id 对应的中文名，回看旧记录时用。</summary>
        public Dictionary<string, object> Names = new Dictionary<string, object>();
        /// <summary>插件写的付费货币前后余额和每日任务状态，原样带上。</summary>
        public object Gem, DailyMissions;

        public string NameOf(string id) => Names.TryGetValue(id, out var n) ? n as string : id;

        public int Count(params string[] statuses) => Results.Count(r => statuses.Contains(r.Status));

        public void Judge()
        {
            FinishedAt = DateTimeOffset.Now;
            if (ExitCode != 0) return;
            ExitCode = Count("blocked") > 0 ? NeedsHuman : Count("failed") > 0 ? Failed : Count("maintenance") > 0 ? Maintenance : Problem.Length > 0 || Count("skipped") > 0 ? Failed : Ok;
        }

        /// <summary>一句话总结。</summary>
        public string Summary
        {
            get
            {
                if (Stopped) return "已停止";
                var parts = new List<string>();
                void Say(int n, string what) { if (n > 0) parts.Add(n + " 项" + what); }
                Say(Count("blocked"), "要你处理");
                Say(Count("failed"), "失败");
                Say(Count("maintenance"), "在维护");
                Say(Count("skipped"), "没有执行");
                Say(Count("locked"), "还没解锁");
                if (Results.Count > 0 && parts.Count == 0) return "全部完成";
                return parts.Count == 0 ? "没有完成" : (Count("done", "nothing") > 0 ? "完成 " + Count("done", "nothing") + " 项，" : "") + string.Join("，", parts);
            }
        }

        public object ToJson() => new Dictionary<string, object>
        {
            ["ok"] = ExitCode == Ok, ["exitCode"] = ExitCode, ["summary"] = Summary, ["problem"] = Problem, ["stopped"] = Stopped, ["restarts"] = Restarts,
            ["startedAt"] = Iso(StartedAt), ["finishedAt"] = Iso(FinishedAt),
            ["results"] = Results.ConvertAll(r => r.ToJson()), ["names"] = Names, ["gem"] = Gem, ["dailyMissions"] = DailyMissions,
        };

        static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz");

        static string Dir => Path.Combine(Settings.LocalDir, "runs");

        public void Save()
        {
            Files.Write(Path.Combine(Dir, StartedAt.ToString("yyyyMMdd-HHmmss") + ".json"), Json.Write(ToJson()));
            Files.Trim(Dir, 100);
        }

        /// <summary>上一轮的结果，没有是 null。</summary>
        public static RunReport Last()
        {
            try
            {
                var file = Directory.Exists(Dir) ? Directory.GetFiles(Dir, "*.json").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault() : null;
                if (file == null) return null;
                var o = Json.Parse(File.ReadAllText(file));
                DateTimeOffset.TryParse(o.Text("startedAt"), out var from);
                DateTimeOffset.TryParse(o.Text("finishedAt"), out var to);
                return new RunReport
                {
                    StartedAt = from, FinishedAt = to, Problem = o.Text("problem"), ExitCode = (int)o.Number("exitCode"), Restarts = (int)o.Number("restarts"), Stopped = o.Flag("stopped"),
                    Results = o.Items("results").ConvertAll(TaskResult.From), Names = o.Get("names") as Dictionary<string, object> ?? new Dictionary<string, object>(), Gem = o.Get("gem"),
                };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException) { return null; }
        }

        /// <summary>从插件写的结果文件里取余额和每日任务。取不到就空着。</summary>
        public void ReadPluginFile(string runtimeDir)
        {
            try
            {
                var file = new DirectoryInfo(Path.Combine(runtimeDir, "results")).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (file == null || file.LastWriteTimeUtc < StartedAt.UtcDateTime) return;
                var o = Json.Parse(File.ReadAllText(file.FullName));
                Gem = o.Get("gem");
                DailyMissions = o.Get("dailyMissions");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException) { }
        }
    }
}
