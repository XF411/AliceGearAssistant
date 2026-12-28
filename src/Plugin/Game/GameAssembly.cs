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
}
