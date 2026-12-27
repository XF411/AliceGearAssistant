using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace AliceGearAssistant
{
    /// <summary>UnityEngine.Input 的替身：虚拟指针接管时给虚拟值，其余时间原样转发真实输入。</summary>
    public static class PointerInput
    {
        public static bool GetMouseButton(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.Held : Input.GetMouseButton(b);
        public static bool GetMouseButtonDown(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.PressedThisFrame : Input.GetMouseButtonDown(b);
        public static bool GetMouseButtonUp(int b) => VirtualPointer.Active ? b == 0 && VirtualPointer.ReleasedThisFrame : Input.GetMouseButtonUp(b);
        public static Vector3 get_mousePosition() => VirtualPointer.Active ? (Vector3)VirtualPointer.Position : Input.mousePosition;
        public static Vector2 get_mouseScrollDelta() => VirtualPointer.Active ? Vector2.zero : Input.mouseScrollDelta;
        public static bool get_mousePresent() => VirtualPointer.Active || Input.mousePresent;
        public static int get_touchCount() => VirtualPointer.Active ? 0 : Input.touchCount;
    }

    /// <summary>给 EventSystem 的输入模块用的同一套替身。</summary>
    public sealed class PointerBaseInput : BaseInput
    {
        public override Vector2 mousePosition => PointerInput.get_mousePosition();
        public override Vector2 mouseScrollDelta => PointerInput.get_mouseScrollDelta();
        public override bool mousePresent => PointerInput.get_mousePresent();
        public override int touchCount => PointerInput.get_touchCount();
        public override bool GetMouseButton(int b) => PointerInput.GetMouseButton(b);
        public override bool GetMouseButtonDown(int b) => PointerInput.GetMouseButtonDown(b);
        public override bool GetMouseButtonUp(int b) => PointerInput.GetMouseButtonUp(b);
    }

    public static class InputPatch
    {
        /// <summary>直接读鼠标的游戏类。少了 FingerInput 和 MouseCtrl，标签页和战斗就点不动，算必需；其余缺了只提醒。</summary>
        public static readonly string[] Required = { "InputSystem.FingerInput", "MouseCtrl" };
        public static readonly string[] Optional =
        {
            "InputSystem.ImmediateInputAccumulator", "InputSystem.GameInputLegacy", "InputSystem.PadInput",
            "BattleUI.UICombatButton", "BattleUI.UIDirectionBattleButton", "BattleUI.BattleMultiInputManager",
            "CutDemoManager", "Scenario.ScenarioPlayerBattle", "Scenario.EffectiveText", "Script.EffectiveText",
            "Script.Layouter", "Script.StanderdLibrary", "Pages.Frame.Hanger.CamCtrl",
        };

        const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        static readonly Dictionary<string, MethodInfo> stand = typeof(PointerInput)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).ToDictionary(m => m.Name);

        static int replaced;

        /// <summary>null 表示正常，否则是原因。</summary>
        public static string Problem { get; private set; } = "还没有安装输入替身";
        public static string Detail { get; private set; } = "";

        public static void Apply(Harmony harmony)
        {
            var transpiler = new HarmonyMethod(typeof(InputPatch), nameof(Replace));
            var bad = new List<string>();
            var missing = new List<string>();
            var count = 0;
            foreach (var name in Required.Concat(Optional))
            {
                var need = Required.Contains(name);
                var type = GameAssembly.Find(name);
                var patched = 0;
                if (type != null)
                {
                    foreach (var m in MethodsReadingMouse(type))
                    {
                        replaced = 0;
                        try
                        {
                            harmony.Patch(m, transpiler: transpiler);
                            if (replaced == 0) throw new InvalidOperationException("已经被别的插件换过了");
                            patched++;
                        }
                        catch (Exception e) { Log.Warn($"换不掉 {name}.{m.Name} 的输入：{(e.InnerException ?? e).Message}"); if (need) bad.Add(name + "." + m.Name); }
                    }
                }
                if (patched == 0) (need ? bad : missing).Add(name);
                count += patched;
            }
            Problem = bad.Count == 0 ? null : "这些类的输入没换成功：" + string.Join("、", bad);
            Detail = $"换了 {count} 个方法" + (missing.Count == 0 ? "" : "；没找到：" + string.Join("、", missing));
        }

        /// <summary>类和它的内部类里，直接调用 UnityEngine.Input 鼠标接口的方法。</summary>
        public static IEnumerable<MethodBase> MethodsReadingMouse(Type type)
        {
            foreach (var m in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            {
                if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                bool uses;
                try { uses = PatchProcessor.ReadMethodBody(m).Any(i => Stand(i.Value) != null); }
                catch (Exception) { continue; }
                if (uses) yield return m;
            }
            foreach (var inner in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                foreach (var m in MethodsReadingMouse(inner))
                    yield return m;
        }

        public static MethodInfo Stand(object operand) =>
            operand is MethodInfo m && m.DeclaringType == typeof(Input) && stand.TryGetValue(m.Name, out var s) ? s : null;

        public static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> code)
        {
            foreach (var c in code)
            {
                var s = Stand(c.operand);
                if (s != null) { c.operand = s; replaced++; }
                yield return c;
            }
        }

        /// <summary>切换页面后输入模块会重建，所以每次点击前都要装一遍。输入模块必须和 EventSystem 挂在一起，只有当前这个在处理点击，不用扫场景。</summary>
        public static void InstallOverride()
        {
            var system = EventSystem.current;
            if (!system) return;
            foreach (var module in system.GetComponents<BaseInputModule>())
            {
                if (module.inputOverride is PointerBaseInput) continue;
                var input = module.GetComponent<PointerBaseInput>();
                module.inputOverride = input ? input : module.gameObject.AddComponent<PointerBaseInput>();
            }
        }
    }
}
