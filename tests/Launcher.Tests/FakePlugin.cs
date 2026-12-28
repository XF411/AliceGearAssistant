using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>只有 /status 和 /resident 的假插件。</summary>
    sealed class FakePlugin : IDisposable
    {
        readonly HttpListener listener = new HttpListener();
        public readonly Dictionary<string, object> On = new Dictionary<string, object> { ["analyze"] = false, ["battle"] = false, ["mute"] = true };
        public readonly List<string> Posts = new List<string>();
        /// <summary>/resident 返回的状态码，200 是正常。</summary>
        public int Answer = 200;
        /// <summary>收到设置以后等多久才回。</summary>
        public Task Hold = Task.CompletedTask;
        public readonly PluginClient Client;

        public FakePlugin(int pid)
        {
            var free = new TcpListener(IPAddress.Loopback, 0);
            free.Start();
            var port = ((IPEndPoint)free.LocalEndpoint).Port;
            free.Stop();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            Client = new PluginClient(new Session { Pid = pid, Port = port, Token = "t" });
            Task.Run(Serve);
        }

        async Task Serve()
        {
            try
            {
                while (true)
                {
                    var c = await listener.GetContextAsync();
                    var status = 200;
                    object All() => On.ToDictionary(p => p.Key, p => (object)new Dictionary<string, object> { ["on"] = p.Value, ["state"] = p.Value is true ? "waiting" : "off", ["detail"] = p.Key });
                    object body = null;
                    if (c.Request.HttpMethod == "POST")
                    {
                        var text = new StreamReader(c.Request.InputStream).ReadToEnd();
                        Posts.Add(text);
                        await Hold;
                        status = Answer;
                        if (status == 200) foreach (var p in (Dictionary<string, object>)Json.Parse(text)) On[p.Key] = p.Value;
                        body = status == 200 ? All() : new Dictionary<string, object> { ["error"] = "出错 " + status };
                    }
                    else body = new Dictionary<string, object> { ["state"] = "idle", ["resident"] = Answer == 404 ? null : All() };
                    var bytes = System.Text.Encoding.UTF8.GetBytes(Json.Write(body));
                    c.Response.StatusCode = status;
                    c.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    c.Response.Close();
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException) { }
        }

        /// <summary>像 GameLink 那样看一眼。</summary>
        public async Task<Snapshot> Look()
        {
            var at = Steady.Now;
            return new Snapshot { State = LinkState.Ready, Client = Client, AskedAt = at, Status = await Client.Status() };
        }

        public void Dispose() => listener.Close();
    }
}
