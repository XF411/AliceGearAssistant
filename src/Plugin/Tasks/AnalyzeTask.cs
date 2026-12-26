using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 把贝壳放进空着的解析槽。奖励立刻就给，之后槽要充电。
    /// 不点全部出售、立即充电和预约。结果窗里点物品会标成出售，所以只点关闭。
    /// </summary>
    public sealed class AnalyzeTask : DailyTask
    {
        static readonly ApiGroup api = new ApiGroup("解析窗");
        static readonly GameType Window = api.Type("Pages.Frame.HomeTop.AnalyzeWin.AnalyzeReserveWindow");
        static readonly GameMember slots = Window.Member("dealer_");
        static readonly GameMember shells = Window.Member("elemInfos_");
        static readonly GameMember chosen = Window.Member("elemInfo_");
        static readonly GameMember list = Window.Member("itemHolder_");
        static readonly GameMember submit = Window.Member("submit_");
        static readonly GameMember running = Window.Member("apiHandle_");
        static readonly GameMember close = Window.Member("close_");
        static readonly GameMethod slotEmpty = api.Type("Pages.Frame.HomeTop.AnalyzeWin.DealerInfo").Method("isEmpty");
        static readonly GameMember rarity = api.Type("Pages.Frame.HomeTop.AnalyzeWin.ScrollHolder.ElemInfo").Member("rarity");
        static readonly GameMember shellId = api.Type("Pages.Frame.HomeTop.AnalyzeWin.ScrollHolder.ElemInfo").Member("CatId");
        static readonly GameType ResultWindow = api.Type("Pages.Frame.HomeTop.AnalyzeWin.ResultWindow.MultiBody");
        static readonly GameType ShellTable = api.Type("Analyze_CubeTableAccessor");
        static readonly GameMember shellTable = ShellTable.Table();
        static readonly GameMethod minutes = ShellTable.Method("getAnalyzeMinute", typeof(uint));

        public override string Id => "analyze";
        public override string Name => "解析贝壳";
        public override string Desc => "同星优先，放满空槽，不用电池";
        public override int Order => 70;
        public override ApiGroup[] Needs => new[] { api, ScrollList.Api };

        public override IEnumerator Run(TaskContext ctx) => Process(ctx, false);

        internal static IEnumerator Process(TaskContext ctx, bool loop)
        {
            if (!GameState.Flag("analyze_unlock")) throw TaskEnd.Locked("解析还没解锁，要继续推主线");
            if (!GameState.Flag("analyze_welcome")) throw TaskEnd.Locked("解析的新手引导还没走完，手上有贝壳后回主页会出现");
            if (!GameState.IsOpen("Analyze")) throw TaskEnd.Maintenance("解析维护中");

            ctx.Step("打开解析窗");
            yield return Ui.Click("打开解析窗", () => Home.Menu("tm_analyze"), () => Windows.All().Any(w => Window.Is(w.Body)));
            // 以前预约过的结果会先弹出来
            yield return Windows.CloseUntil(Window);
            yield return Ui.Wait("解析槽状态", () => Ui.Enabled(close.Get<Component>(Body)));

            // 一轮里后面还会再解析一次的话，先放充电快的，回来时槽已经空了；最后一次放充电久的
            var later = !loop && ctx.Round.Results.Any(r => r.Task == "analyze");
            var done = 0;
            var start = Clock.Now;
            while (Shells.Count > 0)
            {
                Runner.ThrowIfStopping();
                if (Empty == 0)
                {
                    if (!loop || Clock.Now - start >= 7200) break;
                    ctx.Step($"已解析 {done} 个，等待空槽 {(int)(Clock.Now - start) / 60}/120 分钟，还剩 {Shells.Count} 个");
                    yield return 2f;
                    continue;
                }
                if (Chosen != 0) throw TaskEnd.Blocked("发现已有选中的贝壳，未提交解析");
                var beforeCount = Shells.Count;
                var count = Math.Min(Empty, Shells.Count);
                var picks = Pick(Shells, s => minutes.Call<float>(shellTable.Get(), shellId.Get<uint>(s)), count, later, s => rarity.Get<byte>(s));
                ctx.Step($"解析 {count} 个贝壳，星级 " + string.Join("/", picks.Select(x => rarity.Get<byte>(x))));
                foreach (var shell in picks)
                {
                    var before = Chosen;
                    yield return ScrollList.Tap("选贝壳", () => list.Get<Component>(Body), s => s == shell, () => Chosen > before);
                }
                if (Chosen != count) throw TaskEnd.Failed($"要放 {count} 个贝壳，实际放了 {Chosen} 个");
                yield return Ui.Click("开始解析", () => submit.Get<Component>(Body), () => running.Get(Body) != null, once: true);
                yield return Ui.Wait("解析结果", () => Windows.Has(ResultWindow), 60);
                yield return Windows.CloseUntil(Window);
                yield return Ui.Wait("贝壳数量更新", () => Shells.Count == beforeCount - count, 30);
                done += count;
            }
            int left = Shells.Count, empty = Empty, all = slots.Get<Array>(Body).Length;
            yield return Windows.CloseAll();

            if (loop && left > 0) throw TaskEnd.Blocked($"已等到两小时上限，解析了 {done} 个，还剩 {left} 个，未加速");
            var note = $"还有 {left} 个贝壳，{all - empty} 个槽在充电";
            if (done > 0) ctx.Finish(Outcome.Done, $"解析了 {done} 个；" + note);
            else ctx.Finish(Outcome.Nothing, left == 0 ? "没有贝壳" : "没有空槽；" + note);
        }

        static Component Body => Windows.Body(Window) ?? throw TaskEnd.Failed("解析窗不见了");
        static int Empty => slots.Get<Array>(Body).Cast<object>().Count(s => slotEmpty.Call<bool>(s));
        static List<object> Shells => shells.Get<IEnumerable>(Body).Cast<object>().ToList();
        static int Chosen => chosen.Get<IEnumerable>(Body).Cast<object>().Count(s => s != null);

        /// <summary>按充电时间挑 count 个：longest 为真挑久的，否则挑快的。</summary>
        public static List<object> Pick(IEnumerable<object> shells, Func<object, float> minutes, int count, bool longest, Func<object, int> stars = null)
        {
            var ordered = shells.OrderBy(s => longest ? -minutes(s) : minutes(s)).ToList();
            if (stars == null || count < 2) return ordered.Take(count).ToList();
            // 同星能凑齐时优先成组。没有整组时，仍按充电时间补满剩余空位。
            var group = ordered.GroupBy(stars).FirstOrDefault(g => g.Count() >= count);
            return (group == null ? ordered.AsEnumerable() : group).Take(count).ToList();
        }
    }
}
