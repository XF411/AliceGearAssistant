using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;

namespace AliceGearAssistant
{
    /// <summary>只暂存当前游戏的混音总线音量。结束或还原后，保留游戏自身作出的新调整。</summary>
    public sealed class MinimizedSound
    {
        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr window);

        // 游戏使用 CRI ADX。直接读写当前混音总线，不写玩家偏好，也不接触 Windows 系统音量。
        static readonly ApiGroup api = new ApiGroup("最小化静音");
        static readonly GameMember player = api.Type("Sound.Player").Member("coreInstance_g");
        MethodInfo read, write;
        double next;
        float? previous;
        bool failed, confirmed;
        int attempts;
        double restoredAt;

        float Read()
        {
            var args = new object[] { "MasterOut", 0f };
            read.Invoke(null, args);
            return (float)args[1];
        }

        void Write(float value) => write.Invoke(null, new object[] { "MasterOut", value });

        public void Tick(bool enabled)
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
            if (!enabled || failed) { Restore(); return; }
            if (Clock.Now < next) return;
            next = Clock.Now + 0.5;
            try
            {
                if (!api.Ok) throw new InvalidOperationException(api.Missing);
                if (player.Get() == null) return;
                using (var process = Process.GetCurrentProcess())
                {
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero || !IsIconic(window)) { Restore(); return; }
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
                    return;
                }
                if (++attempts > 8) throw new InvalidOperationException("游戏混音总线未静音");
                previous = current;
                Write(0f);
            }
            catch (Exception e)
            {
                failed = true;
                Restore();
                Log.Warn("最小化静音未生效：" + e.Message);
            }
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
