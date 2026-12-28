using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AliceGearAssistant
{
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
}
