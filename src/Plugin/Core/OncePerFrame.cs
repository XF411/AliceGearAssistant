using System;
using System.Collections.Generic;

namespace AliceGearAssistant
{
    /// <summary>同一帧里同一个键只算一次，换帧就作废。我们的代码在一帧里连着跑完，中间游戏没有机会改东西，所以结果和重算一样。</summary>
    public sealed class OncePerFrame<TKey, TValue>
    {
        readonly Func<int> frame;
        readonly Func<TKey, TValue> load;
        readonly Dictionary<TKey, TValue> kept = new Dictionary<TKey, TValue>();
        int at = -1;

        public OncePerFrame(Func<int> frame, Func<TKey, TValue> load) { this.frame = frame; this.load = load; }

        /// <summary>真正算了几次。</summary>
        public int Loads { get; private set; }

        public TValue Get(TKey key)
        {
            var now = frame();
            if (now != at) { at = now; kept.Clear(); }
            if (kept.TryGetValue(key, out var value)) return value;
            Loads++;
            return kept[key] = load(key);
        }
    }
}
