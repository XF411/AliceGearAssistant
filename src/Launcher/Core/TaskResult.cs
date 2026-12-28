using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    public sealed class TaskResult
    {
        public string Task, Status, Detail = "", StartedAt;
        public double Seconds;
        /// <summary>插件认为重启游戏后可以接着跑，比如弹了断线报错框。</summary>
        public bool Restart;

        public static TaskResult From(object o) => new TaskResult
        {
            Task = o.Text("task"), Status = o.Text("status"), Detail = o.Text("detail"), StartedAt = o.Text("startedAt"), Seconds = o.Number("seconds"), Restart = o.Flag("restart"),
        };

        public object ToJson() => new Dictionary<string, object> { ["task"] = Task, ["status"] = Status, ["detail"] = Detail, ["startedAt"] = StartedAt, ["seconds"] = Seconds };
    }
}
