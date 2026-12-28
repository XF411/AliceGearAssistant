using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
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
}
