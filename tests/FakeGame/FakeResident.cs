using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using static AliceGearAssistant.FakeGame.Program;

namespace AliceGearAssistant.FakeGame
{
    /// <summary>
    /// 常驻功能的假接口：开关是真的，状态只做做样子。收到的每次设置都记在同目录的 resident.log。
    /// 出现 hotkey 文件等于在游戏里按了一次 Ctrl+F8；blocked 文件里写的是循环解析停下的原因。
    /// </summary>
    sealed class FakeResident
    {
        readonly Dictionary<string, bool> on = new Dictionary<string, bool> { ["analyze"] = false, ["battle"] = false, ["mute"] = true };
        readonly Runner runner;

        public FakeResident(Runner runner) => this.runner = runner;

        /// <summary>自己的接口自己答，其余交给插件真正的那份。</summary>
        public object Handle(HttpRequest r, Func<HttpRequest, object> others)
        {
            var old = scenario == "oldplugin";
            if (r.Path == "/resident")
            {
                if (old || r.Method != "POST") throw new HttpError(404, "没有这个接口：" + r.Method + " " + r.Path);
                File.AppendAllText(Path.Combine(root, "resident.log"), r.Body + "\n");
                if (!(Json.Parse(r.Body) is Dictionary<string, object> asked) || asked.Any(a => !on.ContainsKey(a.Key) || !(a.Value is bool))) throw new HttpError(400, "开关只能是 true 或 false");
                foreach (var a in asked) on[a.Key] = (bool)a.Value;
                return All();
            }
            var answer = others(r);
            if (r.Path == "/status" && answer is Dictionary<string, object> status)
                if (old) status.Remove("resident"); else status["resident"] = All();
            return answer;
        }

        object All()
        {
            var hotkey = Path.Combine(root, "hotkey");
            if (File.Exists(hotkey)) { File.Delete(hotkey); on["battle"] = !on["battle"]; }
            var why = Path.Combine(root, "blocked");
            object One(string key, string state, string detail) => Api.Map("on", on[key], "state", on[key] ? state : "off", "detail", on[key] ? detail : "");
            return Api.Map(
                "analyze", File.Exists(why) ? One("analyze", "blocked", File.ReadAllText(why)) : runner.Busy ? One("analyze", "paused", "日常在跑，先让开") : One("analyze", "waiting", "四个槽都在解析，最早 21:40 好"),
                "battle", runner.Busy ? One("battle", "paused", "日常在跑，先让开") : One("battle", "waiting", "等你进入单人战斗"),
                "mute", One("mute", "waiting", "游戏最小化后静音"));
        }
    }
}
