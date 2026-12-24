using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace AliceGearAssistant
{
    /// <summary>
    /// 游戏自己关掉公告网页时会把窗口带到最前面。任务运行期间跳过这个动作，平时照旧。
    /// 全屏时那个函数还负责改窗口样式，不能跳过。
    /// </summary>
    public static class StayInBackground
    {
        const string TypeName = "Pyd.AppCoreInfo", MethodName = "setFullScreenEnableWindowControll";

        /// <summary>现在是否要跳过。</summary>
        public static Func<bool> Wanted = () => false;

        public static MethodInfo Target() => GameAssembly.Find(TypeName)?.GetMethod(MethodName, BindingFlags.Public | BindingFlags.Static);

        /// <summary>装好返回 null，否则返回原因。装不上不影响任务。</summary>
        public static string Apply(Harmony harmony)
        {
            var target = Target();
            if (target == null) return "找不到 " + TypeName + "." + MethodName;
            try { harmony.Patch(target, prefix: new HarmonyMethod(typeof(StayInBackground), nameof(Prefix))); return null; }
            catch (Exception e) { return (e.InnerException ?? e).Message; }
        }

        static bool Prefix() => Screen.fullScreen || !Wanted();
    }
}
