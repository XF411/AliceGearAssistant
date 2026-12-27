using System;
using System.Collections;
using System.Linq;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>从任何地方（标题、下载、别的页面、一堆弹窗）走到干净的主页。</summary>
    public sealed class EnterTask : DailyTask
    {
        public override string Id => "enter";
        public override string Name => "进主页";
        public override string Desc => "从启动走到主页，关掉弹窗。有条款、维护、强制更新会停下等你";
        public override int Order => 10;
        public override bool StartsAtHome => false;
        public override bool StopsRoundOnFailure => true;
        /// <summary>首次下载资源可能很久。</summary>
        public override float TimeoutSeconds => 1800;
        public override ApiGroup[] Needs => new[] { Pregame.Api, Home.Api };

        public override IEnumerator Run(TaskContext ctx)
        {
            var already = Home.Ready && !Home.Stale;
            yield return Home.Go(ctx);
            ctx.Round.ScoutAtHome = ScoutBalance.Read();
            ctx.Finish(Outcome.Done, already ? "本来就在主页" : "已进入主页");
        }
    }
}
