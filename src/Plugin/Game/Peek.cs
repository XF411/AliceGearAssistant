using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
    /// <summary>不在自检清单里的临时取值，按对象的实际类型找字段；没有就给默认值。</summary>
    public static class Peek
    {
        static readonly Dictionary<string, MemberInfo> cache = new Dictionary<string, MemberInfo>();

        public static T Get<T>(object target, string name)
        {
            if (GameMember.Dead(target)) return default;
            var key = target.GetType().FullName + "/" + name;
            if (!cache.TryGetValue(key, out var m)) cache[key] = m = GameType.FindMember(target.GetType(), name);
            var value = m is FieldInfo f ? f.GetValue(target) : (m as PropertyInfo)?.GetValue(target, null);
            return value is T t ? t : default;
        }
    }
}
