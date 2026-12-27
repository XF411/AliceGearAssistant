using System;
using System.Collections.Generic;
using System.Linq;

namespace AliceGearAssistant
{
    /// <summary>
    /// 三个常驻功能合在一起，给接口用。不占日常的位置，日常在跑时都让开。
    /// Plugin 的私有字段 resident 和这里的 Busy 会被汉化插件按名字读，用来决定要不要藏起自己的窗口，改名要两边一起改。
    /// </summary>
    public sealed class Resident
    {
        readonly Dictionary<string, ResidentSwitch> items;

        /// <summary>默认是三个只记开关的空壳，离线测试和假游戏用。</summary>
        public Resident(ResidentSwitch analyze = null, ResidentSwitch battle = null, ResidentSwitch mute = null) =>
            items = new Dictionary<string, ResidentSwitch>
            {
                ["analyze"] = analyze ?? new ResidentSwitch(), ["battle"] = battle ?? new ResidentSwitch(), ["mute"] = mute ?? new ResidentSwitch(true),
            };

        /// <summary>循环解析或战斗辅助正在点游戏。</summary>
        public bool Busy => items["analyze"].State == ResidentState.Working || items["battle"].State == ResidentState.Working;

        public Dictionary<string, object> ToJson() => items.ToDictionary(i => i.Key, i => (object)i.Value.ToJson());

        /// <summary>只改带了的键，不认识的键不管。有一个值不是布尔就全都不改，抛 ArgumentException。</summary>
        public void Set(Dictionary<string, object> wanted)
        {
            var known = wanted.Where(w => items.ContainsKey(w.Key)).ToList();
            var bad = known.Where(w => !(w.Value is bool)).Select(w => w.Key).ToList();
            if (bad.Count > 0) throw new ArgumentException("开关的值要是 true 或 false：" + string.Join("、", bad));
            foreach (var w in known) items[w.Key].Turn((bool)w.Value);
        }
    }
}
