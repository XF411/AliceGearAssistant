using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace AliceGearAssistant
{
    /// <summary>任务运行时拿到的东西：报步骤、写日志、取选项、报结果。</summary>
    public sealed class TaskContext
    {
        readonly Dictionary<string, object> options;

        public readonly DailyTask Task;
        public readonly Round Round;
        public readonly DateTimeOffset StartedAt = DateTimeOffset.Now;

        public string CurrentStep { get; private set; } = "准备";
        public Outcome Outcome { get; private set; } = Outcome.Failed;
        public string Detail { get; private set; } = "任务结束了，但没有报告结果";

        /// <summary>任务中途结束（出问题、超时、按要求停止）时要先做的收尾，比如解散自己建的房间。没有就是 null。最多 30 秒，期间不理会停止请求。</summary>
        public Func<IEnumerator> Undo;
        /// <summary>收尾做成了什么，接在结果说明后面。</summary>
        public string UndoNote = "";

        readonly string name;

        /// <summary>name：日志里用的名字，默认是任务名。常驻功能借用任务的步骤时另起一个。</summary>
        public TaskContext(DailyTask task, Round round, Dictionary<string, object> options, string name = null)
        {
            Task = task;
            this.name = name ?? task.Name;
            Round = round;
            this.options = options;
        }

        /// <summary>进入新的一步：界面上显示，也记进日志。同一步重复报只算一次。</summary>
        public void Step(string text)
        {
            if (CurrentStep == text) return;
            CurrentStep = text;
            Info(text);
        }

        public void Info(string text) => Log.Info($"[{name}] {text}");
        public void Warn(string text) => Log.Warn($"[{name}] {text}");

        /// <summary>报告结果。只有确认生效了才报 Done。</summary>
        public void Finish(Outcome outcome, string detail)
        {
            Outcome = outcome;
            Detail = detail;
        }

        /// <summary>取本任务的选项。POST /run 里写成 {"options":{"任务id":{"名字":值}}}。</summary>
        public T Option<T>(string name, T fallback)
        {
            if (options == null || !options.TryGetValue(name, out var v) || v == null) return fallback;
            try { return (T)Convert.ChangeType(v, typeof(T), CultureInfo.InvariantCulture); }
            catch (Exception) { Warn($"选项 {name} 的值不对，用默认值 {fallback}"); return fallback; }
        }
    }
}
