using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>接口内容，和传输无关。约定见 docs/design.md。都在主线程上执行。</summary>
    public sealed class Api
    {
        readonly Runner runner;

        /// <summary>页面、场景、是否已登录。</summary>
        public Func<(string page, string scene, bool loggedIn)> Where = () => ("", "", false);
        public Func<List<object>> SelfCheck = () => new List<object>();
        public Action Quit = () => { };
        /// <summary>常驻功能的开关和状态。</summary>
        public Resident Resident = new Resident();

        public Api(Runner runner) => this.runner = runner;

        public object Handle(HttpRequest r)
        {
            switch (r.Method + " " + r.Path)
            {
                case "GET /status": return Status();
                case "GET /tasks": return runner.Tasks.Select(t => Map("id", t.Id, "name", t.Name, "desc", t.Desc, "defaultOn", t.DefaultOn)).ToList();
                case "GET /log": return Log.Read(After(r.Query));
                case "POST /run": Run(r.Body); return Ok();
                case "POST /stop": runner.Stop(); return Ok();
                case "POST /resident": return Switch(r.Body);
                case "POST /quit":
                    if (runner.Busy) throw new HttpError(409, "任务还在跑，先停止再退出");
                    Quit();
                    return Ok();
                default: throw new HttpError(404, "没有这个接口：" + r.Method + " " + r.Path);
            }
        }

        object Status()
        {
            var (page, scene, loggedIn) = Where();
            var c = runner.Current;
            return Map(
                "state", runner.State, "page", page, "scene", scene, "loggedIn", loggedIn,
                "current", c == null ? null : Map("task", c.Task.Id, "step", c.CurrentStep, "startedAt", Clock.Iso(c.StartedAt)),
                "queue", runner.Queue.ToList(),
                "interrupted", runner.Round?.Interrupted ?? false,
                "results", runner.Round == null ? new List<object>() : runner.Round.Results.ConvertAll(x => (object)x.ToJson()),
                "selfCheck", SelfCheck(), "resident", Resident.ToJson());
        }

        static object Parse(string body)
        {
            try { return Json.Parse(body); }
            catch (FormatException e) { throw new HttpError(400, e.Message); }
        }

        /// <summary>日常在跑时也能改开关。</summary>
        object Switch(string body)
        {
            if (!(Parse(body) is Dictionary<string, object> map)) throw new HttpError(400, "内容要是对象，例如 {\"analyze\":true}");
            try { Resident.Set(map); }
            catch (ArgumentException e) { throw new HttpError(400, e.Message); }
            return Resident.ToJson();
        }

        void Run(string body)
        {
            if (runner.Busy) throw new HttpError(409, "上一轮还没结束");
            if (!(Parse(body) is Dictionary<string, object> map) || !map.TryGetValue("tasks", out var list) || !(list is List<object> ids) || ids.Any(i => !(i is string)))
                throw new HttpError(400, "要有 tasks，内容是任务 id 的数组");
            map.TryGetValue("options", out var options);
            if (options != null && !(options is Dictionary<string, object>)) throw new HttpError(400, "options 要是对象");
            try { runner.Start(ids.Cast<string>().ToList(), (Dictionary<string, object>)options); }
            catch (ArgumentException e) { throw new HttpError(400, e.Message); }
        }

        static long After(string query)
        {
            foreach (var part in query.Split('&'))
                if (part.StartsWith("after=") && long.TryParse(part.Substring(6), out var n)) return n;
            return 0;
        }

        static object Ok() => Map("ok", true);

        public static Dictionary<string, object> Map(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (var i = 0; i < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }
    }
}
