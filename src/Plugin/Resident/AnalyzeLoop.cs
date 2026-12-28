using System;
using System.Collections;

namespace AliceGearAssistant
{
    /// <summary>
    /// 循环解析：有空槽、有贝壳，又没人在用游戏时，才开窗放一批，放完关窗。等的时候只看账号数据，不占界面。
    /// 不直接碰游戏，和游戏有关的都从外面传进来，方便离线测试。每帧调用一次 Tick。
    /// </summary>
    public sealed class AnalyzeLoop : ResidentSwitch
    {
        /// <summary>这个功能为什么用不了（游戏更新后对不上），能用就返回 null。</summary>
        public Func<string> Unavailable = () => null;
        public Func<bool> LoggedIn = () => true;
        public Func<ShellStock> Look = () => new ShellStock();
        /// <summary>现在为什么不能动手（不在主页、有窗口、有引导），能动手就返回 null。会扫场景，所以别的条件都满足了才问。参数：解析窗是不是上次没做完留下的。</summary>
        public Func<bool, string> NotNow = _ => null;
        /// <summary>处理一批。两个开关依次表示上次可能留着解析窗、只收窗不再放入。</summary>
        public Func<TaskContext, bool, bool, IEnumerator> Work;
        public Func<TaskEnd> Trouble = () => null;
        public Func<long?> ReadGem = () => null;
        public Action Cleanup = () => { };

        /// <summary>隔多久看一次；一批最多做多久；玩家插手以后隔多久再来；开了窗却没得放，或者维护中，隔多久再试；读不到槽时隔多久开窗看一次。</summary>
        public const double LookSeconds = 2, WorkSeconds = 300, YieldSeconds = 60, RetrySeconds = 600, BlindSeconds = 1800;

        static readonly DailyTask task = new AnalyzeTask();

        Flow flow;
        TaskContext ctx;
        GemGuard guard;
        double nextLook, deadline, resumeAt, blindUntil;
        ResidentState resumeState;
        string resumeWhy;
        /// <summary>上次做到一半让开了，解析窗可能还开着，而且之后玩家没有碰过。</summary>
        bool leftOpen;
        /// <summary>出过问题，等玩家关掉再打开，不自己反复试。</summary>
        bool stuck;

        protected override void Turned()
        {
            stuck = false;
            resumeAt = nextLook = blindUntil = 0;
            // 正放着就放完这一批再停，不把窗口丢在那里
            if (flow == null) base.Turned();
        }

        /// <param name="playing">玩家正在操作（窗口有焦点，而且刚有过输入）。</param>
        /// <param name="pressed">这一帧玩家按了鼠标或键盘。</param>
        public void Tick(double now, bool dailyBusy, bool playing, bool pressed)
        {
            if (flow != null) { Step(now, dailyBusy, pressed); return; }
            // 让开以后玩家又按过，那扇窗就算他的：里面可能有他挑好的贝壳，不能替他关
            if (pressed) leftOpen = false;
            if (!On || stuck || now < nextLook) return;
            nextLook = now + LookSeconds;
            try { Consider(now, dailyBusy, playing); }
            catch (Exception e) { Stick(e is TaskEnd ? e.Message : "程序出错：" + e.Message); }
        }

        void Consider(double now, bool dailyBusy, bool playing)
        {
            var why = Unavailable();
            if (why != null) { Stick(why); return; }
            if (dailyBusy) { Say(ResidentState.Paused, "日常正在跑，先让开"); return; }
            var trouble = Trouble();
            if (trouble != null) { Say(ResidentState.Blocked, trouble.Message); return; }
            if (!LoggedIn()) { leftOpen = false; Say(ResidentState.Waiting, "进游戏后自动开始"); return; }
            if (now < resumeAt) { Say(resumeState, resumeWhy); return; }
            var stock = Look();
            var closeOnly = stock.Shells == 0 || stock.Empty == 0 || stock.Empty == null && now < blindUntil;
            if (!leftOpen && stock.Shells == 0) { Say(ResidentState.Waiting, "没有贝壳，有了会接着放"); return; }
            if (!leftOpen && stock.Empty == 0) { Say(ResidentState.Waiting, $"还有 {stock.Shells} 个贝壳，约 {ShellStock.Left(stock.Wait)}后有空槽"); return; }
            if (!leftOpen && closeOnly) { Say(ResidentState.Waiting, "过一阵再开窗看有没有空槽"); return; }
            if (playing) { Say(ResidentState.Paused, "你在操作，停手 10 秒后继续"); return; }
            why = NotNow(leftOpen);
            if (why != null) { Say(ResidentState.Waiting, why); return; }

            ctx = new TaskContext(task, new Round(), null, "循环解析");
            guard = new GemGuard();
            deadline = now + WorkSeconds;
            flow = new Flow(Work(ctx, leftOpen, closeOnly));
            leftOpen = true;
            Say(ResidentState.Working, closeOnly ? "收起解析窗" : "放贝壳");
        }

        void Step(double now, bool dailyBusy, bool pressed)
        {
            if (dailyBusy) { Drop(); Finish(ResidentState.Paused, "日常正在跑，先让开"); return; }
            if (pressed)
            {
                Drop();
                Later(now + YieldSeconds, ResidentState.Paused, "你刚在操作，先让开，一分钟后再继续");
                return;
            }
            try
            {
                string gem;
                try { gem = guard.Check(ReadGem()); }
                catch (Exception e) { gem = "读不到付费货币余额，没法保证安全，已停止：" + e.Message; }
                if (gem != null) { Stick(gem); return; }
                var trouble = Trouble();
                if (trouble != null) { Drop(); Finish(ResidentState.Blocked, trouble.Message); return; }
                if (now > deadline) throw TaskEnd.Failed($"5 分钟还没放完，停在「{ctx.CurrentStep}」");
                flow.Tick(now);
                if (!flow.Done) { Say(ResidentState.Working, ctx.CurrentStep); return; }
                Drop();
                leftOpen = false;
                // 看完一遍才算，中途让开的不算
                blindUntil = now + BlindSeconds;
                Log.Info("[循环解析] " + ctx.Detail);
                if (ctx.Outcome == Outcome.Done) Finish(ResidentState.Waiting, ctx.Detail);
                else Later(now + RetrySeconds, ResidentState.Waiting, ctx.Detail + "，十分钟后再看");
            }
            catch (TaskEnd e) when (e.Outcome == Outcome.Locked || e.Outcome == Outcome.Maintenance)
            {
                Drop();
                leftOpen = false;
                Later(now + RetrySeconds, ResidentState.Waiting, e.Message);
            }
            catch (TaskEnd e) { Stick(e.Message); }
            catch (Exception e) { Log.Error(e.ToString()); Stick($"程序出错，停在「{ctx.CurrentStep}」：{e.Message}"); }
        }

        void Drop()
        {
            flow?.Dispose();
            flow = null;
            Cleanup();
        }

        void Later(double when, ResidentState state, string why)
        {
            resumeAt = when;
            resumeState = state;
            resumeWhy = why;
            Finish(state, why);
        }

        /// <summary>要人处理。不自己重试，免得同一个问题一直刷。</summary>
        void Stick(string why)
        {
            if (flow != null) Drop();
            stuck = true;
            Log.Warn("[循环解析] 停下了：" + why);
            Finish(ResidentState.Blocked, why + "。处理好以后，把循环解析关掉再打开");
        }

        /// <summary>做的途中可能已经被关掉了，那就停在关着。</summary>
        void Finish(ResidentState state, string detail)
        {
            if (On) Say(state, detail); else base.Turned();
        }
    }
}
