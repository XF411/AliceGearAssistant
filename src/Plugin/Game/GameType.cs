using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
    /// <summary>一个游戏类。找不到时不报错，用到它的成员时才抛 TaskEnd。</summary>
    public sealed class GameType
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        readonly ApiGroup group;
        public readonly string FullName;
        public readonly Type Type;

        internal GameType(ApiGroup group, string fullName, Type type) { this.group = group; FullName = fullName; Type = type; }

        public bool Is(object o) => Type != null && Type.IsInstanceOfType(o);

        /// <summary>字段或属性，含基类的私有成员。静态成员取值时不用传对象。</summary>
        public GameMember Member(string name) => new GameMember(FullName + "." + name, Need(FindMember(Type, name), name));

        public GameMethod Method(string name, params Type[] args) => new GameMethod(FullName + "." + name, Need(FindMethod(Type, name, args), name + "()"));

        /// <summary>Singleton&lt;这个类&gt; 或 ServiceLocator&lt;这个类&gt; 里现有的实例；还没有就是 null，不会新建。</summary>
        public GameMember Singleton() => Holder("Singleton`1");
        public GameMember Service() => Holder("ServiceLocator`1");

        /// <summary>主数据表。只读，还没载入时由游戏自己载入。</summary>
        public GameMember Table() => Holder("Singleton`1", "Instance");

        GameMember Holder(string generic, string member = "InstanceOrNull")
        {
            var open = GameAssembly.Find(generic);
            var name = generic.Split('`')[0] + "<" + FullName + ">";
            var found = open == null || Type == null ? null : FindMember(open.MakeGenericType(Type), member);
            return new GameMember(name, Need(found, name));
        }

        T Need<T>(T found, string name) where T : class
        {
            if (found == null && Type != null) group.Lost(FullName + "." + name);
            return found;
        }

        public static bool HasMember(Type type, string name) => FindMember(type, name) != null;

        internal static MemberInfo FindMember(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var found = (MemberInfo)t.GetField(name, Any) ?? t.GetProperty(name, Any);
                if (found != null) return found;
            }
            return null;
        }

        static MethodInfo FindMethod(Type type, string name, Type[] args)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var found = t.GetMethods(Any).FirstOrDefault(m => m.Name == name && !m.IsGenericMethod
                    && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(args));
                if (found != null) return found;
            }
            return null;
        }
    }
}
