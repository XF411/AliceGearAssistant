using System;
using System.Collections;
using UnityEngine;

namespace AliceGearAssistant.Tests
{
    /// <summary>实际的任务调度、指针与按键时序。时间、房间、玩家输入来自夹具。</summary>
    static class GestureTests
    {
        static int frame = 10000;
        static readonly Vector2 point = new Vector2(3, 5);

        static void Advance()
        {
            frame++;
            Clock.Advance(0.02);
        }

        public static void Run(Action<string, bool> check)
        {
            var was = VirtualPointer.Frame;
            VirtualPointer.Frame = () => frame;
            try
            {
                var dayEnd = new DateTimeOffset(2026, 12, 27, 23, 59, 59, TimeSpan.FromHours(9));
                var daily = dayEnd.AddHours(-9);
                foreach (var left in new[] { 0, 2 })
                {
                    var blocked = false;
                    try { MultiPlan.AlreadyDone(left, !DailyWindow.SameDay(dayEnd, dayEnd.AddSeconds(1))); }
                    catch (TaskEnd e) { blocked = e.Outcome == Outcome.Blocked && e.Message.Contains("零点"); }
                    check("联机初读后关窗跨零点，不沿用昨天还差 " + left + " 的结果", blocked);
                    check("下午三点不换每日任务，剩 " + left, MultiPlan.AlreadyDone(left,
                        !DailyWindow.SameDay(daily, daily.AddSeconds(1))) == (left == 0));
                }
                foreach (var when in new[] { 1, 2, 3, 4, 5 })
                    Ready(check, "停止", when);
                foreach (var change in new[] { "成员", "房主", "公开", "好友", "不限ID", "跨日", "跨15点", "正常" })
                    Ready(check, change, 3);

                foreach (var change in new[] { "暂停", "失败", "接手", "停止" })
                    foreach (var after in new[] { 1, 3, 4, 8, 16, 28 })
                        Drag(check, change, after);
                Drag(check, "正常", 16);
            }
            finally { VirtualPointer.Off(); frame += 10; VirtualPointer.Frame = was; }
        }

        static void Ready(Action<string, bool> check, string change, int after)
        {
            var before = new DateTimeOffset(2026, 12, 27, change == "跨15点" ? 14 : 23, 59, 59, TimeSpan.FromHours(9));
            var now = before;
            int entry = 2, members = 1, ready = 0, undo = 0, moved = 0, down = 0, up = 0;
            bool random = false, friends = false, owner = true;
            bool Validate()
            {
                if (!DailyWindow.Same(before, now) || !PrivateMultiTask.Safe(entry, random, friends, owner, members))
                    throw TaskEnd.Blocked("房间或开放时间已变化");
                return true;
            }
            IEnumerator Start(TaskContext ctx)
            {
                Validate();
                ctx.Undo = () => PointerGesture.PressAt(new Vector2(8, 9), 0.06f, () => true, () => undo++, () => { });
                moved = frame;
                yield return PointerGesture.PressAt(point, 0.06f, Validate, () => ready++, () => { });
                Runner.ThrowIfStopping();
                ctx.Finish(Outcome.Done, "完成");
            }
            var runner = new Runner(new[] { new Fake("ready", Start) }) { Cleanup = VirtualPointer.Off };
            runner.Start(new[] { "ready" }, null);
            for (int i = 0; i < 60; i++)
            {
                Advance();
                if (moved > 0 && frame == moved + after)
                {
                    if (change == "停止") runner.Stop();
                    if (change == "成员") members++;
                    if (change == "房主") owner = false;
                    if (change == "公开") random = true;
                    if (change == "好友") friends = true;
                    if (change == "不限ID") entry = 1;
                    if (change.StartsWith("跨")) now = now.AddSeconds(1);
                }
                runner.Tick(Clock.Now);
                if (VirtualPointer.PressedThisFrame) down++;
                if (VirtualPointer.ReleasedThisFrame) up++;
            }
            var expect = change == "正常" ? Outcome.Done : change == "停止" ? Outcome.Skipped : Outcome.Blocked;
            bool shouldStart = change == "正常" || after > 3;
            string name = $"准备：移动后第 {after} 帧{change}";
            check(name + "，准备与收尾次数", !runner.Busy && runner.Round.Results[0].Outcome == expect
                && ready == (shouldStart ? 1 : 0) && undo == (change == "正常" ? 0 : 1));
            check(name + "，每次按下都对应一次松开", down == ready + undo && up == down && !VirtualPointer.Active && !VirtualPointer.Held);
        }

        static void Drag(Action<string, bool> check, string change, int after)
        {
            int moved = 0, down = 0, up = 0, lastUp = 0;
            bool clear = true;
            IEnumerator Start(TaskContext ctx)
            {
                moved = frame;
                yield return PointerGesture.Drag(point, new Vector2(30, 50), 0.15f, 0.55f, () => true, () => clear, () => { });
                Runner.ThrowIfStopping();
                ctx.Finish(Outcome.Done, "完成");
            }
            var runner = new Runner(new[] { new Fake("drag", Start) }) { Cleanup = VirtualPointer.Off };
            var field = new BattleField { Fight = new object() };
            if (change == "接手")
            {
                // 真正接手经过 BattleAssist.Give → Drop → Flow.Dispose，不只模拟关掉指针。
                field.Assist.Cleanup = VirtualPointer.Off;
                field.Assist.Turns = _ =>
                {
                    moved = frame;
                    return PointerGesture.Drag(point, new Vector2(30, 50), 0.15f, 0.55f, () => true, () => true, () => { });
                };
                field.Assist.Turn(true);
            }
            else runner.Start(new[] { "drag" }, null);
            for (int i = 0; i < 65; i++)
            {
                Advance();
                if (moved > 0 && frame == moved + after)
                {
                    if (change == "停止") runner.Stop();
                    else if (change == "接手") field.Click = true;
                    else if (change != "正常") clear = false;
                }
                if (change == "接手") field.Run(0.02);
                else runner.Tick(Clock.Now);
                if (VirtualPointer.PressedThisFrame) down++;
                if (VirtualPointer.ReleasedThisFrame) { up++; lastUp = frame; }
            }
            var expect = after > 3 || change == "正常" ? 1 : 0;
            if (change == "接手") check("横移：玩家接手后不再发起新的按键 " + after, field.State == "Paused" && field.Assist.Detail.Contains("交给你"));
            var label = $"横移：第 {after} 帧{change}，按下 {down} 松开 {up}，松开帧 " + (up == 0 ? "无" : (lastUp - moved).ToString());
            Console.WriteLine(label);
            check(label,
                !runner.Busy && down == expect && down == up && !VirtualPointer.Active && !VirtualPointer.Held
                && (change == "正常" ? lastUp - moved == 42 : up == 0 || lastUp - moved - after <= 15));
        }
    }
}
