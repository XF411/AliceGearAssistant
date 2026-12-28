using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant.Tests
{
    sealed class AnalysisDesk
    {
        public double Now;
        public ShellStock Stock = new ShellStock { Shells = 5, Empty = 2 };
        public long? Gem = 100;
        public TaskEnd Trouble;
        public string NotNow;
        public bool Logged = true, Daily, Playing, Pressed;
        /// <summary>解析窗开着。让开时会留在那里，也可能是玩家自己开的。</summary>
        public bool Window;
        public int Opened, Closed, Cleaned, Asked, Looked;
        public bool LeftOpen;
        public Func<TaskContext, IEnumerator> Body;
        public readonly AnalyzeLoop Loop;

        public AnalysisDesk()
        {
            Body = Place;
            Loop = new AnalyzeLoop
            {
                LoggedIn = () => Logged,
                Look = () => { Looked++; return Stock; },
                NotNow = left => { Asked++; return Window && !left ? "有窗口开着" : NotNow; },
                Work = Open,
                Trouble = () => Trouble,
                ReadGem = () => Gem,
                Cleanup = () => Cleaned++,
            };
        }

        IEnumerator Open(TaskContext ctx, bool left, bool closeOnly)
        {
            if (closeOnly)
            {
                if (left && Window) { Closed++; Window = false; }
                ctx.Finish(Outcome.Done, "收窗");
                yield break;
            }
            Opened++;
            LeftOpen = left;
            Window = true;
            yield return Body(ctx);
            Window = false;
            Closed++;
        }

        public IEnumerator Place(TaskContext ctx)
        {
            ctx.Step("放");
            yield return 5f;
            var n = Math.Min(Stock.Empty ?? 1, Stock.Shells ?? 1);
            Stock = new ShellStock { Shells = Stock.Shells - n, Empty = 0, Wait = 600 };
            ctx.Finish(n > 0 ? Outcome.Done : Outcome.Nothing, "解析了 " + n + " 个");
        }

        public void Run(double seconds)
        {
            for (var end = Now + seconds; Now < end - 0.001;) { Now += 0.1; Loop.Tick(Now, Daily, Playing, Pressed); }
        }

        public void Press()
        {
            Pressed = true;
            Run(0.1);
            Pressed = false;
        }

        public string State => Loop.State.ToString();
    }
}
