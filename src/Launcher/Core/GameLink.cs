using System;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    public enum LinkState
    {
        /// <summary>游戏没开。</summary>
        NoGame,
        /// <summary>游戏开着，插件还没准备好。</summary>
        NoPlugin,
        /// <summary>插件连上过，现在没有响应。</summary>
        Silent,
        Ready,
    }

    /// <summary>某一刻的游戏情况。</summary>
    public sealed class Snapshot
    {
        public LinkState State;
        public int Pid;
        public IntPtr Window;
        public bool Minimized;
        /// <summary>最近一次读到的状态；没连上过是 null，没响应时是旧的。</summary>
        public PluginStatus Status;
        /// <summary>什么时候问的状态。在它之后改过的东西，这份状态里还是旧的。</summary>
        public TimeSpan AskedAt;
        /// <summary>插件没连上时是 null。</summary>
        public PluginClient Client;
        /// <summary>正弹着的系统消息框。</summary>
        public string Dialog;
        public TimeSpan Uptime;
        /// <summary>多久没有任何进展：任务在跑时看步骤和日志，没响应时从断开算起。</summary>
        public TimeSpan Quiet;
    }

    /// <summary>每秒看一次游戏，界面和运行流程都用它的结果。在哪个线程调用 Watch，事件就在哪个线程上。</summary>
    public sealed class GameLink
    {
        public readonly Func<GameFolder> Folder;
        readonly Journal journal;
        TaskCompletionSource<Snapshot> next = NewNext();
        PluginClient client;
        PluginStatus status;
        long logAt;
        string progress, trouble;
        TimeSpan progressAt, answeredAt;

        public GameLink(Func<GameFolder> folder, Journal journal)
        {
            Folder = folder;
            this.journal = journal;
        }

        public int IntervalMs = 1000;
        public Snapshot Now { get; private set; } = new Snapshot();
        public event Action Updated;

        static TaskCompletionSource<Snapshot> NewNext() => new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>等下一次结果。</summary>
        public Task<Snapshot> Next() => next.Task;

        public async Task Watch(Func<bool> stopped)
        {
            while (!stopped())
            {
                try { Now = await Look(); }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is System.IO.IOException || e is UnauthorizedAccessException)
                {
                    // 偶尔看一眼失败不要紧，下一秒再看。同样的错误只记一次
                    if (e.Message != trouble) journal.Warn("查看游戏状态时出错：" + e.Message);
                    trouble = e.Message;
                }
                // 界面更新出错也要接着看，否则正在等结果的流程会永远停住
                try { Updated?.Invoke(); }
                finally
                {
                    var done = next;
                    next = NewNext();
                    done.SetResult(Now);
                }
                await Task.Delay(IntervalMs);
            }
        }

        async Task<Snapshot> Look()
        {
            var folder = Folder();
            if (folder == null) { client = null; return new Snapshot(); }
            Session session = null;
            var s = await Task.Run(() =>
            {
                var pid = GameProcess.Find(folder.Root);
                var window = GameProcess.Window(pid);
                session = pid == 0 ? null : Session.Read(folder.RuntimeDir, pid);
                return new Snapshot { Pid = pid, Window = window, Minimized = window != IntPtr.Zero && Native.IsIconic(window), Dialog = GameProcess.Dialog(folder.Root, pid), Uptime = pid == 0 ? TimeSpan.Zero : GameProcess.Uptime(pid) };
            });
            s.State = s.Pid == 0 ? LinkState.NoGame : session == null ? LinkState.NoPlugin : LinkState.Silent;
            if (session == null) { client = null; status = null; return s; }
            if (client == null || client.Session.Token != session.Token) { client = new PluginClient(session); status = null; logAt = 0; Moved("new"); answeredAt = progressAt; }
            s.Client = client;
            s.AskedAt = Steady.Now;

            try
            {
                status = await client.Status();
                await ReadLog();
                s.State = LinkState.Ready;
                answeredAt = Steady.Now;
                if (status.Idle || progress != Signature()) Moved(Signature());
            }
            catch (Exception e) when (PluginClient.IsSilent(e)) { }
            catch (PluginError e) { journal.Warn("插件报错：" + e.Message); }
            s.Status = status;
            s.Quiet = Steady.Now - (s.State == LinkState.Ready ? progressAt : answeredAt);
            return s;
        }

        string Signature() => status.State + "|" + status.Task + "|" + status.Step + "|" + status.Results.Count + "|" + logAt;

        void Moved(string signature) { progress = signature; progressAt = Steady.Now; }

        async Task ReadLog()
        {
            var o = await client.Log(logAt);
            foreach (var line in o.Items("lines"))
                journal.Add(DateTimeOffset.TryParse(line.Text("time"), out var t) ? t.LocalDateTime : DateTime.Now, line.Text("level"), line.Text("text"));
            logAt = (long)o.Number("next");
        }
    }
}
