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
    /// <summary>
    /// 常驻开关和游戏里保持一致。Run 对着本机上一个假接口，专演没响应、报错、慢回复，不开游戏也不开窗口。
    /// Wire 对着假游戏里插件真正的接口，核对两边写的名字、状态、默认值和错误码是同一套。
    /// </summary>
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

        public static void Wire(string root, Action<string> fresh, Action stop)
        {
            fresh("normal");
            // 从旧设置开始：勾过循环解析，关掉过静音
            Directory.CreateDirectory(Settings.LocalDir);
            File.WriteAllText(Path.Combine(Settings.LocalDir, "settings.json"), "{\"gameDir\":" + Json.Write(root) + ",\"tasks\":{\"analyze_loop\":true},\"options\":{\"enter\":{\"muteMinimized\":false}}}");
            CommandLine.Wait(async () => { await Wire(root); return 0; });
            stop();
        }

        static async Task Wire(string root)
        {
            var settings = Settings.Load();
            var log = new Journal("-test");
            var sync = new ResidentSync(settings, log, settings.Save);
            var rows = settings.Resident.Keys.ToDictionary(k => k, k => new ResidentItem(sync, k, k, "", k, ""));
            var labels = new Dictionary<string, string>();
            var link = new GameLink(settings.Folder, log) { IntervalMs = 50 };
            Dictionary<string, ResidentState> before = null;
            link.Updated += () =>
            {
                // 第一眼先不发，看插件自己的默认值
                if (link.Now.State != LinkState.Ready) return;
                if (before == null) { before = link.Now.Status.Resident; return; }
                sync.Follow(link.Now);
                foreach (var row in rows.Values) { row.Update(link.Now.State); if (row.State.Length > 0) labels[row.State] = row.Label; }
            };
            var done = false;
            var watching = link.Watch(() => done);
            string Now() => string.Join(",", rows.Values.Select(r => $"{r.Key}={r.On}:{r.State}:{r.Detail}"));
            async Task Until(string what, Func<bool> ok)
            {
                for (var clock = Stopwatch.StartNew(); !ok() && clock.Elapsed.TotalSeconds < 15;) await Task.Delay(20);
                Check("真接口：" + what, ok(), Now());
            }
            void Touch(string name, string text = "") => File.WriteAllText(Path.Combine(root, name), text);
            List<string> Posts() => File.Exists(Path.Combine(root, "resident.log")) ? File.ReadAllLines(Path.Combine(root, "resident.log")).ToList() : new List<string>();

            Process.Start(new ProcessStartInfo(Path.Combine(root, "alice_main.exe")) { UseShellExecute = false, WorkingDirectory = root }).Dispose();
            await Until("连上", () => before != null);
            var defaults = new Settings().Resident;
            Check("真接口：两边的开关名字和默认值一样", before.Count == defaults.Count && defaults.All(d => before.TryGetValue(d.Key, out var r) && Equals(r.On, d.Value) && r.Detail.Length > 0), string.Join(",", before.Select(b => b.Key + "=" + b.Value.On)));
            await Until("旧设置里的两项送到游戏里", () => rows["analyze"].State == "waiting" && rows["battle"].State == "off" && rows["mute"].State == "off");
            Check("真接口：只发一次", Posts().Count == 1, string.Join("|", Posts()));
            Check("真接口：说明是插件写的原话", rows["analyze"].Detail == "还有 3 个贝壳，约 40 分钟后有空槽", Now());

            Touch("hotkey");
            await Until("按 Ctrl+F8 打开，启动器跟着开", () => rows["battle"].On && rows["battle"].State == "waiting");
            Check("真接口：跟着改的存下来，不再发回去", Settings.Load().Resident["battle"] is true && Posts().Count == 1, string.Join("|", Posts()));
            Touch("fight");
            await Until("战斗里是正在动手", () => rows["battle"].State == "working");
            Touch("hotkey");
            await Until("战斗里按 Ctrl+F8 关掉，启动器跟着关", () => !rows["battle"].On && rows["battle"].State == "off");
            sync.Switch("battle", true);
            await Until("在启动器里再打开，这一场接着打", () => rows["battle"].State == "working");

            Touch("shell");
            await Until("有空槽就动手", () => rows["analyze"].State == "working" && rows["analyze"].Detail == "解析 1 个贝壳");
            sync.Switch("analyze", false);
            await Until("放到一半关掉，显示已关闭", () => rows["analyze"].State == "off" && !File.Exists(Path.Combine(root, "shell")));
            Touch("blocked", "解析窗打不开");
            sync.Switch("analyze", true);
            await Until("要人处理时写明原因和怎么恢复", () => rows["analyze"].State == "blocked" && rows["analyze"].Detail.StartsWith("解析窗打不开") && rows["analyze"].Detail.Contains("关掉再打开"));
            File.Delete(Path.Combine(root, "blocked"));
            sync.Switch("analyze", false);
            sync.Switch("analyze", true);
            await Until("关掉再打开就重新来过", () => rows["analyze"].State == "waiting");

            var client = link.Now.Client;
            // 循环解析两秒才看一次，要跑得比这久
            await client.Run(new[] { "enter", "inbox", "mission_claim", "free_gacha", "analyze", "extra", "verify" }, null);
            await Until("日常在跑时都先让开", () => rows["analyze"].State == "paused" && rows["battle"].State == "paused");
            await Until("日常跑完接着来", () => rows["analyze"].State == "waiting" && rows["battle"].State == "working");
            Check("真接口：五种状态启动器都认得", labels.Keys.OrderBy(k => k).SequenceEqual(new[] { "blocked", "off", "paused", "waiting", "working" }) && labels.Values.Distinct().Count() == 5 && !labels.ContainsValue("已打开"), string.Join(",", labels));

            PluginError refused = null;
            try { await client.Resident(new Dictionary<string, object> { ["analyze"] = false, ["mute"] = "true" }); }
            catch (PluginError e) { refused = e; }
            Check("真接口：值不对是 400，带中文原因，一个也没改", refused?.Status == 400 && refused.Message.Contains("mute") && (await client.Status()).Resident["analyze"].On, refused?.Message);
            done = true;
            await watching;
        }
    }
}
