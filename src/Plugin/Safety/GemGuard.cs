using System;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>付费货币只许不变或变多。没登录时读不到余额，重新登录后从新余额算起。</summary>
    public sealed class GemGuard
    {
        long? last;

        /// <summary>正常返回 null，变少了返回说明。</summary>
        public string Check(long? gem)
        {
            var before = last;
            last = gem;
            return before.HasValue && gem.HasValue && gem < before
                ? $"付费货币（カラット）从 {before} 减到 {gem}，请检查"
                : null;
        }
    }
}
