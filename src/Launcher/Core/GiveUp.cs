using System;

namespace AliceGearAssistant.Launcher
{
    /// <summary>整轮没法继续。</summary>
    sealed class GiveUp : Exception
    {
        /// <summary>0 表示由各任务的结果决定。</summary>
        public readonly int Code;
        public GiveUp(int code, string why) : base(why) => Code = code;
    }
}
