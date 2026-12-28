using System;
using System.Collections;
using System.Diagnostics;

namespace AliceGearAssistant
{
    /// <summary>
    /// 战斗辅助：开着时，玩家自己选的单人战斗一开始就帮着打。点一下鼠标，这一场就交给玩家，下一场照常。
    /// 不选关、不点结算、不重试、不续关。不直接碰游戏，方便离线测试。每帧调用一次 Tick。
    /// </summary>
    public sealed class BattleAssist : ResidentSwitch
    {
        public Func<string> Unavailable = () => null;
        /// <summary>正在进行的战斗，没有就是 null。同一场要一直是同一个对象。每帧都问，不能扫场景。</summary>
        public Func<object> Battle = () => null;
        /// <summary>这一场是不是能帮的单人战斗。能操作以后才问，一场只问一次。</summary>
        public Func<bool> Supported = () => true;
        public Func<bool> CanAct = () => true;
        /// <summary>弹着失败窗、教学窗、暂停菜单，要停手。</summary>
        public Func<bool> Held = () => false;
        /// <summary>只有玩家能在失败窗里自行决定是否续关。普通暂停和演出仍沿用原余额。</summary>
        public Func<bool> FailedWindow = () => false;
        /// <summary>出手一轮，参数是第几轮。</summary>
        public Func<int, IEnumerator> Turns;
        public Func<TaskEnd> Trouble = () => null;
        public Func<long?> ReadGem = () => null;
        public Action Cleanup = () => { };
        /// <summary>到现在一共做了多少次全场景查找。</summary>
        public Func<int> Scans = () => 0;

        /// <summary>每隔多久看一次状态。弹了窗口最多晚这么久停手；按下前另外还会再核对一遍。</summary>
        public const double LookSeconds = 0.2;
        /// <summary>一场最多帮多久。</summary>
        public const double FightSeconds = 1800;
        const double NoticeSeconds = 3;

        readonly Stopwatch watch = new Stopwatch();
        object fight;
        Flow flow;
        GemGuard guard;
        bool? supported;
        bool acting, started, given;
        /// <summary>付费货币出过问题，等玩家看过、关掉再打开，下一场也不自己接着打。</summary>
        bool stuck;
        int turn, frames, scansBefore;
        double nextLook, since, noticeUntil, spent, worst;
        string notice;

        /// <summary>左上角现在要显示的字，不用显示就是 null。</summary>
        public string Hint(double now)
        {
            if (now < noticeUntil) return notice;
            if (!On || fight == null || !(started || given || stuck)) return null;
            return "战斗辅助：" + Detail;
        }

        /// <summary>Ctrl+F8 和界面里的开关是同一个，只有快捷键要在画面上说一声。</summary>
        public void Toggle(double now)
        {
            Turn(!On);
            // 用不了的原因后半截是缺了哪些接口，画面上只写前半截，全文在启动器里
            Notice(now, !On ? "战斗辅助已关闭" : State == ResidentState.Blocked ? "战斗辅助用不了：" + Detail.Split('：')[0] : "战斗辅助已打开，进入单人战斗自动开始");
        }

        protected override void Turned()
        {
            Leave();
            stuck = false;
            base.Turned();
            if (On && Unavailable() is string why) Say(ResidentState.Blocked, why);
        }

        void Notice(double now, string text) { notice = text; noticeUntil = now + NoticeSeconds; }

        /// <param name="clicked">这一帧玩家真的点了鼠标。</param>
        public void Tick(double now, bool dailyBusy, bool toggled, bool clicked)
        {
            if (toggled) Toggle(now);
            if (!On || Unavailable() != null) return;
            watch.Restart();
            try { Step(now, dailyBusy, clicked); }
            catch (Exception e) { Fail(e); }
            // Give 和 Leave 已结算本场，不能把退出的这一帧记进下一场。
            if (!acting) return;
            var cost = watch.Elapsed.TotalMilliseconds;
            frames++;
            spent += cost;
            worst = Math.Max(worst, cost);
        }

        void Step(double now, bool dailyBusy, bool clicked)
        {
            if (dailyBusy)
            {
                // 同一帧既收到接手又开始日常时，也先尊重玩家。交出指针后不再碰日常的指针。
                if (acting && clicked) { Give(ResidentState.Paused, "这一场交给你，下一场继续"); return; }
                if (acting) Drop();
                guard = null;
                nextLook = 0;
                if (!stuck && !given) Say(ResidentState.Paused, "日常正在跑，先让开");
                return;
            }
            var battle = Battle();
            if (!ReferenceEquals(battle, fight)) { Leave(); fight = battle; }
            if (stuck) return;
            if (fight == null) { Say(ResidentState.Waiting, "进入单人战斗后自动开始"); return; }
            if (given) return;
            if (clicked && acting) { Give(ResidentState.Paused, "这一场交给你，下一场继续"); return; }
            if (now >= nextLook)
            {
                nextLook = now + LookSeconds;
                acting = Look(now);
                if (!acting) Drop();
            }
            if (!acting) return;
            if (flow == null || flow.Done) flow = new Flow(Turns(++turn));
            flow.Tick(now);
        }

        bool Look(double now)
        {
            var trouble = Trouble();
            if (trouble != null) { Say(ResidentState.Blocked, trouble.Message); return false; }
            // 失败窗里玩家可能自己花付费货币续关，那不算我们花的，恢复动手时重新记余额
            if (Held())
            {
                if (FailedWindow()) guard = null;
                Say(ResidentState.Waiting, "有窗口开着，先停手");
                return false;
            }
            if (!CanAct()) { Say(ResidentState.Waiting, "等演出结束"); return false; }
            supported = supported ?? Supported();
            if (supported == false) { Say(ResidentState.Waiting, "联机和指挥官模式不用辅助"); return false; }
            guard = guard ?? new GemGuard();
            string gem;
            try { gem = guard.Check(ReadGem()); }
            catch (Exception e) { gem = "读不到付费货币余额，没法保证安全：" + e.Message; }
            if (gem != null) { stuck = true; throw TaskEnd.Blocked(gem + "。处理好以后，把战斗辅助关掉再打开"); }
            if (!started)
            {
                started = true;
                since = now;
                scansBefore = Scans();
                Log.Info("[战斗辅助] 开始");
            }
            if (now - since > FightSeconds) throw TaskEnd.Failed("打了 30 分钟还没完");
            Say(ResidentState.Working, "正在打，点鼠标接手");
            return true;
        }

        /// <summary>这一场不再动手，下一场照常。</summary>
        void Give(ResidentState state, string why)
        {
            Drop();
            given = true;
            Say(state, why);
            Report(state == ResidentState.Blocked ? "停手" : why);
        }

        /// <summary>出了问题，写明原因停手。同一个问题只记一次日志：连战斗都读不到时，每帧都会走到这里。</summary>
        void Fail(Exception e)
        {
            var why = "停手了，" + (e is TaskEnd ? "" : "程序出错：") + e.Message;
            if (!given || Detail != why)
            {
                Log.Warn("[战斗辅助] " + why);
                if (!(e is TaskEnd)) Log.Error(e.ToString());
            }
            Give(ResidentState.Blocked, why);
        }

        void Drop()
        {
            acting = false;
            flow?.Dispose();
            flow = null;
            Cleanup();
        }

        /// <summary>这一场结束了，或者不归我们管了。</summary>
        void Leave()
        {
            if (fight == null && !given) return;
            Drop();
            Report("结束");
            fight = null;
            supported = null;
            guard = null;
            started = given = false;
            turn = 0;
            nextLook = 0;
        }

        /// <summary>用来在真游戏里前后对比卡不卡。</summary>
        void Report(string why)
        {
            if (frames > 0) Log.Info($"[战斗辅助] {why}。平均每帧 {spent / frames:0.00} 毫秒，最多 {worst:0.0} 毫秒，全场景查找 {Scans() - scansBefore} 次");
            frames = 0;
            spent = worst = 0;
        }

        /// <summary>主线、活动、调查这些单人战斗。联机和指挥官模式不行。</summary>
        public static bool Allowed(int kind, bool multiplayer, bool commander) =>
            !multiplayer && !commander && (kind == 110 || kind == 120 || kind == 140 || kind == 150 || kind == 160 || kind == 180);
    }
}
