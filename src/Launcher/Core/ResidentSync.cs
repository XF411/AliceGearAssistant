using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AliceGearAssistant.Launcher
{
    /// <summary>
    /// 让“常驻”页的开关和游戏里的保持一致：每开一次游戏发一次，之后谁改了就跟谁。
    /// 和 GameLink 在同一个线程上用。
    /// </summary>
    public sealed class ResidentSync
    {
        readonly Settings settings;
        readonly Journal log;
        readonly Action save;
        /// <summary>还没告诉游戏的开关。</summary>
        readonly HashSet<string> unsent = new HashSet<string>();
        PluginClient client;
        TimeSpan answeredAt;
        bool sending;

        public ResidentSync(Settings settings, Journal log, Action save)
        {
            this.settings = settings;
            this.log = log;
            this.save = save;
        }

        /// <summary>开关变了，或者发完有了结果，界面该更新了。</summary>
        public event Action Changed;
        /// <summary>连着的插件太旧，没有常驻功能。</summary>
        public bool TooOld { get; private set; }
        /// <summary>开关为什么没能告诉游戏，正常时是 null。</summary>
        public string Problem { get; private set; }

        Dictionary<string, ResidentState> now;
        /// <summary>这个功能在游戏里的情况；没连上，或者改动还没发到，是 null。</summary>
        public ResidentState Now(string key) => now != null && !unsent.Contains(key) && now.TryGetValue(key, out var r) ? r : null;

        public bool IsOn(string key) => (bool)settings.Resident[key];

        public void Switch(string key, bool on)
        {
            settings.Resident[key] = on;
            settings.ResidentSentTo = "";
            unsent.Add(key);
            if (!TooOld) Problem = null;
            save();
            _ = Send();
            Changed?.Invoke();
        }

        /// <summary>每次看过游戏后调用。</summary>
        public void Follow(Snapshot s)
        {
            if (s.Client != client)
            {
                client = s.Client;
                TooOld = false;
                Problem = null;
                now = null;
                if (client != null && client.Session.Id != settings.ResidentSentTo) unsent.UnionWith(settings.Resident.Keys);
            }
            if (s.State != LinkState.Ready) return;
            if (unsent.Count > 0) _ = Send();
            else if (s.AskedAt >= answeredAt) Take(s.Status.Resident);
        }

        void Take(Dictionary<string, ResidentState> latest)
        {
            now = latest;
            if (now == null) return;
            var changed = settings.Resident.Keys.Where(k => now.TryGetValue(k, out var r) && r.On != IsOn(k)).ToList();
            foreach (var key in changed) settings.Resident[key] = now[key].On;
            if (changed.Count > 0) save();
        }

        async Task Send()
        {
            if (sending || Problem != null || client == null) return;
            sending = true;
            var to = client;
            var values = unsent.ToDictionary(k => k, k => settings.Resident[k]);
            try
            {
                var answer = await to.Resident(values);
                // 等回复时换了游戏，或者又点了一下，下次再发
                if (to != client) return;
                unsent.RemoveWhere(k => values.TryGetValue(k, out var sent) && Equals(sent, settings.Resident[k]));
                answeredAt = Steady.Now;
                if (unsent.Count > 0) return;
                settings.ResidentSentTo = to.Session.Id;
                Take(answer);
                save();
            }
            // 刚启动或者卡住了，下一秒再发
            catch (Exception e) when (PluginClient.IsSilent(e)) { }
            catch (PluginError e)
            {
                if (to != client) return;
                TooOld = e.Status == 404;
                Problem = TooOld ? "游戏里的插件是旧版，没有这项功能。请关掉游戏，到“选项”页点“更新”" : "没能告诉游戏：" + e.Message;
                log.Warn("常驻功能没有生效。" + Problem);
            }
            finally
            {
                sending = false;
                Changed?.Invoke();
            }
        }
    }
}
