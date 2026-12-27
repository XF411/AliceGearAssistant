using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher.Tests
{
    /// <summary>常驻开关和游戏里保持一致。对面是本机上一个假接口，不开游戏也不开窗口。</summary>
    static class ResidentTests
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

        static void Check(string name, bool ok, string saw = null) => Program.Check(name, ok, saw);

        public static void Run() => CommandLine.Wait(async () => { await All(); return 0; });

        static async Task All()
        {
            var settings = new Settings();
            settings.Resident["analyze"] = true;
            var saves = 0;
            var lines = new List<string>();
            var log = new Journal("-test");
            log.Added += l => lines.Add(l.Text);
            ResidentSync sync = null;
            string Is() => string.Join(",", settings.Resident.Select(p => p.Key + "=" + p.Value));
            async Task Settle(Func<bool> ok) { for (var i = 0; i < 300 && !ok(); i++) await Task.Delay(10); }
            void Reopen() => sync = new ResidentSync(settings, log, () => saves++);

            Reopen();
            using (var game = new FakePlugin(100))
            {
                sync.Follow(new Snapshot());
                Check("没开游戏也能先开", sync.IsOn("analyze") && sync.Now("analyze") == null);
                var first = await game.Look();
                sync.Follow(first);
                await Settle(() => sync.Now("analyze") != null);
                Check("连上后把三个开关发一次", game.Posts.Count == 1 && Json.Parse(game.Posts[0]) is Dictionary<string, object> sent && sent.Count == 3 && sent.Flag("analyze") && !sent.Flag("battle", true) && sent.Flag("mute"), string.Join("|", game.Posts));
                Check("用游戏回的状态", sync.Now("analyze").State == "waiting" && sync.Now("battle").State == "off" && sync.Now("mute").Detail == "mute");
                sync.Follow(first);
                Check("发出之前问到的旧状态不算数", settings.Resident["analyze"] is true && sync.Now("analyze").On, Is());
                for (var i = 0; i < 3; i++) sync.Follow(await game.Look());
                Check("之后不再重复发", game.Posts.Count == 1);

                saves = 0;
                game.On["battle"] = true;
                sync.Follow(await game.Look());
                Check("在游戏里改了，这边跟着改并保存", settings.Resident["battle"] is true && saves == 1 && game.Posts.Count == 1, Is() + saves);

                var stale = await game.Look();
                sync.Switch("battle", false);
                Check("还没发到时不显示旧状态", sync.Now("battle") == null && sync.Now("mute") != null);
                sync.Follow(stale);
                await Settle(() => sync.Now("battle") != null);
                sync.Follow(stale);
                Check("在这边改，只发改的那个，也不会被旧状态改回去", settings.Resident["battle"] is false && game.On["battle"] is false && game.Posts.Count == 2 && game.Posts[1] == "{\"battle\":false}", string.Join("|", game.Posts));

                // 等回复时又点了一下
                var hold = new TaskCompletionSource<int>();
                game.Hold = hold.Task;
                sync.Switch("battle", true);
                await Settle(() => game.Posts.Count == 3);
                sync.Switch("battle", false);
                hold.SetResult(0);
                game.Hold = Task.CompletedTask;
                await Task.Delay(100);
                sync.Follow(await game.Look());
                await Settle(() => sync.Now("battle") != null);
                Check("连点两下，以最后一下为准", settings.Resident["battle"] is false && game.On["battle"] is false && game.Posts.Count == 4, Is() + string.Join("|", game.Posts));

                // 关掉启动器，在游戏里改，再打开
                game.On["mute"] = false;
                Reopen();
                sync.Follow(await game.Look());
                Check("重开启动器，还是同一个游戏就以游戏为准", game.Posts.Count == 4 && settings.Resident["mute"] is false, Is());

                game.Answer = 503;
                sync.Switch("analyze", false);
                await Task.Delay(100);
                var tries = game.Posts.Count;
                Check("没响应时不会自己连着重发", tries == 5, tries.ToString());
                game.Answer = 200;
                sync.Follow(await game.Look());
                await Settle(() => sync.Now("analyze") != null);
                Check("下次看到时再发", game.On["analyze"] is false && game.Posts.Count == 6);

                lines.Clear();
                game.Answer = 400;
                sync.Switch("battle", true);
                await Settle(() => sync.Problem != null);
                sync.Follow(await game.Look());
                sync.Follow(await game.Look());
                Check("发不成就写明原因，不反复发", sync.Problem?.Contains("出错 400") == true && !sync.TooOld && lines.Count == 1 && game.Posts.Count == 7 && settings.Resident["battle"] is true, sync.Problem + game.Posts.Count);
                game.Answer = 200;
                sync.Switch("battle", false);
                await Settle(() => sync.Now("battle") != null);
                Check("再点一下会重试", sync.Problem == null && game.On["battle"] is false);
            }

            using (var next = new FakePlugin(200))
            {
                sync.Follow(new Snapshot());
                sync.Switch("analyze", true);
                sync.Follow(await next.Look());
                await Settle(() => sync.Now("analyze") != null);
                Check("换了一个游戏进程再发一次", next.Posts.Count == 1 && next.On["analyze"] is true && next.On["mute"] is false, string.Join("|", next.Posts));

                // 没连上时改了就关掉启动器：再打开时要补发，不能被游戏里的旧开关盖掉
                sync.Follow(new Snapshot());
                sync.Switch("analyze", false);
                Reopen();
                sync.Follow(await next.Look());
                await Settle(() => sync.Now("analyze") != null);
                Check("没发到的改动，重开后补发", next.On["analyze"] is false && settings.Resident["analyze"] is false && next.Posts.Count == 2, Is());
            }

            using (var old = new FakePlugin(300) { Answer = 404 })
            {
                lines.Clear();
                for (var i = 0; i < 3; i++) { sync.Follow(await old.Look()); await Task.Delay(50); }
                sync.Switch("mute", true);
                await Task.Delay(50);
                Check("旧插件没有接口：提示更新，只问一次，开关照样存着", sync.TooOld && sync.Problem.Contains("更新") && old.Posts.Count == 1 && lines.Count == 1 && settings.Resident["mute"] is true, sync.Problem + old.Posts.Count);
                sync.Follow(new Snapshot());
                Check("旧游戏关掉后提示就没了", !sync.TooOld && sync.Problem == null);
            }
        }
    }
}
