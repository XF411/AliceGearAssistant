using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant.Tests
{
    /// <summary>真实按键与收尾流程，模拟创建私房后等待服务器的两种帧顺序。</summary>
    static class RoomStopTests
    {
        static int frame = 500000;

        public static void Run(Action<string, bool> check)
        {
            var previous = VirtualPointer.Frame;
            VirtualPointer.Frame = () => frame;
            try
            {
                foreach (var before in new[] { true, false })
                    for (var at = 1; at <= 45; at++)
                        check($"建房第 {at} 帧停止，插件在界面{(before ? "前" : "后")}，不留房间且松手", StopAt(at, before));
            }
            finally { VirtualPointer.Off(); frame += 10; VirtualPointer.Frame = previous; }
        }

        static bool StopAt(int at, bool before)
        {
            frame += 100;
            bool config = true, loading = false, room = false, down = false;
            int opened = 0, presses = 0, releases = 0, closed = 0;

            IEnumerator Start(TaskContext ctx)
            {
                ctx.Undo = Undo;
                var pressed = false;
                yield return PointerGesture.PressAt(new Vector2(3, 5), 0.06f, () => true, () => pressed = true, () => { });
                if (pressed) while (config) yield return 0.1f;
                while (!room) { Runner.ThrowIfStopping(); yield return 0.1f; }
                Runner.ThrowIfStopping();
                yield return 1f;
                Runner.ThrowIfStopping();
                ctx.Finish(Outcome.Done, "准备出击");
            }
            IEnumerator Undo()
            {
                string reason = null;
                yield return PrivateMultiTask.Settle(() => false, () => loading, why => reason = why);
                if (reason != null || !room) yield break;
                room = false;
                closed++;
            }
            void UpdateRoom()
            {
                if (VirtualPointer.PressedThisFrame) { down = true; presses++; }
                if (VirtualPointer.ReleasedThisFrame && down)
                {
                    releases++;
                    down = false;
                    if (config) { config = false; loading = true; opened = frame; }
                }
                if (loading && frame == opened + 40) { loading = false; room = true; }
            }
            var runner = new Runner(new[] { new Fake("room", Start) }) { Cleanup = VirtualPointer.Off };
            runner.Start(new[] { "room" }, null);
            for (var i = 1; i <= 400; i++)
            {
                frame++;
                Clock.Advance(1 / 60.0);
                if (!before) UpdateRoom();
                if (i == at) runner.Stop();
                runner.Tick(Clock.Now);
                if (before) UpdateRoom();
            }
            return !runner.Busy && runner.Round.Interrupted && runner.Round.Results.Single().Outcome == Outcome.Skipped
                && !loading && !room && !down && !VirtualPointer.Held && presses == releases && closed == presses
                && (at <= 4 ? presses == 0 : at > 6 ? presses == 1 : presses <= 1);
        }
    }
}
