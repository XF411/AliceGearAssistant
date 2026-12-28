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
    /// <summary>GET /status 的内容，格式见 docs/design.md。</summary>
    public sealed class PluginStatus
    {
        public string State, Page, Task, Step;
        public DateTimeOffset? StartedAt;
        public List<string> Queue;
        public List<TaskResult> Results;
        /// <summary>自检没过的项目。</summary>
        public List<string> Broken;
        /// <summary>常驻功能，旧插件没有就是 null。</summary>
        public Dictionary<string, ResidentState> Resident;

        public bool Interrupted;
        public bool Idle => State == "idle";

        public static PluginStatus From(object o)
        {
            var current = o.Get("current");
            return new PluginStatus
            {
                State = o.Text("state"), Page = o.Text("page"), Task = current.Text("task"), Step = current.Text("step"),
                StartedAt = DateTimeOffset.TryParse(current.Text("startedAt"), out var t) ? t : (DateTimeOffset?)null,
                Queue = o.Items("queue").OfType<string>().ToList(),
                // 旧插件没有整轮标志，不能据单项结果推断可以退出。
                Interrupted = o.Flag("interrupted", true),
                Results = o.Items("results").ConvertAll(TaskResult.From),
                Broken = o.Items("selfCheck").Where(c => !c.Flag("ok")).Select(c => c.Text("name") + "：" + c.Text("detail")).ToList(),
                Resident = ResidentState.From(o.Get("resident")),
            };
        }
    }
}
