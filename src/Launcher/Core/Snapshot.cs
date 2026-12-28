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
}
