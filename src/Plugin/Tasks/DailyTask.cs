using System;
using System.Collections;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>
    /// 一个任务。写一个不带参数构造函数的子类就会自动登记，不用改别处。写法见 docs/writing-tasks.md。
    /// </summary>
    public abstract class DailyTask
    {
        public abstract string Id { get; }
        public abstract string Name { get; }
        public abstract string Desc { get; }

        /// <summary>在任务列表里的先后。实际执行顺序由 POST /run 决定。</summary>
        public virtual int Order => 100;

        public virtual bool DefaultOn => true;

        /// <summary>开始前先回主页并清掉弹窗，这样每个任务都能单独运行。</summary>
        public virtual bool StartsAtHome => true;

        /// <summary>没做成时，这一轮后面的任务也不用跑了。</summary>
        public virtual bool StopsRoundOnFailure => false;

        public virtual float TimeoutSeconds => 300;

        /// <summary>用到的游戏接口。自检发现缺了，这个任务就停用。</summary>
        public virtual ApiGroup[] Needs => new ApiGroup[0];

        /// <summary>执行。结束前要调用 ctx.Finish 报告结果；提前结束就 throw TaskEnd。</summary>
        public abstract IEnumerator Run(TaskContext ctx);
    }
}
