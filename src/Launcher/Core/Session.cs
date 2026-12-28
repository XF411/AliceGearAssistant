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
}
