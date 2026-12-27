using System;

namespace AliceGearAssistant.Launcher
{
    /// <summary>操作没做成，内容可以直接给人看。</summary>
    public sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }
}
