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
}
