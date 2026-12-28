using System;

namespace AliceGearAssistant
{
    /// <summary>请求和真正退出之间还会过几帧。两次都要确认安全，失效的请求不能延后生效。</summary>
    public sealed class QuitGate
    {
        readonly Func<bool> busy, ready, battle, returnToTitle;
        readonly Func<string> page;
        double due = double.MaxValue;

        public QuitGate(Func<bool> busy, Func<bool> ready, Func<bool> battle, Func<string> page, Func<bool> returnToTitle = null)
        {
            this.busy = busy;
            this.ready = ready;
            this.battle = battle;
            this.page = page;
            this.returnToTitle = returnToTitle;
        }

        string Reason()
        {
            try
            {
                if (busy()) return "任务还在跑，先停止再退出";
                if (ready())
                {
                    // 仅日常已被迫重启且游戏明确只能回标题时，允许退出失效的战局。
                    if (returnToTitle?.Invoke() == true) return null;
                    if (battle()) return "正在战斗中，没有关闭游戏";
                    if (page().Contains(".BattleRoom.")) return "还在联机房间里，没有关闭游戏";
                    return null;
                }
            }
            catch (Exception e) { Log.Warn("检查退出条件：" + e.Message); }
            return "无法确认当前是否在战斗中，没有关闭游戏";
        }

        public void Request(double now)
        {
            due = double.MaxValue;
            if (Reason() is string why) throw new HttpError(409, why);
            due = now + 0.5;
        }

        public bool Tick(double now)
        {
            if (now < due) return false;
            due = double.MaxValue;
            if (Reason() is string why) { Log.Warn(why); return false; }
            return true;
        }
    }
}
