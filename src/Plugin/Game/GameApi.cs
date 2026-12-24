using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
    /// <summary>游戏自己的程序集。只用反射访问，编译时不引用。</summary>
    public static class GameAssembly
    {
        static Assembly assembly;

        /// <summary>测试时可以换成别处的程序集。</summary>
        public static Assembly Assembly { get => assembly ?? (assembly = Assembly.Load("Assembly-CSharp")); set => assembly = value; }

        public static Type Find(string fullName) => Assembly.GetType(fullName, false) ?? FirstPass()?.GetType(fullName, false);

        /// <summary>少数底层类在另一个程序集里。</summary>
        static Assembly FirstPass()
        {
            try { return Assembly.Load("Assembly-CSharp-firstpass"); }
            catch (System.IO.IOException) { return null; }
        }
    }

    /// <summary>
    /// 一组相关的游戏类和成员，也是启动自检的一行。
    /// 写法：在静态类里放一个 static readonly ApiGroup，再从它声明用到的类和成员；自检会自动找到它。
    /// </summary>
    public sealed class ApiGroup
    {
        public readonly string Name;
        readonly List<string> missing = new List<string>();

        public ApiGroup(string name) => Name = name;

        public bool Ok => missing.Count == 0;
        public string Missing => string.Join("、", missing);

        public GameType Type(string fullName)
        {
            var t = GameAssembly.Find(fullName);
            if (t == null) missing.Add(fullName);
            return new GameType(this, fullName, t);
        }

        internal void Lost(string what) => missing.Add(what);

        /// <summary>本插件里声明过的所有分组。</summary>
        public static List<ApiGroup> All() => typeof(ApiGroup).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(f => f.FieldType == typeof(ApiGroup)).Select(f => (ApiGroup)f.GetValue(null)).ToList();
    }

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

    public sealed class GameMethod
    {
        readonly string name;
        readonly MethodInfo method;

        internal GameMethod(string name, MethodInfo method) { this.name = name; this.method = method; }

        public T Call<T>(object target, params object[] args)
        {
            if (method == null) throw TaskEnd.Blocked("游戏更新后找不到 " + name + "，要等本程序更新");
            if (!method.IsStatic && GameMember.Dead(target)) throw TaskEnd.Failed("要读的对象已经不在了：" + name);
            return GameMember.Cast<T>(method.Invoke(target, args), name);
        }
    }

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
