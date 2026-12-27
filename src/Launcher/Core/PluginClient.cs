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
    public sealed class TaskInfo
    {
        public string Id, Name, Desc = "";
        public bool DefaultOn = true;

        public static TaskInfo From(object o) => new TaskInfo { Id = o.Text("id"), Name = o.Text("name"), Desc = o.Text("desc"), DefaultOn = o.Flag("defaultOn", true) };
        public object ToJson() => new Dictionary<string, object> { ["id"] = Id, ["name"] = Name, ["desc"] = Desc, ["defaultOn"] = DefaultOn };
    }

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

    /// <summary>一个常驻功能在游戏里的情况。</summary>
    public sealed class ResidentState
    {
        public bool On;
        /// <summary>off、waiting、working、paused、blocked，意思见 docs/design.md。</summary>
        public string State, Detail;

        /// <summary>旧插件没有这一段，返回 null。</summary>
        public static Dictionary<string, ResidentState> From(object o) =>
            (o as Dictionary<string, object>)?.ToDictionary(p => p.Key, p => new ResidentState { On = p.Value.Flag("on"), State = p.Value.Text("state"), Detail = p.Value.Text("detail") });
    }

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

        public bool Idle => State == "idle";

        public static PluginStatus From(object o)
        {
            var current = o.Get("current");
            return new PluginStatus
            {
                State = o.Text("state"), Page = o.Text("page"), Task = current.Text("task"), Step = current.Text("step"),
                StartedAt = DateTimeOffset.TryParse(current.Text("startedAt"), out var t) ? t : (DateTimeOffset?)null,
                Queue = o.Items("queue").OfType<string>().ToList(),
                Results = o.Items("results").ConvertAll(TaskResult.From),
                Broken = o.Items("selfCheck").Where(c => !c.Flag("ok")).Select(c => c.Text("name") + "：" + c.Text("detail")).ToList(),
                Resident = ResidentState.From(o.Get("resident")),
            };
        }
    }

    /// <summary>插件写的连接信息。</summary>
    public sealed class Session
    {
        public int Port, Pid;
        public string Token, Version, GameVersion;
        /// <summary>每次开游戏都不一样。</summary>
        public string Id => Pid + ":" + Port;

        /// <summary>读不到，或者是上次崩溃留下的（进程号对不上），返回 null。</summary>
        public static Session Read(string runtimeDir, int pid)
        {
            try
            {
                var o = Json.Parse(File.ReadAllText(Path.Combine(runtimeDir, "session.json")));
                var s = new Session { Port = (int)o.Number("port"), Pid = (int)o.Number("pid"), Token = o.Text("token"), Version = o.Text("version"), GameVersion = o.Text("gameVersion") };
                return s.Pid == pid && s.Port > 0 ? s : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is FormatException) { return null; }
        }
    }

    /// <summary>插件返回的错误。</summary>
    public sealed class PluginError : Exception
    {
        public readonly int Status;
        public PluginError(int status, string message) : base(message) => Status = status;
    }

    /// <summary>和插件说话。连不上或没响应抛 HttpRequestException / TaskCanceledException，插件报错抛 PluginError。</summary>
    public sealed class PluginClient
    {
        // 只连本机，不走系统代理
        static readonly HttpClient http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(20) };
        // 看状态等 3 秒就算没响应，好尽快去查是不是弹了消息框。下命令要等到插件自己报超时（10 秒），否则不知道执行了没有
        const int LookSeconds = 3, CommandSeconds = 13;

        public readonly Session Session;

        public PluginClient(Session session) => Session = session;

        public async Task<PluginStatus> Status() => PluginStatus.From(await Send(HttpMethod.Get, "/status"));
        public async Task<List<TaskInfo>> Tasks() => (await Send(HttpMethod.Get, "/tasks") as List<object> ?? new List<object>()).ConvertAll(TaskInfo.From).Where(t => t.Id != Plan.Retired).ToList();
        public Task<object> Log(long after) => Send(HttpMethod.Get, "/log?after=" + after);
        public Task Run(IEnumerable<string> tasks, object options) => Send(HttpMethod.Post, "/run", new Dictionary<string, object> { ["tasks"] = tasks.ToList(), ["options"] = options });
        public Task Stop() => Send(HttpMethod.Post, "/stop");
        public Task Quit() => Send(HttpMethod.Post, "/quit");

        /// <summary>开关常驻功能，只改给出的几个，返回改完的情况。插件太旧时抛 404 的 PluginError。</summary>
        public async Task<Dictionary<string, ResidentState>> Resident(Dictionary<string, object> switches) => ResidentState.From(await Send(HttpMethod.Post, "/resident", switches));

        async Task<object> Send(HttpMethod method, string path, object body = null)
        {
            using (var request = new HttpRequestMessage(method, "http://127.0.0.1:" + Session.Port + path))
            {
                request.Headers.Add("X-Token", Session.Token);
                request.Headers.ExpectContinue = false;
                if (method == HttpMethod.Post) request.Content = new StringContent(body == null ? "" : Json.Write(body), Encoding.UTF8, "application/json");
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(method == HttpMethod.Get ? LookSeconds : CommandSeconds)))
                using (var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    object data;
                    try { data = Json.Parse(text); }
                    catch (FormatException) { throw new HttpRequestException("插件返回的内容看不懂"); }
                    if (!response.IsSuccessStatusCode) throw new PluginError((int)response.StatusCode, data.Text("error"));
                    return data;
                }
            }
        }

        /// <summary>是不是连不上、没响应之类的通信问题。</summary>
        public static bool IsSilent(Exception e) => e is HttpRequestException || e is TaskCanceledException || e is PluginError p && p.Status == 503;
    }
}
