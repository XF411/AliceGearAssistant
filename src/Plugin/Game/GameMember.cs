using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
    public sealed class GameMember
    {
        readonly string name;
        readonly FieldInfo field;
        readonly PropertyInfo property;
        readonly bool isStatic;

        internal GameMember(string name, MemberInfo member)
        {
            this.name = name;
            field = member as FieldInfo;
            property = member as PropertyInfo;
            isStatic = field != null ? field.IsStatic : property != null && property.GetGetMethod(true).IsStatic;
        }

        /// <summary>取值。对象是 null 或已经被销毁时返回 null，不报错。</summary>
        public object Get(object target = null)
        {
            if (field == null && property == null) throw TaskEnd.Blocked("游戏更新后找不到 " + name + "，要等本程序更新");
            if (!isStatic && Dead(target)) return null;
            return field != null ? field.GetValue(target) : property.GetValue(target, null);
        }

        internal static bool Dead(object o) => o == null || (o is UnityEngine.Object u && !u);

        /// <summary>
        /// 对象不在了时，取引用类型得到 null，取数字、布尔这类值会结束任务。
        /// 不能悄悄给 0，否则“数量变少了”之类的判断会误以为成功。
        /// </summary>
        public T Get<T>(object target = null)
        {
            if (default(T) != null && !isStatic && Dead(target)) throw TaskEnd.Failed("要读的对象已经不在了：" + name);
            return Cast<T>(Get(target), name);
        }

        /// <summary>类型对不上也不能悄悄给默认值，那样会把 0 当成真的。</summary>
        internal static T Cast<T>(object raw, string name)
        {
            if (raw is T value) return value;
            if (raw != null) throw TaskEnd.Blocked($"游戏更新后 {name} 的类型变了，要等本程序更新");
            return default;
        }
    }
}
