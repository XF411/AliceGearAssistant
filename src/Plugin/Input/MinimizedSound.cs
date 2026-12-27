using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;

namespace AliceGearAssistant
{
    /// <summary>
    /// 游戏最小化时静音，还原就恢复，和有没有任务在跑无关。只暂存当前的混音总线音量，还原后保留游戏自身作出的新调整。
    /// </summary>
    public sealed class MinimizedSound : ResidentSwitch
    {
        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr window);

        // 游戏使用 CRI ADX。直接读写当前混音总线，不写玩家偏好，也不接触 Windows 系统音量。
        static readonly ApiGroup api = new ApiGroup("最小化静音");
        static readonly GameMember player = api.Type("Sound.Player").Member("coreInstance_g");
        MethodInfo read, write;
        double next, retryAt, findWindowAt;
        float? previous;
        bool failed, confirmed, told;
        int attempts;
        double restoredAt;
        IntPtr window;

        const string Ready = "最小化时静音，还原就恢复";

        float Read()
        {
            var args = new object[] { "MasterOut", 0f };
            read.Invoke(null, args);
            return (float)args[1];
        }

        void Write(float value) => write.Invoke(null, new object[] { "MasterOut", value });

        /// <summary>开关变了，要记下来。</summary>
        public Action Changed = () => { };

        protected override void Turned()
        {
            failed = told = false;
            next = retryAt = 0;
            if (!On) Restore();
            base.Turned();
            if (On) Say(ResidentState.Waiting, Ready);
            Changed();
        }

        /// <summary>每帧调用一次，半秒看一次。</summary>
        public void Tick()
        {
            if (restoredAt > 0 && Clock.Now >= restoredAt)
            {
                restoredAt = 0;
                try
                {
                    if (player.Get() != null && Read() > 0f) Log.Info("已确认恢复游戏音量");
                    else Log.Warn("暂时无法核对游戏音量是否恢复");
                }
                catch (Exception e) { Log.Warn("无法核对音量：" + e.Message); }
            }
            if (!On || failed || Clock.Now < next) return;
            next = Clock.Now + 0.5;
            try
            {
                if (!api.Ok) throw new InvalidOperationException("游戏更新后找不到 " + api.Missing);
                if (player.Get() == null) return;
                if (!Minimized())
                {
                    Restore();
                    attempts = 0;
                    retryAt = 0;
                    told = false;
                    Say(ResidentState.Waiting, Ready);
                    return;
                }
                if (read == null)
                {
                    var mixer = Type.GetType("CriWare.CriAtomExAsr, CriMw.CriWare.Runtime", true);
                    read = mixer.GetMethod("GetBusVolume", new[] { typeof(string), typeof(float).MakeByRefType() });
                    write = mixer.GetMethod("SetBusVolume", new[] { typeof(string), typeof(float) });
                    if (read == null || write == null) throw new MissingMethodException("找不到游戏音量接口");
                }
                var current = Read();
                // ADX 在音频线程下一次更新后才会反映写入结果。
                if (current <= 0)
                {
                    if (previous.HasValue && !confirmed) Log.Info("游戏最小化，已确认游戏静音");
                    confirmed = true;
                    attempts = 0;
                    Say(ResidentState.Working, "游戏最小化了，已静音");
                    return;
                }
                if (Clock.Now < retryAt) return;
                if (++attempts > 8)
                {
                    // 载入资源时游戏会反复重设混音，这时压不下去，过一阵再来，不能就此放弃
                    attempts = 0;
                    retryAt = Clock.Now + 30;
                    if (!told) Log.Warn("最小化静音暂时没生效，半分钟后再试");
                    told = true;
                    // 自己会再试，不用人管，所以不算 Blocked
                    Say(ResidentState.Waiting, "暂时没能静音，半分钟后再试");
                    return;
                }
                previous = current;
                Write(0f);
            }
            catch (Exception e)
            {
                failed = true;
                Restore();
                Say(ResidentState.Blocked, "静音没生效：" + e.Message);
                Log.Warn("最小化静音未生效：" + e.Message);
            }
        }

        /// <summary>找主窗口要枚举所有窗口，所以记住它，10 秒才重新找一次。</summary>
        bool Minimized()
        {
            if (Clock.Now >= findWindowAt || !IsWindow(window))
            {
                findWindowAt = Clock.Now + 10;
                using (var process = Process.GetCurrentProcess()) window = process.MainWindowHandle;
            }
            return window != IntPtr.Zero && IsIconic(window);
        }

        public void Restore()
        {
            if (!previous.HasValue) return;
            try
            {
                if (player.Get() != null && (!confirmed || Read() == 0f)) Write(previous.Value);
                restoredAt = Clock.Now + 0.4;
            }
            catch (Exception e) { Log.Warn("游戏音量恢复失败：" + e.Message); }
            finally { previous = null; attempts = 0; confirmed = false; }
        }
    }
}
